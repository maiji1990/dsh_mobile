#region

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

#endregion

namespace DshMobile.Runtime.Hosting;

/// <summary>
///     本机回环一次性票据代理（ADR-0036）：应用内 Custom Tabs 只拿到一个短时、单次、绑定本机回环 Host 的
///     <c>nonce</c> 地址；代理在进程内用该票据兑换 DSH 的启动令牌与上游 Cookie，再把浏览器的后续 HTTP / WebSocket
///     流量透传到真实的 <c>127.0.0.1:&lt;upstreamPort&gt;</c>。启动令牌、一次性票据、会话密钥与 Cookie 均只驻留内存，
///     绝不写入 URL（启动令牌除外，它只出现在进程内上游请求里）或日志。
/// </summary>
public sealed class LoopbackPortalProxy : IDisposable
{
    private const int NonceByteCount = 16;
    private const int SessionSecretByteCount = 32;
    private const int MaxPendingTickets = 16;
    private const int MaxHeadBytes = 64 * 1024;
    private const int MaxReadBufferBytes = MaxHeadBytes + 64 * 1024;
    internal const string LaunchPath = "/__dshmobile/launch";
    internal const string OAuthCallbackPath = "/oauth/callback";
    private const int MaxOAuthCallbackTargetLength = 2048;
    private const int MaxOAuthFailureHtmlBytes = 32 * 1024;
    private const string PortalCookieName = "__dshmobile_portal";
    private const string UpstreamCookiePrefix = "dsh-auth-";
    private const string TicketRejectedBody = "一次性访问票据已失效或已使用，请返回应用重新打开。";
    private const string UnauthorizedBody = "代理会话无效或已过期，请返回应用重新打开。";
    private const string OAuthCallbackExpiredBody = "登录回调已失效，请返回应用重新发起登录。";

    // 上游 auth_exchange 默认网络超时为 30 秒，此处预留 45 秒窗口覆盖完整交换链路。
    private static readonly TimeSpan OAuthCallbackUpstreamTimeout = TimeSpan.FromSeconds(45);

    // 宿主桥接序列化失败时使用的静态预编码 UTF-8 响应体，确保不发生二次序列化失败。
    private static readonly byte[] HostBridgeSerializationFallbackBody = Encoding.UTF8.GetBytes
        ("{\"statusCode\":500,\"code\":\"HOST_BRIDGE_INTERNAL_ERROR\",\"message\":\"宿主桥接内部错误。\"}");

    private static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     释放后短暂保留监听的时间：让与 <see cref="Dispose" /> 并发的请求得到明确的 <c>401</c>，
    ///     而不是被连接重置；窗口结束后释放回环端口。
    /// </summary>
    private static readonly TimeSpan DisposeDrainWindow = TimeSpan.FromSeconds(1);

    /// <summary>
    ///     排空窗口内读取入站数据的单次上限：请求与 <see cref="Dispose" /> 并发时，先消费请求字节再回复 <c>401</c>，
    ///     避免关闭仍带未读数据的 socket（Windows 上会发出 RST，客户端把 <c>401</c> 看成连接重置）——
    ///     这正是排空窗口要消除的失败形态。安静连接最多等这么久，不会拖住监听器关闭。
    /// </summary>
    private static readonly TimeSpan InboundDrainTimeout = TimeSpan.FromMilliseconds(500);

    private readonly HashSet<ProxyConnection> _connections = [];
    private readonly Lock _gate = new();

    private readonly Func<int?> _getUpstreamPort;
    private readonly Func<bool> _isUpstreamEligible;
    private readonly Action<string>? _log;
    private readonly List<PortalSession> _sessions = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<PendingTicket> _tickets = [];
    private readonly TimeProvider _time;
    private readonly IDshTokenSource _tokenSource;
    private int _activeWebSockets;
    private int _disposed;
    private long? _lastLegalRequestTimestamp;
    private long? _pendingLanding;

    private TcpListener? _listener;
    private int _proxyPort;
    private long _revocationGeneration;
    private readonly Func<WebGeneration> _generation;
    private readonly Action<WebGeneration>? _authenticated;
    public Action<WebGeneration>? RootServed { private get; init; }
    public Func<IDisposable>? AcquireUpload { private get; init; }
    public bool Restricted { private get; init; }
    public RuntimeLayout? BootLayout { private get; init; }
    public RuntimeLayout? DiagnosticAssets { private get; init; }
    public Action<string, long>? DiagnosticTiming { private get; init; }
    public IPortalHostBridgeHandler? HostBridge { get; init; }

    /// <summary>
    ///     创建回环代理。代理按需在 <c>127.0.0.1:0</c> 上启动监听，只向上游回环端口转发。
    /// </summary>
    /// <param name="getUpstreamPort">返回当前 DSH 上游回环端口；返回 <c>null</c> 或非法端口时拒绝签发与代理。</param>
    /// <param name="tokenSource">内存中的启动令牌来源；令牌变化或清空会立即吊销全部票据与代理会话。</param>
    /// <param name="isUpstreamEligible">当前宿主是否允许代理（例如完整 WebUI 兼容模式且宿主就绪）。</param>
    /// <param name="timeProvider">票据 TTL 与最近活跃时间使用的时钟；默认使用系统时钟。</param>
    /// <param name="log">可选日志回调；代理保证传给它的文本不含令牌、nonce、会话密钥或 Cookie。</param>
    public LoopbackPortalProxy
    (
        Func<int?> getUpstreamPort,
        IDshTokenSource tokenSource,
        Func<bool> isUpstreamEligible,
        TimeProvider? timeProvider = null,
        Action<string>? log = null,
        Func<WebGeneration>? generation = null,
        Action<WebGeneration>? authenticated = null
    )
    {
        _getUpstreamPort = getUpstreamPort ?? throw new ArgumentNullException(nameof(getUpstreamPort));
        _tokenSource = tokenSource ?? throw new ArgumentNullException(nameof(tokenSource));
        _isUpstreamEligible = isUpstreamEligible ?? throw new ArgumentNullException(nameof(isUpstreamEligible));
        _time = timeProvider ?? TimeProvider.System;
        _log = log;
        _generation = generation ?? (() => default);
        _authenticated = authenticated;
        _tokenSource.TokenChanged += OnTokenChanged;
    }

    /// <summary>
    ///     释放代理：原子置位已释放标志、取消令牌变更订阅，吊销全部票据、会话并断开所有活跃连接。
    ///     监听器保留一个短暂的排空窗口，使与释放并发的请求得到明确的 <c>401</c> 而不是连接重置；
    ///     窗口结束后停止监听并释放 accept 取消源。释放后 <see cref="TryIssueLaunchUri" /> 返回 <c>null</c>。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _tokenSource.TokenChanged -= OnTokenChanged;

        var listener = _listener;
        _listener = null;
        RevokeAll();

        if (listener is null)
        {
            try
            {
                _shutdown.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _shutdown.Dispose();
            return;
        }

        _ = Task.Run
            (async () =>
             {
                 try
                 {
                     await Task.Delay(DisposeDrainWindow).ConfigureAwait(false);
                     listener.Stop();
                 }
                 catch (Exception e) when (e is SocketException or ObjectDisposedException)
                 {
                 }
                 finally
                 {
                     try
                     {
                         _shutdown.Cancel();
                     }
                     catch (ObjectDisposedException)
                     {
                     }

                     _shutdown.Dispose();
                 }
             }
            );
    }

    /// <summary>
    ///     签发票据并返回浏览器可直接打开的地址：<c>http://127.0.0.1:&lt;proxyPort&gt;/__dshmobile/launch?nonce=&lt;nonce&gt;</c>。
    ///     未释放、上游可用、端口合法且令牌非空时才返回地址；否则返回 <c>null</c>。
    ///     票据一次性有效 60 秒，最多保留 16 个未消费票据（超出按最旧淘汰）。
    /// </summary>
    public Uri? TryIssueLaunchUri()
    {
        if (Volatile.Read(ref _disposed) != 0) return null;
        long epoch;
        lock (_gate) epoch = _revocationGeneration;
        var generation = _generation();
        if (!_isUpstreamEligible()) return null;
        var upstreamPort = _getUpstreamPort();
        if (upstreamPort is not (>= 1 and <= 65535)) return null;
        var token = _tokenSource.Token;
        var revision = _tokenSource.TokenRevision;
        if (string.IsNullOrWhiteSpace(token) || revision is null) return null;
        if (!EnsureListener()) return null;

        var nonce = RandomNumberGenerator.GetBytes(NonceByteCount);
        var issuedAt = _time.GetTimestamp();
        int proxyPort;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return null;
            if (epoch != _revocationGeneration || generation != _generation() ||
                !_isUpstreamEligible() || _getUpstreamPort() != upstreamPort ||
                _tokenSource.TokenRevision != revision || _tokenSource.Token != token) return null;
            RemoveExpiredTicketsLocked(issuedAt);
            while (_tickets.Count >= MaxPendingTickets) _tickets.RemoveAt(0);
            _tickets.Add(new PendingTicket(nonce, revision.Value, issuedAt, upstreamPort.Value, generation));
            proxyPort = _proxyPort;
        }

        var nonceText = Convert.ToHexStringLower(nonce);
        var uri = new Uri
            (
             FormattableString.Invariant($"http://127.0.0.1:{proxyPort}{LaunchPath}?nonce={nonceText}"),
             UriKind.Absolute
            );
        _log?.Invoke("portal: issued one-time launch ticket");
        return uri;
    }

    /// <summary>
    ///     是否存在活跃的代理 WebSocket，或在 <paramref name="recentWindow" /> 内发生过合法的代理请求。
    ///     供上层判断“浏览器是否仍在使用本机 WebUI”，不暴露任何票据或会话内容。已释放时恒为 <c>false</c>。
    /// </summary>
    /// <param name="recentWindow">允许的最近合法请求时间窗口。</param>
    public bool HasActiveOrRecentClients(TimeSpan recentWindow)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        lock (_gate)
        {
            if (_activeWebSockets > 0 || _connections.Any(c => c.Uploading)) return true;
            return _lastLegalRequestTimestamp is { } last &&
                   _time.GetElapsedTime(last) <= recentWindow;
        }
    }

    /// <summary>
    ///     立即清空全部一次性票据与内存会话，复位最近活跃时间、递增吊销代次，并取消、关闭所有活跃代理连接
    ///     （客户端与上游 socket）。监听器保留，以便宿主重新就绪后继续签发；只有 <see cref="Dispose" /> 才停止监听。
    /// </summary>
    public void RevokeAll()
    {
        List<ProxyConnection> connections;
        lock (_gate)
        {
            _tickets.Clear();
            _sessions.Clear();
            _pendingLanding = null;
            _lastLegalRequestTimestamp = null;
            _revocationGeneration++;
            connections = [.. _connections];
            _connections.Clear();
        }

        foreach (var connection in connections) connection.Dispose();
        if (connections.Count > 0) _log?.Invoke($"portal: revoked {connections.Count} active connection(s)");
    }

    // ------------------------------------------------------------------------------------------------
    // 监听与连接生命周期
    // ------------------------------------------------------------------------------------------------

    private void OnTokenChanged(object? sender, EventArgs e)
    {
        RevokeAll();
    }

    private bool EnsureListener()
    {
        lock (_gate)
        {
            if (_listener is not null) return true;
            if (Volatile.Read(ref _disposed) != 0) return false;
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                _proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _listener = listener;
                var token = _shutdown.Token;
                _ = Task.Run(() => AcceptLoopAsync(listener, token));
                _log?.Invoke($"portal: proxy listening on 127.0.0.1:{_proxyPort}");
                return true;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                _log?.Invoke($"portal: proxy listener failed ({e.GetType().Name})");
                return false;
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) return;
                continue;
            }

            client.NoDelay = true;
            var connection = new ProxyConnection(client, CancellationTokenSource.CreateLinkedTokenSource(ct));
            lock (_gate)
            {
                // 释放排空窗口内也接受连接，交给请求处理路径返回明确的 401；不要在这里直接丢弃。
                _connections.Add(connection);
            }
#pragma warning disable CA2016 // 释放排空窗口内已接受的连接仍需处理并返回明确的 401，不能因取消令牌跳过执行。
            _ = Task.Run(() => HandleConnectionAsync(connection));
#pragma warning restore CA2016
        }
    }

    private async Task HandleConnectionAsync(ProxyConnection connection)
    {
        try
        {
            using (connection)
            await using (var stream = connection.Client.GetStream())
            {
                var reader = new ConnectionReader(stream);
                await ProcessRequestAsync(stream, reader, connection, connection.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 连接的异常消息可能包含 URL 等敏感上下文，只记录类型。
            _log?.Invoke($"portal: connection failed ({e.GetType().Name})");
        }
        finally
        {
            lock (_gate)
            {
                _connections.Remove(connection);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // HTTP 入口与安全边界
    // ------------------------------------------------------------------------------------------------

    private async Task ProcessRequestAsync
    (
        NetworkStream client,
        ConnectionReader reader,
        ProxyConnection connection,
        CancellationToken ct
    )
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            await RejectAfterDisposeAsync(client, reader, ct).ConfigureAwait(false);
            return;
        }

        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(15));
        var headBytes = await reader.ReadHeadAsync(headerTimeout.Token).ConfigureAwait(false);
        headerTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
        if (headBytes is null) return;
        var request = HttpHead.ParseRequest(Encoding.ASCII.GetString(headBytes));
        if (request is null)
        {
            await WriteErrorAsync(client, 400, "Bad Request", "请求格式无效。", false, ct).ConfigureAwait(false);
            return;
        }

        var expectedHost = FormattableString.Invariant($"127.0.0.1:{_proxyPort}");
        if (!request.TryGet("Host", out var host) || !string.Equals(host, expectedHost, StringComparison.Ordinal))
        {
            _log?.Invoke("portal: rejected request (host_or_origin)");
            await WriteErrorAsync(client, 403, "Forbidden", "拒绝非本机回环 Host 请求。", false, ct).ConfigureAwait(false);
            return;
        }

        if (request.TryGet("Origin", out var origin) &&
            !string.Equals(origin, FormattableString.Invariant($"http://{expectedHost}"), StringComparison.Ordinal))
        {
            _log?.Invoke("portal: rejected request (host_or_origin)");
            await WriteErrorAsync(client, 403, "Forbidden", "拒绝非本机回环 Origin 请求。", false, ct).ConfigureAwait(false);
            return;
        }

        var launch = string.Equals(PathOf(request.Target), LaunchPath, StringComparison.Ordinal);
        var oauthCallback = IsOAuthCallbackRequest(request);
        if (Restricted && !launch && !oauthCallback && !AllowedInContainer(request) ||
            !AllowsTarget(request.Method, request.Target, request.TryGet("Origin", out _), IsWebSocketUpgrade(request)) ||
            !ValidFraming(request) || request.TryGet("Upgrade", out _) && !IsWebSocketUpgrade(request) ||
            !launch && !oauthCallback && request.TryGet("Sec-Fetch-Site", out var site) && site == "cross-site")
        {
            await WriteErrorAsync(client, 403, "Forbidden", "门户拒绝此请求。", false, ct).ConfigureAwait(false);
            return;
        }

        if (launch)
        {
            if (!string.Equals(request.Method, "GET", StringComparison.Ordinal))
            {
                await WriteErrorAsync(client, 405, "Method Not Allowed", "该地址只允许 GET 请求。", false, ct).ConfigureAwait
                    (false);
                return;
            }

            await HandleLaunchAsync(client, request, ct).ConfigureAwait(false);
            return;
        }

        if (oauthCallback)
        {
            await HandleOAuthCallbackAsync(client, request, connection, ct).ConfigureAwait(false);
            return;
        }

        await HandleProxyAsync(client, reader, request, connection, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------
    // 一次性票据兑换
    // ------------------------------------------------------------------------------------------------

    private async Task HandleLaunchAsync(NetworkStream client, HttpHead request, CancellationToken ct)
    {
        var nonceText = QueryValue(request.Target, "nonce");
        var presentedNonce = new byte[NonceByteCount];
        var wellFormedNonce = false;
        if (nonceText is { Length: NonceByteCount * 2 } &&
            request.Target == LaunchPath + "?nonce=" + nonceText && !IsWebSocketUpgrade(request))
            try
            {
                var decoded = Convert.FromHexString(nonceText);
                if (decoded.Length == NonceByteCount)
                {
                    decoded.CopyTo(presentedNonce, 0);
                    wellFormedNonce = true;
                }
            }
            catch (FormatException)
            {
            }

        PendingTicket? ticket = null;
        long revocationGeneration;
        lock (_gate)
        {
            // 即使 nonce 格式不合法也遍历全部条目完成常数时间比对，仅在接受时要求格式合法。
            for (var i = 0; i < _tickets.Count; i++)
            {
                var matches = CryptographicOperations.FixedTimeEquals(_tickets[i].Nonce, presentedNonce);
                if (matches && wellFormedNonce)
                {
                    ticket = _tickets[i];
                    _tickets.RemoveAt(i);
                    break;
                }
            }

            revocationGeneration = _revocationGeneration;
        }

        if (ticket is null)
        {
            await WriteTicketRejectedAsync(client, ct).ConfigureAwait(false);
            return;
        }

        var now = _time.GetTimestamp();
        var upstreamPort = _getUpstreamPort();
        var token = _tokenSource.Token;
        var revision = _tokenSource.TokenRevision;
        var stillEligible = Volatile.Read(ref _disposed) == 0 && _isUpstreamEligible();
        if (_time.GetElapsedTime(ticket.IssuedAt, now) >= TicketLifetime ||
            ticket.Port != upstreamPort || ticket.Generation != _generation() ||
            !stillEligible ||
            upstreamPort is not (>= 1 and <= 65535) ||
            string.IsNullOrWhiteSpace(token) ||
            revision != ticket.TokenRevision)
        {
            await WriteTicketRejectedAsync(client, ct).ConfigureAwait(false);
            return;
        }

        var upstreamCookie = await RedeemUpstreamAsync(upstreamPort.Value, token, ct).ConfigureAwait(false);
        if (upstreamCookie is null)
        {
            await WriteErrorAsync(client, 502, "Bad Gateway", "上游服务暂时不可用，请稍后重试。", false, ct).ConfigureAwait(false);
            return;
        }

        // 兑换期间令牌、资格或吊销代次可能已经变化，签发会话前在同一把锁内再核对一次。
        var secret = RandomNumberGenerator.GetBytes(SessionSecretByteCount);
        var session = new PortalSession(secret, upstreamCookie, ticket.TokenRevision, ticket.Port, ticket.Generation);
        var accepted = false;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) == 0 &&
                _revocationGeneration == revocationGeneration &&
                _isUpstreamEligible() &&
                _getUpstreamPort() == ticket.Port && _generation() == ticket.Generation &&
                _time.GetElapsedTime(ticket.IssuedAt) < TicketLifetime &&
                !string.IsNullOrWhiteSpace(_tokenSource.Token) &&
                _tokenSource.TokenRevision == ticket.TokenRevision)
            {
                _sessions.Add(session);
                _lastLegalRequestTimestamp = _time.GetTimestamp();
                _pendingLanding = _lastLegalRequestTimestamp;
                accepted = true;
            }
        }

        if (!accepted)
        {
            await WriteTicketRejectedAsync(client, ct).ConfigureAwait(false);
            return;
        }

        _authenticated?.Invoke(ticket.Generation);
        var secretText = Convert.ToHexStringLower(secret);
        var response = new StringBuilder();
        response.Append("HTTP/1.1 303 See Other\r\n");
        response.Append("Location: /\r\n");
        response.Append
            (
             FormattableString.Invariant
                 (
                  $"Set-Cookie: {PortalCookieName}={secretText}; Path=/; HttpOnly; SameSite=Strict\r\n"
                 )
            );
        response.Append("Cache-Control: no-store\r\n");
        response.Append("Referrer-Policy: no-referrer\r\n");
        response.Append("Content-Length: 0\r\n");
        response.Append("Connection: close\r\n\r\n");
        await WriteAsciiAsync(client, response.ToString(), ct).ConfigureAwait(false);
        _log?.Invoke("portal: one-time launch ticket redeemed");
    }

    private async Task<string?> RedeemUpstreamAsync(int upstreamPort, string launchToken, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        using var http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        // 启动令牌只进入这次进程内回环请求，绝不写入代理 URL 或日志。
        var requestUri = FormattableString.Invariant
            (
             $"http://127.0.0.1:{upstreamPort}/?token={Uri.EscapeDataString(launchToken)}"
            );
        try
        {
            using var response = await http
                                      .GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, ct)
                                      .ConfigureAwait(false);
            // rc.3 returns "./" after redeeming the root URL. Never follow an upstream redirect.
            if (response.StatusCode != HttpStatusCode.SeeOther ||
                response.Headers.Location?.OriginalString is not ("/" or "./"))
                return null;
            if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                _log?.Invoke("portal: upstream cookie missing");
                return null;
            }

            var cookies = new List<string>();
            foreach (var value in values)
            {
                var pair = value.Split(';', 2)[0].Trim();
                var separator = pair.IndexOf('=');
                if (separator <= 0) continue;
                if (pair[..separator].StartsWith(UpstreamCookiePrefix, StringComparison.OrdinalIgnoreCase))
                    cookies.Add(pair);
            }

            if (cookies.Count == 0)
            {
                _log?.Invoke("portal: upstream cookie missing");
                return null;
            }

            return string.Join("; ", cookies);
        }
        catch (HttpRequestException e)
        {
            _log?.Invoke($"portal: upstream redemption failed ({e.GetType().Name})");
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log?.Invoke("portal: upstream redemption timed out");
            return null;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // OAuth 跨站回调受控透传（零凭证、保活 Host 匹配上游 callbackOrigin）
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    ///     校验 OAuth 回调目标路径与查询参数：仅允许精确的 <c>/oauth/callback</c> 且恰好包含单个非空
    ///     <c>code</c> 与 <c>state</c>，拒绝路径编码、凭据参数和任何多余查询键。
    /// </summary>
    internal static bool IsOAuthCallbackTarget(string target)
    {
        if (string.IsNullOrEmpty(target) || target.Length > MaxOAuthCallbackTargetLength) return false;
        var queryIndex = target.IndexOf('?');
        if (queryIndex < 0) return false;
        if (!string.Equals(target[..queryIndex], OAuthCallbackPath, StringComparison.Ordinal)) return false;

        var rawQuery = target[(queryIndex + 1)..];
        if (rawQuery.Length == 0 || rawQuery.Contains('#')) return false;

        var codeCount = 0;
        var stateCount = 0;
        foreach (var pair in rawQuery.Split('&'))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0) return false;
            var key = pair[..separator];
            var value = pair[(separator + 1)..];
            if (!IsSafeOAuthQueryValue(value)) return false;
            if (string.Equals(key, "code", StringComparison.Ordinal)) codeCount++;
            else if (string.Equals(key, "state", StringComparison.Ordinal)) stateCount++;
            else return false;
        }

        return codeCount == 1 && stateCount == 1;
    }

    private static bool IsSafeOAuthQueryValue(string value)
    {
        if (value.Length == 0) return false;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character <= 0x20 || character >= 0x7F || character is '#' or '\\') return false;
            if (character == '%')
            {
                if (index + 2 >= value.Length ||
                    !Uri.IsHexDigit(value[index + 1]) ||
                    !Uri.IsHexDigit(value[index + 2]))
                    return false;
                index += 2;
            }
        }

        return true;
    }

    private static bool IsOAuthCallbackRequest(HttpHead request)
    {
        if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)) return false;
        if (request.TryGet("Upgrade", out _) || IsWebSocketUpgrade(request)) return false;
        if (request.TryGet("Transfer-Encoding", out _)) return false;
        if (request.TryGet("Content-Length", out var contentLength) &&
            !string.Equals(contentLength, "0", StringComparison.Ordinal))
            return false;
        if (request.TryGet("Sec-Fetch-Dest", out var fetchDestination) &&
            !string.Equals(fetchDestination, "document", StringComparison.Ordinal))
            return false;
        return IsOAuthCallbackTarget(request.Target);
    }

    /// <summary>
    ///     校验上游 OAuth 回调成功后的 302 跳转目标：仅放行官方平台 <c>https://platform.deepseek.com/dsh/authorized</c>
    ///     且不携带敏感凭据参数的安全外部 HTTPS 地址。
    /// </summary>
    internal static bool AllowsOAuthCompletionLocation(string location)
    {
        if (string.IsNullOrEmpty(location) || location.Contains(';') || location.Any(char.IsControl)) return false;
        var dummyGeneration = new WebGeneration(1, 1);
        if (PortalNavigation.Decide(location, PortalRequestKind.ExternalLink, 1, dummyGeneration, dummyGeneration, null, true)
            != PortalDecision.ConfirmExternally)
            return false;
        if (!Uri.TryCreate(location, UriKind.Absolute, out var completionUri)) return false;
        return string.Equals(completionUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
               completionUri.IsDefaultPort &&
               string.Equals(completionUri.Host, "platform.deepseek.com", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(completionUri.AbsolutePath, "/dsh/authorized", StringComparison.Ordinal);
    }

    private static bool IsSafeOAuthFailureCsp(string value)
    {
        const string prefix = "default-src 'none'; script-src 'nonce-";
        const string suffix = "'; frame-ancestors 'none'";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) ||
            !value.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        var nonceLength = value.Length - prefix.Length - suffix.Length;
        if (nonceLength is < 8 or > 128) return false;
        var nonceSpan = value.AsSpan(prefix.Length, nonceLength);
        foreach (var character in nonceSpan)
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return false;
        return true;
    }

    private string BuildOAuthCallbackUpstreamHead(HttpHead request)
    {
        // 上游 dsh-deepseek-account 严格校验 req.headers.host === callbackOrigin（代理端口），
        // 因此此处保留代理 Host，且绝不注入上游 Cookie 或转发任何客户端凭据/来源头。
        var builder = new StringBuilder();
        builder.Append(request.StartLine).Append("\r\n");
        builder.Append(FormattableString.Invariant($"Host: 127.0.0.1:{_proxyPort}\r\n"));
        foreach (var (name, value) in request.Headers)
            if (string.Equals(name, "Accept", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Accept-Language", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase))
                builder.Append(name).Append(": ").Append(value).Append("\r\n");
        builder.Append("Connection: close\r\n\r\n");
        return builder.ToString();
    }

    private async Task HandleOAuthCallbackAsync
    (
        NetworkStream client,
        HttpHead request,
        ProxyConnection connection,
        CancellationToken ct
    )
    {
        int? upstreamPort = null;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) == 0 && _isUpstreamEligible() &&
                _getUpstreamPort() is int activePort &&
                !string.IsNullOrWhiteSpace(_tokenSource.Token))
            {
                var currentGeneration = _generation();
                var currentTokenRevision = _tokenSource.TokenRevision;
                // 仅当存在与当前进程/令牌代次匹配的活跃门户会话时才允许接收 OAuth 回调，避免服务停止或从未打开时暴露回调面。
                foreach (var candidate in _sessions)
                    if (candidate.Port == activePort &&
                        candidate.Generation == currentGeneration &&
                        candidate.TokenRevision == currentTokenRevision)
                    {
                        upstreamPort = activePort;
                        break;
                    }
            }
        }

        if (upstreamPort is null)
        {
            await WriteErrorAsync(client, 410, "Gone", OAuthCallbackExpiredBody, false, ct).ConfigureAwait(false);
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OAuthCallbackUpstreamTimeout);
        var linkedToken = timeout.Token;

        using var upstream = new TcpClient();
        using var cancelUpstream = linkedToken.Register(static state => ((TcpClient)state!).Dispose(), upstream);
        try
        {
            await upstream.ConnectAsync(IPAddress.Loopback, upstreamPort.Value, linkedToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            _log?.Invoke($"portal: oauth callback upstream connect failed ({e.GetType().Name})");
            await WriteErrorAsync(client, 502, "Bad Gateway", "上游服务暂时不可用，请稍后重试。", false, ct).ConfigureAwait(false);
            return;
        }

        if (!connection.AttachUpstream(upstream)) return;

        upstream.NoDelay = true;
        await using var upstreamStream = upstream.GetStream();
        var upstreamHead = BuildOAuthCallbackUpstreamHead(request);
        await WriteAsciiAsync(upstreamStream, upstreamHead, linkedToken).ConfigureAwait(false);

        var responseReader = new ConnectionReader(upstreamStream);
        HttpHead response;
        try
        {
            var rawHead = await responseReader.ReadHeadAsync(linkedToken).ConfigureAwait(false);
            if (rawHead is null)
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "上游响应无效。", false, ct).ConfigureAwait(false);
                return;
            }

            var parsed = HttpHead.ParseResponse(Encoding.ASCII.GetString(rawHead));
            if (parsed is null || !ValidFraming(parsed) || parsed.StatusCode == 101 || parsed.IsInformational)
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
                return;
            }

            response = parsed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log?.Invoke("portal: oauth callback upstream timed out");
            await WriteErrorAsync(client, 504, "Gateway Timeout", "登录验证超时，请返回应用重试。", false, ct).ConfigureAwait(false);
            return;
        }

        if (response.StatusCode == 302)
        {
            if (!response.TryGet("Location", out var location) || !AllowsOAuthCompletionLocation(location))
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
                return;
            }

            var redirectHead = new StringBuilder();
            redirectHead.Append("HTTP/1.1 302 Found\r\n");
            redirectHead.Append("Location: ").Append(location).Append("\r\n");
            redirectHead.Append("Cache-Control: no-store\r\n");
            redirectHead.Append("Referrer-Policy: no-referrer\r\n");
            redirectHead.Append("Content-Length: 0\r\n");
            redirectHead.Append("Connection: close\r\n\r\n");
            await WriteAsciiAsync(client, redirectHead.ToString(), ct).ConfigureAwait(false);
            return;
        }

        if (response.StatusCode is 204 or 400 or 410)
        {
            var reason = response.StatusCode switch
            {
                204 => "No Content",
                400 => "Bad Request",
                _ => "Gone"
            };
            var emptyResponse = FormattableString.Invariant
                (
                 $"HTTP/1.1 {response.StatusCode} {reason}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                );
            await WriteAsciiAsync(client, emptyResponse, ct).ConfigureAwait(false);
            return;
        }

        // 上游已结束本次登录尝试后，旧回调链接会落入普通路由并由上游返回 401/404；统一转为明确的 410 提示。
        if (response.StatusCode is 401 or 404)
        {
            await WriteErrorAsync(client, 410, "Gone", OAuthCallbackExpiredBody, false, ct).ConfigureAwait(false);
            return;
        }

        if (response.StatusCode == 200 &&
            response.TryGet("Content-Type", out var contentType) &&
            contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) &&
            !response.TryGet("Content-Encoding", out _))
        {
            using var bodyBuffer = new MemoryStream();
            try
            {
                if (response.TryGet("Content-Length", out var lengthText) &&
                    int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) &&
                    length is >= 0 and <= MaxOAuthFailureHtmlBytes)
                {
                    if (length > 0)
                        await responseReader.CopyExactToAsync(bodyBuffer, length, linkedToken).ConfigureAwait(false);
                }
                else if (response.TryGet("Transfer-Encoding", out var transferEncoding) &&
                         transferEncoding.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                {
                    await responseReader.CopyChunkedToAsync(bodyBuffer, linkedToken, MaxOAuthFailureHtmlBytes)
                                        .ConfigureAwait(false);
                }
                else
                {
                    await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
                    return;
                }
            }
            catch (InvalidDataException)
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await WriteErrorAsync(client, 504, "Gateway Timeout", "登录验证超时，请返回应用重试。", false, ct).ConfigureAwait(false);
                return;
            }

            var htmlBytes = bodyBuffer.ToArray();
            var csp = response.TryGet("Content-Security-Policy", out var upstreamCsp) &&
                      IsSafeOAuthFailureCsp(upstreamCsp)
                ? upstreamCsp
                : "default-src 'none'; frame-ancestors 'none'";
            var htmlHead = new StringBuilder();
            htmlHead.Append("HTTP/1.1 200 OK\r\n");
            htmlHead.Append("Content-Type: text/html; charset=utf-8\r\n");
            htmlHead.Append(FormattableString.Invariant($"Content-Length: {htmlBytes.Length}\r\n"));
            htmlHead.Append("Content-Security-Policy: ").Append(csp).Append("\r\n");
            htmlHead.Append("Cache-Control: no-store\r\n");
            htmlHead.Append("Referrer-Policy: no-referrer\r\n");
            htmlHead.Append("X-Content-Type-Options: nosniff\r\n");
            htmlHead.Append("Connection: close\r\n\r\n");
            await WriteAsciiAsync(client, htmlHead.ToString(), ct).ConfigureAwait(false);
            if (htmlBytes.Length > 0) await client.WriteAsync(htmlBytes, ct).ConfigureAwait(false);
            return;
        }

        await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------
    // 已认证代理请求
    // ------------------------------------------------------------------------------------------------

    private async Task HandleProxyAsync
    (
        NetworkStream client,
        ConnectionReader reader,
        HttpHead request,
        ProxyConnection connection,
        CancellationToken ct
    )
    {
        var presentedSecret = new byte[SessionSecretByteCount];
        var wellFormedSecret = false;
        if (TryGetCookie(request, PortalCookieName, out var cookieText) &&
            cookieText.Length == SessionSecretByteCount * 2)
            try
            {
                var decoded = Convert.FromHexString(cookieText);
                if (decoded.Length == SessionSecretByteCount)
                {
                    decoded.CopyTo(presentedSecret, 0);
                    wellFormedSecret = true;
                }
            }
            catch (FormatException)
            {
            }

        PortalSession? session = null;
        int? upstreamPort = null;
        lock (_gate)
        {
            // 格式不合法时仍用全 0 dummy 遍历全部会话完成常数时间比对，仅在接受时要求格式合法。
            PortalSession? matched = null;
            foreach (var candidate in _sessions)
                if (CryptographicOperations.FixedTimeEquals(candidate.Secret, presentedSecret))
                {
                    matched = candidate;
                    break;
                }

            if (matched is not null && wellFormedSecret)
            {
                var port = _getUpstreamPort();
                if (Volatile.Read(ref _disposed) == 0 &&
                    _isUpstreamEligible() &&
                    port == matched.Port && _generation() == matched.Generation &&
                    !string.IsNullOrWhiteSpace(_tokenSource.Token) &&
                    _tokenSource.TokenRevision == matched.TokenRevision)
                {
                    session = matched;
                    if (ReferenceEquals(matched, _sessions[^1]) && request.Method == "GET" && request.Target == "/")
                        _pendingLanding = null;
                    upstreamPort = port;
                    // A completed GET can still be waiting for socket disposal. Only an unfinished
                    // upload needs extra protection beyond the recent-request window.
                    connection.Uploading = request.Method is "POST" or "PUT" or "PATCH";
                    _lastLegalRequestTimestamp = _time.GetTimestamp();
                }
            }
        }

        if (session is null || upstreamPort is null)
        {
            // Some external navigations omit a newly set Strict cookie on the 303 hop. Return
            // only a local 401 document. Its one same-site GET still needs a valid cookie.
            if (TryConsumeLanding(request))
            {
                _log?.Invoke("portal: retrying initial document without credentials");
                await WriteLandingRetryAsync(client, ct).ConfigureAwait(false);
                return;
            }
            // A browser may fetch an icon or other subresource without credentials while loading
            // the page. A late Set-Cookie deletion would also log out the authenticated tab.
            var kind = IsWebSocketUpgrade(request) ? "socket" : PathOf(request.Target) switch
            {
                "/" => "root",
                "/favicon.ico" => "icon",
                _ => "resource"
            };
            await WriteUnauthorizedAsync(client, kind, cookieText.Length > 0, ct).ConfigureAwait(false);
            return;
        }

        var requestPath = PathOf(request.Target);
        if (!IsWebSocketUpgrade(request) &&
            requestPath.StartsWith(PortalHostBridgeRouter.RoutePrefix, StringComparison.Ordinal))
        {
            await HandleHostBridgeAsync(client, reader, request, requestPath, ct).ConfigureAwait(false);
            return;
        }

        using var upload = connection.Uploading ? AcquireUpload?.Invoke() : null;
        var started = Environment.TickCount64;
        if (Restricted && DiagnosticAssets is { } layout && request.Method == "GET" &&
            !request.Headers.Any(h => h.Name.ToLowerInvariant() is "range" or "if-range" or "if-match" or
                "if-unmodified-since" or "transfer-encoding" or "content-length" or "upgrade") &&
            await PortalBootAsset.ReadAsync(layout, request.Target, ct).ConfigureAwait(false) is { } asset)
        {
            if (ct.IsCancellationRequested || !_isUpstreamEligible() || _generation() != session.Generation ||
                _tokenSource.TokenRevision != session.TokenRevision) return;
            request.TryGet("If-None-Match", out var validator);
            await asset.SendAsync(client, validator, ct).ConfigureAwait(false);
            DiagnosticTiming?.Invoke("verified", Environment.TickCount64 - started);
            return;
        }
        await ProxyToUpstreamAsync(client, reader, request, session, upstreamPort.Value, connection, ct)
           .ConfigureAwait(false);
        if (Restricted && request.Method == "GET" && !IsWebSocketUpgrade(request))
            DiagnosticTiming?.Invoke(request.Target == "/" ? "root" :
                request.Target.StartsWith("/assets/", StringComparison.Ordinal) ? "asset" :
                request.Target.StartsWith("/plugins/", StringComparison.Ordinal) ? "plugin" : "other",
                Environment.TickCount64 - started);
    }

    private async Task ProxyToUpstreamAsync
    (
        NetworkStream client,
        ConnectionReader reader,
        HttpHead request,
        PortalSession session,
        int upstreamPort,
        ProxyConnection connection,
        CancellationToken ct
    )
    {
        using var upstream = new TcpClient();
        using var cancelUpstream = ct.Register(static state => ((TcpClient)state!).Dispose(), upstream);
        try
        {
            await upstream.ConnectAsync(IPAddress.Loopback, upstreamPort, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (e is OperationCanceledException) return;
            _log?.Invoke($"portal: upstream connect failed ({e.GetType().Name})");
            await WriteErrorAsync(client, 502, "Bad Gateway", "上游服务暂时不可用，请稍后重试。", false, ct).ConfigureAwait(false);
            return;
        }

        if (!connection.AttachUpstream(upstream))
            // 连接在建立上游期间被吊销或释放：socket 已由 AttachUpstream 关闭，直接结束。
            return;

        upstream.NoDelay = true;
        await using var upstreamStream = upstream.GetStream();
        var webSocket = IsWebSocketUpgrade(request);
        var requestHead = BuildUpstreamHead(request, upstreamPort, session.UpstreamCookie, webSocket);
        await WriteAsciiAsync(upstreamStream, requestHead, ct).ConfigureAwait(false);
        if (webSocket)
            // WebSocket 升级请求：把请求头之后已预读的帧字节按原顺序交给上游。
            await reader.WritePendingToAsync(upstreamStream, ct).ConfigureAwait(false);
        else
        {
            await ForwardRequestBodyAsync(reader, upstreamStream, request, ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (connection.Uploading && _connections.Contains(connection))
                    _lastLegalRequestTimestamp = _time.GetTimestamp();
                connection.Uploading = false;
            }
        }

        var responseReader = new ConnectionReader(upstreamStream, Restricted && request.Method == "GET" &&
            request.Target.StartsWith("/plugins/", StringComparison.Ordinal));
        HttpHead response;
        while (true)
        {
            var rawHead = await responseReader.ReadHeadAsync(ct).ConfigureAwait(false);
            if (rawHead is null)
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "上游响应无效。", false, ct).ConfigureAwait(false);
                return;
            }

            var parsed = HttpHead.ParseResponse(Encoding.ASCII.GetString(rawHead));
            if (parsed is null)
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "上游响应无效。", false, ct).ConfigureAwait(false);
                return;
            }

            if (!ValidFraming(parsed) ||
                Restricted && parsed.TryGet("Location", out var redirect) && redirect != "/" ||
                parsed.TryGet("Location", out var location) && !AllowsLocation(location) ||
                parsed.StatusCode == 101 && (!webSocket || !IsWebSocketUpgrade(parsed)))
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "拒绝上游响应。", false, ct).ConfigureAwait(false);
                return;
            }
            response = parsed;
            if (response.StatusCode == 101 || !response.IsInformational) break;
            await WriteResponseHeadAsync(client, response, false, ct).ConfigureAwait(false);
        }

        if (webSocket && response.StatusCode == 101)
        {
            await WriteResponseHeadAsync(client, response, false, ct).ConfigureAwait(false);
            await responseReader.WritePendingToAsync(client, ct).ConfigureAwait(false);
            _log?.Invoke("portal: socket upgraded");
            lock (_gate)
            {
                _activeWebSockets++;
            }

            try
            {
                // 任一方向结束（对端关闭、取消或异常）都必须取消另一方向，避免半开连接把双向泵永久挂住。
                using var pump = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var clientToUpstream = client.CopyToAsync(upstreamStream, pump.Token);
                var upstreamToClient = upstreamStream.CopyToAsync(client, pump.Token);
                await Task.WhenAny(clientToUpstream, upstreamToClient).ConfigureAwait(false);
                await pump.CancelAsync().ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(clientToUpstream, upstreamToClient).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            finally
            {
                lock (_gate)
                {
                    _activeWebSockets--;
                }
            }

            return;
        }

        if (Restricted && request.Method == "GET" && request.Target == "/" && response.StatusCode == 200 &&
            response.TryGet("Content-Type", out var contentType) && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
        {
            // Only buffer the bounded root document. Resources, uploads and downloads remain streamed.
            const int limit = 2 * 1024 * 1024;
            using var body = new MemoryStream();
            if (!response.TryGet("Content-Encoding", out _) && response.TryGet("Content-Length", out var len) &&
                int.TryParse(len, NumberStyles.None, CultureInfo.InvariantCulture, out var length) && length is > 0 and <= limit)
                await responseReader.CopyExactToAsync(body, length, ct).ConfigureAwait(false);
            else if (!response.TryGet("Content-Encoding", out _) && response.TryGet("Transfer-Encoding", out var encoding) &&
                encoding.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                await responseReader.CopyChunkedToAsync(body, ct, limit).ConfigureAwait(false);
            else
            {
                await WriteErrorAsync(client, 502, "Bad Gateway", "不支持当前页面编码或大小。", false, ct).ConfigureAwait(false);
                return;
            }
            var html = body.ToArray();
            await WriteResponseHeadAsync(client, response, true, ct, html).ConfigureAwait(false);
            await client.WriteAsync(html, ct).ConfigureAwait(false);
        }
        else
        {
            await WriteResponseHeadAsync(client, response, true, ct).ConfigureAwait(false);
            await ForwardResponseBodyAsync(response, responseReader, client, request.Method == "HEAD", ct)
                .ConfigureAwait(false);
        }
        if (request.Method == "GET" && PathOf(request.Target) == "/" && response.StatusCode == 200 &&
            response.TryGet("Content-Type", out var mime) && mime.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) &&
            !ct.IsCancellationRequested && _generation() == session.Generation)
            RootServed?.Invoke(session.Generation);
    }

    private string BuildUpstreamHead(HttpHead request, int upstreamPort, string upstreamCookie, bool webSocket)
    {
        var upstreamHost = FormattableString.Invariant($"127.0.0.1:{upstreamPort}");
        var proxyOrigin = FormattableString.Invariant($"http://127.0.0.1:{_proxyPort}");

        var builder = new StringBuilder();
        builder.Append(request.StartLine).Append("\r\n");
        var hostWritten = false;
        var originWritten = false;
        var refererWritten = false;
        var cookieWritten = false;
        foreach (var (name, value) in request.Headers)
            if (Restricted && request.Target == "/" &&
                name.ToLowerInvariant() is "accept-encoding" or "if-none-match" or "if-modified-since" or "range") continue;
            else if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
            {
                if (hostWritten) continue;
                builder.Append("Host: ").Append(upstreamHost).Append("\r\n");
                hostWritten = true;
            }
            else if (string.Equals(name, "Origin", StringComparison.OrdinalIgnoreCase))
            {
                if (originWritten) continue;
                builder.Append("Origin: http://").Append(upstreamHost).Append("\r\n");
                originWritten = true;
            }
            else if (string.Equals(name, "Referer", StringComparison.OrdinalIgnoreCase))
            {
                if (refererWritten) continue;
                if (!value.StartsWith(proxyOrigin, StringComparison.Ordinal) ||
                    !IsOriginBoundary(value, proxyOrigin.Length) || value.Contains(LaunchPath, StringComparison.Ordinal) ||
                    QueryValue(value, "token") is not null) continue;
                var rewritten = FormattableString.Invariant($"http://{upstreamHost}{value[proxyOrigin.Length..]}");
                builder.Append("Referer: ").Append(rewritten).Append("\r\n");
                refererWritten = true;
            }
            else if (string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase))
            {
                if (cookieWritten) continue;
                builder.Append("Cookie: ").Append(upstreamCookie).Append("\r\n");
                cookieWritten = true;
            }
            else if (PrivateHeader(name) || name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "Forwarded", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase))
            {
            }
            else
            {
                builder.Append(name).Append(": ").Append(value).Append("\r\n");
            }

        if (!hostWritten) builder.Append("Host: ").Append(upstreamHost).Append("\r\n");
        if (!cookieWritten) builder.Append("Cookie: ").Append(upstreamCookie).Append("\r\n");
        builder.Append(webSocket ? "Connection: Upgrade\r\n" : "Connection: close\r\n");
        builder.Append("\r\n");
        return builder.ToString();
    }

    private static bool IsOriginBoundary(string value, int offset)
    {
        return value.Length == offset || (value.Length > offset && value[offset] is '/' or '?' or '#');
    }

    private static bool PrivateHeader(string name) => name.ToLowerInvariant() is
        "authorization" or "proxy-authorization" or "proxy-authenticate" or "www-authenticate" or
        "authentication-info" or "set-cookie" or "set-cookie2" or "cookie" or "refresh" or "trailer" or
        "referrer-policy" or "access-control-allow-origin" or "access-control-allow-credentials";

    internal static bool AllowsTarget(string method, string target, bool origin, bool upgrade)
    {
        if (!target.StartsWith('/') || target.StartsWith("//", StringComparison.Ordinal) ||
            target.Contains('\\') || target.Contains('#') || target.Any(char.IsControl) ||
            QueryValue(target, "token") is not null) return false;
        if (upgrade) return method == "GET" && origin;
        return method is "GET" or "HEAD" || origin && method is ("POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS");
    }

    internal static bool AllowsLocation(string value) =>
        AllowsTarget("GET", value, false, false) && PathOf(value) != LaunchPath &&
        QueryValue(value, "nonce") is null && !value.Contains(';');

    private static bool ValidFraming(HttpHead head)
    {
        if (head.TryGet("Transfer-Encoding", out var coding))
            return !head.TryGet("Content-Length", out _) && coding.Equals("chunked", StringComparison.OrdinalIgnoreCase);
        return !head.TryGet("Content-Length", out var value) ||
               long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsWebSocketUpgrade(HttpHead request)
    {
        return request.TryGet("Upgrade", out var upgrade) &&
               upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase) &&
               request.TryGet("Connection", out var connection) &&
               connection.Split(',').Any(v => v.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     处理宿主桥接请求：在代理内部完成鉴权后直接由 <see cref="PortalHostBridgeRouter" /> 分发，
    ///     绝不转发给上游；请求体严格限制在 <see cref="PortalHostBridgeRouter.MaxRequestBodyBytes" /> 以内。
    /// </summary>
    private async Task HandleHostBridgeAsync
    (
        NetworkStream client,
        ConnectionReader reader,
        HttpHead request,
        string requestPath,
        CancellationToken ct
    )
    {
        PortalHostBridgeResult result;
        try
        {
            PortalHostBridgeResult? bodyError;
            var body = await ReadHostBridgeBodyAsync(reader, request, ct).ConfigureAwait(false);
            bodyError = body.Error;
            if (bodyError is not null)
            {
                result = bodyError;
            }
            else
            {
                result = await PortalHostBridgeRouter
                    .DispatchAsync(request.Method, requestPath, body.Bytes, HostBridge, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = PortalHostBridgeResult.Error(
                500,
                PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR,
                "宿主桥接内部错误");
        }

        await WriteHostBridgeResponseAsync(client, result, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     按请求头中的长度或分块编码读取宿主桥接请求体，并严格执行大小上限。
    /// </summary>
    private static async Task<(ReadOnlyMemory<byte> Bytes, PortalHostBridgeResult? Error)> ReadHostBridgeBodyAsync
    (
        ConnectionReader reader,
        HttpHead request,
        CancellationToken ct
    )
    {
        try
        {
            if (request.TryGet("Transfer-Encoding", out var transferEncoding) &&
                transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                using var chunkedBody = new MemoryStream();
                await reader.CopyChunkedToAsync(chunkedBody, ct, PortalHostBridgeRouter.MaxRequestBodyBytes)
                    .ConfigureAwait(false);
                return (chunkedBody.ToArray(), null);
            }

            if (request.TryGet("Content-Length", out var lengthText))
            {
                if (!long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
                    length < 0)
                {
                    return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                        400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON, "请求体长度无效"));
                }

                if (length > PortalHostBridgeRouter.MaxRequestBodyBytes)
                {
                    return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                        413, PortalHostBridgeCodes.HOST_BRIDGE_BODY_TOO_LARGE, "请求体超出大小限制"));
                }

                if (length > 0)
                {
                    using var fixedBody = new MemoryStream((int)length);
                    await reader.CopyExactToAsync(fixedBody, length, ct).ConfigureAwait(false);
                    return (fixedBody.ToArray(), null);
                }
            }

            return (ReadOnlyMemory<byte>.Empty, null);
        }
        catch (InvalidDataException e)
        {
            if (string.Equals(e.Message, "PORTAL_ROOT_TOO_LARGE", StringComparison.Ordinal))
            {
                return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                    413, PortalHostBridgeCodes.HOST_BRIDGE_BODY_TOO_LARGE, "请求体超出大小限制"));
            }

            return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON, "请求体不是有效的 JSON"));
        }
        catch (EndOfStreamException)
        {
            return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON, "请求体不完整"));
        }
        catch (IOException)
        {
            return (ReadOnlyMemory<byte>.Empty, PortalHostBridgeResult.Error(
                400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON, "请求体读取失败"));
        }
    }

    /// <summary>
    ///     写出宿主桥接 JSON 响应；固定安全响应头，且不透出上游 Cookie、启动令牌或异常信息。
    ///     序列化失败时记录脱敏日志并回退到静态 500 响应，绝不零字节关闭连接。
    /// </summary>
    private async Task WriteHostBridgeResponseAsync
    (
        NetworkStream client,
        PortalHostBridgeResult result,
        CancellationToken ct
    )
    {
        byte[] bytes;
        var statusCode = result.StatusCode;
        try
        {
            bytes = PortalHostBridgeResult.SerializeResponse(result);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 只记录异常类型名，绝不记录响应正文、凭据或堆栈。
            _log?.Invoke($"portal: host bridge serialization failed ({e.GetType().Name})");
            bytes = HostBridgeSerializationFallbackBody;
            statusCode = 500;
        }

        var reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            410 => "Gone",
            413 => "Content Too Large",
            500 => "Internal Server Error",
            502 => "Bad Gateway",
            503 => "Service Unavailable",
            _ => "Error"
        };
        var builder = new StringBuilder();
        builder.Append(FormattableString.Invariant($"HTTP/1.1 {statusCode} {reason}\r\n"));
        builder.Append("Content-Type: application/json; charset=utf-8\r\n");
        builder.Append(FormattableString.Invariant($"Content-Length: {bytes.Length}\r\n"));
        builder.Append("Cache-Control: no-store\r\n");
        builder.Append("Referrer-Policy: no-referrer\r\n");
        builder.Append("X-Content-Type-Options: nosniff\r\n");
        builder.Append("Connection: close\r\n\r\n");
        await WriteAsciiAsync(client, builder.ToString(), ct).ConfigureAwait(false);
        await client.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private static async Task ForwardRequestBodyAsync
    (
        ConnectionReader reader,
        Stream upstream,
        HttpHead request,
        CancellationToken ct
    )
    {
        if (request.TryGet("Transfer-Encoding", out var transferEncoding) &&
            transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            await reader.CopyChunkedToAsync(upstream, ct).ConfigureAwait(false);
            return;
        }

        if (request.TryGet("Content-Length", out var lengthText) &&
            long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) &&
            length > 0)
        {
            await reader.CopyExactToAsync(upstream, length, ct).ConfigureAwait(false);
            return;
        }

        // A request without framing has no body. Do not forward pipelined bytes as an authenticated request.
    }

    private static async Task ForwardResponseBodyAsync
    (
        HttpHead response,
        ConnectionReader reader,
        Stream client,
        bool isHeadRequest,
        CancellationToken ct
    )
    {
        if (isHeadRequest || response.StatusCode is 204 or 304) return;
        if (response.TryGet("Transfer-Encoding", out var transferEncoding) &&
            transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            await reader.CopyChunkedToAsync(client, ct).ConfigureAwait(false);
            return;
        }

        if (response.TryGet("Content-Length", out var lengthText) &&
            long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            if (length > 0) await reader.CopyExactToAsync(client, length, ct).ConfigureAwait(false);
            return;
        }

        await reader.CopyToEndAsync(client, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------
    // 原始 HTTP 读写
    // ------------------------------------------------------------------------------------------------

    private static async Task WriteAsciiAsync(Stream stream, string text, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct).ConfigureAwait(false);
    }

    public async Task ExportAsync(string raw, WebGeneration bound, Stream destination, CancellationToken ct)
    {
        var mime = PortalTransfer.Export(raw, _proxyPort);
        string secret;
        lock (_gate)
        {
            if (!Restricted || mime == null || _sessions.Count != 1 || _sessions[0].Generation != bound ||
                _generation() != bound || !_isUpstreamEligible()) throw new InvalidOperationException("PORTAL_STALE");
            secret = Convert.ToHexStringLower(_sessions[0].Secret);
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        lifetime.CancelAfter(TimeSpan.FromMinutes(2));
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, raw);
        request.Headers.Add("Cookie", $"{PortalCookieName}={secret}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, lifetime.Token)
            .ConfigureAwait(false);
        var headers = response.Content.Headers;
        if (response.StatusCode != HttpStatusCode.OK || headers.ContentLength > PortalTransfer.ExportLimit ||
            headers.ContentType?.MediaType != mime && !(mime == "text/markdown" && headers.ContentType?.MediaType == "text/plain"))
            throw new InvalidDataException("PORTAL_EXPORT_DENIED");
        await using var input = await response.Content.ReadAsStreamAsync(lifetime.Token).ConfigureAwait(false);
        await PortalTransfer.CopyAsync(input, destination, mime, PortalTransfer.ExportLimit, lifetime.Token).ConfigureAwait(false);
    }

    private bool AllowedInContainer(HttpHead request)
    {
        if (request.TryGet("Sec-Fetch-Dest", out var dest) &&
            dest is "iframe" or "frame" or "worker" or "serviceworker" or "sharedworker" or "object") return false;
        var kind = IsWebSocketUpgrade(request) ? PortalRequestKind.Socket :
            request.Method is not ("GET" or "HEAD") ? PortalRequestKind.Form :
            dest == "document" || PathOf(request.Target) == "/" ? PortalRequestKind.Navigate : PortalRequestKind.Resource;
        var scheme = kind == PortalRequestKind.Socket ? "ws" : "http";
        var raw = FormattableString.Invariant($"{scheme}://127.0.0.1:{_proxyPort}{request.Target}");
        var current = _generation();
        return PortalNavigation.Decide(raw, kind, _proxyPort, current, current, null, false)
            == PortalDecision.Allow;
    }

    private async Task WriteResponseHeadAsync
    (
        NetworkStream client,
        HttpHead response,
        bool forceClose,
        CancellationToken ct,
        byte[]? root = null
    )
    {
        var builder = new StringBuilder();
        builder.Append(response.StartLine).Append("\r\n");
        foreach (var (name, value) in response.Headers)
        {
            if (PrivateHeader(name)) continue;
            if (root != null && name.ToLowerInvariant() is "transfer-encoding" or "content-length") continue;
            if (Restricted && name.ToLowerInvariant() is "link" or "alt-svc" or "report-to" or "nel" or
                "reporting-endpoints" or "clear-site-data" or "service-worker-allowed" or "cache-control") continue;
            if (forceClose &&
                (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(name, "Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase)))
                continue;
            builder.Append(name).Append(": ").Append(value).Append("\r\n");
        }

        builder.Append("Referrer-Policy: no-referrer\r\n");
        if (Restricted)
        {
            var scripts = root == null ? "" :
                await PortalBootAsset.ScriptPolicyAsync(BootLayout, root, ct).ConfigureAwait(false);
            if (root != null) builder.Append(FormattableString.Invariant($"Content-Length: {root.Length}\r\n"));
            builder.Append("Content-Security-Policy: default-src 'none'; base-uri 'none'; frame-ancestors 'none'; ")
                .Append("frame-src 'none'; worker-src blob:; object-src 'none'; form-action 'self'; ")
                .Append("script-src 'self'").Append(scripts)
                .Append("; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; ")
                .Append("font-src 'self' data:; media-src 'self' blob:; manifest-src 'self'; connect-src 'self' ")
                .Append(FormattableString.Invariant($"ws://127.0.0.1:{_proxyPort}/api/remote.mux\r\n"))
                .Append("Permissions-Policy: camera=(), microphone=(), geolocation=(), clipboard-read=(), clipboard-write=()\r\n")
                .Append("X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\n");
        }
        if (forceClose) builder.Append("Connection: close\r\n");
        builder.Append("\r\n");
        await WriteAsciiAsync(client, builder.ToString(), ct).ConfigureAwait(false);
    }

    private static async Task WriteErrorAsync
    (
        NetworkStream client,
        int statusCode,
        string reason,
        string body,
        bool clearCookie,
        CancellationToken ct
    )
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var builder = new StringBuilder();
        builder.Append(FormattableString.Invariant($"HTTP/1.1 {statusCode} {reason}\r\n"));
        builder.Append("Content-Type: text/plain; charset=utf-8\r\n");
        builder.Append(FormattableString.Invariant($"Content-Length: {bodyBytes.Length}\r\n"));
        builder.Append("Cache-Control: no-store\r\n");
        builder.Append("Referrer-Policy: no-referrer\r\n");
        if (clearCookie)
            builder.Append
                (
                 FormattableString.Invariant
                     (
                      $"Set-Cookie: {PortalCookieName}=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict\r\n"
                     )
                );
        builder.Append("Connection: close\r\n\r\n");
        await WriteAsciiAsync(client, builder.ToString(), ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0) await client.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
    }

    private Task WriteTicketRejectedAsync(NetworkStream client, CancellationToken ct)
    {
        _log?.Invoke("portal: rejected launch ticket");
        return WriteErrorAsync(client, 403, "Forbidden", TicketRejectedBody, false, ct);
    }

    private bool TryConsumeLanding(HttpHead request)
    {
        if (request.Method != "GET" || request.Target != "/" || request.TryGet("Upgrade", out _) ||
            TryGetCookie(request, PortalCookieName, out _) ||
            !request.TryGet("Accept", out var accept) || !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
            request.TryGet("Sec-Fetch-Dest", out var dest) && dest != "document" ||
            request.TryGet("Sec-Fetch-Mode", out var mode) && mode != "navigate")
            return false;

        lock (_gate)
        {
            if (_pendingLanding is not { } issued || _sessions.Count == 0) return false;
            _pendingLanding = null;
            var last = _sessions[^1];
            return _time.GetElapsedTime(issued) < TimeSpan.FromSeconds(5) && _isUpstreamEligible() &&
                _getUpstreamPort() == last.Port && _generation() == last.Generation &&
                _tokenSource.TokenRevision == last.TokenRevision && !string.IsNullOrWhiteSpace(_tokenSource.Token);
        }
    }

    private static Task WriteLandingRetryAsync(NetworkStream client, CancellationToken ct)
    {
        const string body = "<!doctype html><meta charset=utf-8><meta http-equiv=refresh content=\"0;url=/\">" +
                            "<title>DSH</title><a href=\"/\">Continue</a>";
        const string head = "HTTP/1.1 401 Unauthorized\r\nContent-Type: text/html; charset=utf-8\r\n" +
                            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
                            "Content-Security-Policy: default-src 'none'; frame-ancestors 'none'; base-uri 'none'\r\n" +
                            "X-Content-Type-Options: nosniff\r\nConnection: close\r\n";
        return WriteAsciiAsync(client, head + FormattableString.Invariant($"Content-Length: {body.Length}\r\n\r\n{body}"), ct);
    }

    private Task WriteUnauthorizedAsync(NetworkStream client, string kind, bool presented, CancellationToken ct)
    {
        bool clear;
        lock (_gate) clear = presented && _sessions.Count == 0 && _tickets.Count == 0;
        _log?.Invoke($"portal: rejected unauthorized request ({kind}, {(presented ? "invalid" : "missing")})");
        return WriteErrorAsync(client, 401, "Unauthorized", UnauthorizedBody, clear, ct);
    }

    // ------------------------------------------------------------------------------------------------
    // 释放排空窗口的收尾
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    ///     排空窗口内处理一个释放后才被接受的连接：先有界消费入站请求头，回复 <c>401</c>，再半关闭并排空剩余入站数据。
    ///     关闭仍带未读入站数据的 socket 会发出 RST（Windows 上稳定复现，Linux 上也会给客户端制造竞态），
    ///     浏览器把已经收到的 <c>401</c> 看成“连接被重置”并抛出 <c>HttpRequestException</c>；
    ///     这正好违背排空窗口“明确 401 而不是重置”的目的，所以必须先读后关。
    /// </summary>
    private async Task RejectAfterDisposeAsync
    (
        NetworkStream client,
        ConnectionReader reader,
        CancellationToken ct
    )
    {
        using (var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            readDeadline.CancelAfter(InboundDrainTimeout);
            try
            {
                await reader.ReadHeadAsync(readDeadline.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or SocketException
                                        or ObjectDisposedException)
            {
                // 对端没有在期限内发来完整请求头（或连接已中断）：仍回复 401，语义不受影响。
            }
        }

        await WriteUnauthorizedAsync(client, "drain", false, ct).ConfigureAwait(false);

        try
        {
            client.Socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // 对端已先关闭：没有需要排空的入站数据。
            return;
        }

        using var discardDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        discardDeadline.CancelAfter(InboundDrainTimeout);
        var buffer = new byte[1024];
        try
        {
            while (await client.ReadAsync(buffer.AsMemory(), discardDeadline.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException
                                    or ObjectDisposedException)
        {
            // 排空仅用于避免 RST，读失败无需向调用方报告。
        }
    }

    // ------------------------------------------------------------------------------------------------
    // 解析与查询辅助
    // ------------------------------------------------------------------------------------------------

    private void RemoveExpiredTicketsLocked(long now)
    {
        for (var i = _tickets.Count - 1; i >= 0; i--)
            if (_time.GetElapsedTime(_tickets[i].IssuedAt, now) >= TicketLifetime)
                _tickets.RemoveAt(i);
    }

    /// <summary>
    ///     解析 HTTP 请求目标中的路径。绝对形式（<c>http(s)://host/path?query</c>）交给 <see cref="Uri.AbsolutePath" />；
    ///     以 <c>/</c> 开头的 origin-form（浏览器实际发送的形式）必须先按原始字符串剥离 <c>?</c> 与 <c>#</c>，
    ///     不能交给 <see cref="Uri.TryCreate(string?, UriKind, out Uri?)" />：在 Linux / Android 上它会把
    ///     <c>/__dshmobile/launch?nonce=…</c> 当作本地文件路径，生成
    ///     <c>file:///__dshmobile/launch%3Fnonce=…</c>，使 <see cref="Uri.AbsolutePath" /> 与 <see cref="Uri.Query" /> 全部错位。
    /// </summary>
    internal static string PathOf(string target)
    {
        if (TryParseHttpAbsoluteTarget(target, out var absolute)) return absolute.AbsolutePath;
        return StripQueryAndFragment(target);
    }

    /// <summary>
    ///     读取请求目标中的查询参数值。绝对形式使用 <see cref="Uri.Query" />；origin-form 按原始字符串截取
    ///     <c>?</c> 之后、<c>#</c> 之前的部分。
    /// </summary>
    internal static string? QueryValue(string target, string name)
    {
        string query;
        if (TryParseHttpAbsoluteTarget(target, out var absolute))
        {
            query = absolute.Query;
        }
        else
        {
            var separator = target.IndexOf('?', StringComparison.Ordinal);
            if (separator < 0) return null;
            query = target[separator..];
            var fragment = query.IndexOf('#', StringComparison.Ordinal);
            if (fragment >= 0) query = query[..fragment];
        }

        if (query.StartsWith('?')) query = query[1..];
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var key = separator < 0 ? part : part[..separator];
            try
            {
                if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.Ordinal)) continue;
                return separator < 0 ? string.Empty : Uri.UnescapeDataString(part[(separator + 1)..]);
            }
            catch (UriFormatException)
            {
            }
        }

        return null;
    }

    /// <summary>
    ///     仅当目标不是以 <c>/</c> 开头的 origin-form，且能被解析成 <c>http</c> / <c>https</c> 绝对 URI 时返回 <c>true</c>。
    ///     Linux / Android 上的 <see cref="Uri.TryCreate(string?, UriKind, out Uri?)" /> 会把 <c>/</c> 开头的路径解释为
    ///     本地 <c>file://</c> URI，因此必须先排除 origin-form，再限定协议为 HTTP(S)。
    /// </summary>
    private static bool TryParseHttpAbsoluteTarget
    (
        string target,
        [NotNullWhen(true)] out Uri? absolute
    )
    {
        absolute = null;
        if (target.StartsWith('/')) return false;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        absolute = parsed;
        return true;
    }

    private static string StripQueryAndFragment(string target)
    {
        var end = target.IndexOf('?', StringComparison.Ordinal);
        var fragment = target.IndexOf('#', StringComparison.Ordinal);
        if (end < 0 || (fragment >= 0 && fragment < end)) end = fragment;
        return end < 0 ? target : target[..end];
    }

    private static bool TryGetCookie(HttpHead request, string name, out string value)
    {
        value = string.Empty;
        if (!request.TryGet("Cookie", out var header)) return false;
        foreach (var part in header.Split(';'))
        {
            var pair = part.Trim();
            var separator = pair.IndexOf('=');
            if (separator <= 0) continue;
            if (!string.Equals(pair[..separator], name, StringComparison.Ordinal)) continue;
            value = pair[(separator + 1)..];
            return true;
        }

        return false;
    }

    private sealed record PendingTicket(byte[] Nonce, long TokenRevision, long IssuedAt, int Port, WebGeneration Generation);

    private sealed record PortalSession(byte[] Secret, string UpstreamCookie, long TokenRevision, int Port, WebGeneration Generation);

    /// <summary>
    ///     单条代理连接：持有客户端与（可选）上游 socket 以及取消源，吊销时在锁外统一关闭。
    /// </summary>
    private sealed class ProxyConnection : IDisposable
    {
        public bool Uploading { get; set; }
        private readonly Lock _sync = new();
        private int _disposed;
        private TcpClient? _upstream;

        public ProxyConnection(TcpClient client, CancellationTokenSource cancellation)
        {
            Client = client;
            Cancellation = cancellation;
            Token = cancellation.Token;
        }

        public TcpClient Client { get; }

        public CancellationTokenSource Cancellation { get; }

        public CancellationToken Token { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            TcpClient? upstream;
            lock (_sync)
            {
                upstream = _upstream;
                _upstream = null;
            }

            Client.Dispose();
            upstream?.Dispose();
            Cancellation.Dispose();
        }

        /// <summary>登记上游 socket；若连接已被吊销则立即关闭上游并返回 <c>false</c>。</summary>
        public bool AttachUpstream(TcpClient upstream)
        {
            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    upstream.Dispose();
                    return false;
                }

                _upstream = upstream;
                return true;
            }
        }
    }

    /// <summary>
    ///     带预读缓冲的 HTTP 流读取器：读取头部后保留缓冲区中紧随头部的 body 字节，供转发时按原顺序写出。
    /// </summary>
    private sealed class ConnectionReader
    {
        private readonly Stream _stream;
        private byte[] _buffer = new byte[16 * 1024];
        private int _end;
        private bool _eof;
        private int _start;

        private readonly bool _pluginResponse;
        private long _forwarded;

        public ConnectionReader(Stream stream, bool pluginResponse = false)
        {
            _stream = stream;
            _pluginResponse = pluginResponse;
        }

        public int BufferedCount => _end - _start;

        /// <summary>读取到 <c>\r\n\r\n</c> 为止的头部（不含终止符），并保留其后已预读的字节。</summary>
        public async Task<byte[]?> ReadHeadAsync(CancellationToken ct)
        {
            while (true)
            {
                for (var i = _start; i + 3 < _end; i++)
                    if (_buffer[i] == (byte)'\r' &&
                        _buffer[i + 1] == (byte)'\n' &&
                        _buffer[i + 2] == (byte)'\r' &&
                        _buffer[i + 3] == (byte)'\n')
                    {
                        var head = new byte[i - _start];
                        Buffer.BlockCopy(_buffer, _start, head, 0, head.Length);
                        _start = i + 4;
                        return head;
                    }

                if (_end - _start >= MaxHeadBytes)
                    throw new InvalidDataException("HTTP headers exceeded the size limit");
                if (_eof) return _start == _end ? null : throw new EndOfStreamException();

                EnsureCapacityForRead();
                var read = await _stream.ReadAsync(_buffer.AsMemory(_end), ct).ConfigureAwait(false);
                if (read == 0)
                    _eof = true;
                else
                    _end += read;
            }
        }

        /// <summary>把缓冲区中尚未消费的预读字节按原顺序写入目标流。</summary>
        public async Task WritePendingToAsync(Stream destination, CancellationToken ct)
        {
            if (_start == _end) return;
            var pending = new ReadOnlyMemory<byte>(_buffer, _start, _end - _start);
            _start = _end;
            await destination.WriteAsync(pending, ct).ConfigureAwait(false);
        }

        /// <summary>精确转发指定长度的字节（先消费预读字节，再从流中补足）。</summary>
        public async Task CopyExactToAsync(Stream destination, long count, CancellationToken ct)
        {
            // Grow only after parsing the headers. Preserve any prefetched chunk or trailer bytes.
            if (_pluginResponse && _buffer.Length < 64 * 1024)
            {
                _forwarded += Math.Min(count, 128 * 1024);
                if (_forwarded >= 128 * 1024) Array.Resize(ref _buffer, 64 * 1024);
            }
            while (count > 0)
            {
                if (!await EnsureBufferedAsync(ct).ConfigureAwait(false)) throw new EndOfStreamException();
                var take = (int)Math.Min(BufferedCount, count);
                var chunk = new ReadOnlyMemory<byte>(_buffer, _start, take);
                _start += take;
                count -= take;
                await destination.WriteAsync(chunk, ct).ConfigureAwait(false);
            }
        }

        /// <summary>按 chunked 编码转发请求体或响应体（含 trailer）。</summary>
        public async Task CopyChunkedToAsync(Stream destination, CancellationToken ct, int? decodeLimit = null)
        {
            while (true)
            {
                var line = await ReadLineAsync(ct).ConfigureAwait(false) ?? throw new EndOfStreamException();
                var sizeText = line;
                var separator = sizeText.IndexOf(';');
                if (separator >= 0) sizeText = sizeText[..separator];
                if (!long.TryParse
                        (sizeText.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size) ||
                    size < 0)
                    throw new InvalidDataException("invalid chunk size");

                if (decodeLimit is { } limit)
                {
                    if (size > limit - destination.Length) throw new InvalidDataException("PORTAL_ROOT_TOO_LARGE");
                }
                else await WriteAsciiAsync(destination, size.ToString("X", CultureInfo.InvariantCulture) + "\r\n", ct).ConfigureAwait(false);
                if (size == 0)
                    while (true)
                    {
                        var trailer = await ReadLineAsync(ct).ConfigureAwait(false) ?? throw new EndOfStreamException();
                        if (trailer.Length != 0) continue;
                        if (decodeLimit == null) await WriteAsciiAsync(destination, "\r\n", ct).ConfigureAwait(false);
                        return;
                    }

                await CopyExactToAsync(destination, size, ct).ConfigureAwait(false);
                var crlf = new byte[2];
                await ReadExactIntoAsync(crlf, ct).ConfigureAwait(false);
                if (crlf[0] != '\r' || crlf[1] != '\n') throw new InvalidDataException("invalid chunk terminator");
                if (decodeLimit == null) await destination.WriteAsync(crlf, ct).ConfigureAwait(false);
            }
        }

        /// <summary>把剩余全部字节（含预读字节）流式写入目标流，直到上游关闭。</summary>
        public async Task CopyToEndAsync(Stream destination, CancellationToken ct)
        {
            await WritePendingToAsync(destination, ct).ConfigureAwait(false);
            await _stream.CopyToAsync(destination, ct).ConfigureAwait(false);
        }

        private async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            var bytes = new List<byte>(128);
            while (true)
            {
                if (!await EnsureBufferedAsync(ct).ConfigureAwait(false))
                    return bytes.Count == 0 ? null : throw new EndOfStreamException();
                var value = _buffer[_start++];
                if (value == (byte)'\n')
                {
                    if (bytes.Count > 0 && bytes[^1] == (byte)'\r') bytes.RemoveAt(bytes.Count - 1);
                    return Encoding.ASCII.GetString(bytes.ToArray());
                }

                bytes.Add(value);
                if (bytes.Count > MaxHeadBytes) throw new InvalidDataException("HTTP line exceeded the size limit");
            }
        }

        private async Task ReadExactIntoAsync(byte[] destination, CancellationToken ct)
        {
            var offset = 0;
            while (offset < destination.Length)
            {
                if (!await EnsureBufferedAsync(ct).ConfigureAwait(false)) throw new EndOfStreamException();
                var take = Math.Min(BufferedCount, destination.Length - offset);
                Buffer.BlockCopy(_buffer, _start, destination, offset, take);
                _start += take;
                offset += take;
            }
        }

        private async Task<bool> EnsureBufferedAsync(CancellationToken ct)
        {
            if (_start < _end) return true;
            if (_eof) return false;
            _start = 0;
            _end = 0;
            var read = await _stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                _eof = true;
                return false;
            }

            _end = read;
            return true;
        }

        private void EnsureCapacityForRead()
        {
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }

            if (_end < _buffer.Length) return;
            var next = Math.Min(Math.Max(_buffer.Length * 2, 16 * 1024), MaxReadBufferBytes);
            if (next <= _buffer.Length) throw new InvalidDataException("HTTP headers exceeded the size limit");
            Array.Resize(ref _buffer, next);
        }
    }

    private sealed class HttpHead
    {
        private readonly Dictionary<string, string> _lookup;

        private HttpHead
        (
            string startLine,
            string method,
            string target,
            int statusCode,
            List<(string Name, string Value)> headers
        )
        {
            StartLine = startLine;
            Method = method;
            Target = target;
            StatusCode = statusCode;
            Headers = headers;
            _lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in headers)
                _lookup[name] = _lookup.TryGetValue(name, out var existing)
                                    ? $"{existing}; {value}"
                                    : value;
        }

        public string StartLine { get; }

        public string Method { get; }

        public string Target { get; }

        public int StatusCode { get; }

        public bool IsInformational => StatusCode is >= 100 and < 200 && StatusCode != 101;

        public IReadOnlyList<(string Name, string Value)> Headers { get; }

        public bool TryGet(string name, out string value)
        {
            return _lookup.TryGetValue(name, out value!);
        }

        public static HttpHead? ParseRequest(string head)
        {
            var lines = head.Split("\r\n");
            if (!ValidLines(lines)) return null;
            var parts = lines[0].Split(' ', 3);
            if (parts.Length < 3 || parts[0].Length == 0 || parts[1].Length == 0 ||
                parts[2] is not ("HTTP/1.1" or "HTTP/1.0")) return null;
            return new HttpHead(lines[0], parts[0], parts[1], 0, ParseHeaders(lines));
        }

        public static HttpHead? ParseResponse(string head)
        {
            var lines = head.Split("\r\n");
            if (!ValidLines(lines)) return null;
            var parts = lines[0].Split(' ', 3);
            if (parts.Length < 2 || parts[0] is not ("HTTP/1.1" or "HTTP/1.0") ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var statusCode) ||
                statusCode is < 100 or > 599)
                return null;
            return new HttpHead(lines[0], string.Empty, string.Empty, statusCode, ParseHeaders(lines));
        }

        private static bool ValidLines(string[] lines)
        {
            if (lines.Length == 0 || lines[0].Length == 0 || lines[0].Any(char.IsControl)) return false;
            foreach (var line in lines.AsSpan(1))
            {
                var separator = line.IndexOf(':');
                if (separator <= 0 || line.Any(c => c != '\t' && char.IsControl(c))) return false;
                foreach (var c in line.AsSpan(0, separator))
                    if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_|~".Contains(c) && c != (char)96)
                        return false;
            }
            return true;
        }

        private static List<(string Name, string Value)> ParseHeaders(string[] lines)
        {
            var headers = new List<(string Name, string Value)>(lines.Length);
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var separator = line.IndexOf(':');
                if (separator <= 0) continue;
                var name = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                if (name.Length > 0) headers.Add((name, value));
            }

            return headers;
        }
    }
}
