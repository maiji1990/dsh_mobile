using DshMobile.Core.Contracts;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Remote;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace DshMobile.Runtime.Tests;

/// <summary>
/// 远程目标隔离（W16）强类型契约测试：覆盖隔离判定、协调器租约、主机密钥与凭据脱敏。
/// </summary>
public sealed class RemoteTargetIsolationW16Tests
{
    private const string LeakedToken = "secret-remote-token-xyz";

    private static readonly string[] AllDimensions =
    [
        "Cookie",
        "DomStorage",
        "Cache",
        "ServiceWorker",
        "WebSocket",
        "DownloadCallback",
    ];

    [Fact]
    public void LoopbackPortOnly_IsRejectedAsIsolationProof_AndEmbeddedStaysDisabled()
    {
        AssertPortOnlyInsufficient(RemoteTargetIsolationPolicy.EvaluateBrowserIsolation(RemoteIsolationCapabilities.LoopbackPortOnly));
        AssertPortOnlyInsufficient(RemoteTargetIsolationPolicy.EvaluateBrowserIsolation(RemoteIsolationCapabilities.DefaultUnverified));

        // 缺少部分隔离维度时，判定为证明不完整。
        var partial = new RemoteIsolationCapabilities(
            DifferentLoopbackPortOnly: false,
            CookieIsolated: false,
            DomStorageIsolated: true,
            CacheIsolated: true,
            ServiceWorkerIsolated: true,
            WebSocketIsolated: true,
            DownloadCallbackIsolated: true,
            HasSharedPersistenceDomain: false,
            MutuallyExclusiveCleared: false);
        var partialAssessment = RemoteTargetIsolationPolicy.EvaluateBrowserIsolation(partial);
        Assert.False(partialAssessment.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.ProofIncomplete, partialAssessment.ReasonCode);

        // 共享持久化存储域时，即使六项全部隔离也禁止放行。
        var sharedDomain = AllIsolated() with { HasSharedPersistenceDomain = true };
        var sharedAssessment = RemoteTargetIsolationPolicy.EvaluateBrowserIsolation(sharedDomain);
        Assert.False(sharedAssessment.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.SharedPersistenceDomain, sharedAssessment.ReasonCode);

        // 内嵌场景默认关闭，缺少真机证据时必须保持关闭。
        var allSix = AllIsolated();
        var embeddedNoEvidence = RemoteTargetIsolationPolicy.EvaluateEmbeddedIsolation(allSix, hasPhysicalDeviceEvidence: false);
        Assert.False(embeddedNoEvidence.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.EmbeddedDisabled, embeddedNoEvidence.ReasonCode);

        // 仅清空互斥开关但缺少其余隔离维度时，内嵌场景仍为证明不完整。
        var partialExclusive = new RemoteIsolationCapabilities(
            DifferentLoopbackPortOnly: false,
            CookieIsolated: false,
            DomStorageIsolated: false,
            CacheIsolated: false,
            ServiceWorkerIsolated: false,
            WebSocketIsolated: true,
            DownloadCallbackIsolated: true,
            HasSharedPersistenceDomain: false,
            MutuallyExclusiveCleared: true);
        var embeddedIncomplete = RemoteTargetIsolationPolicy.EvaluateEmbeddedIsolation(partialExclusive, hasPhysicalDeviceEvidence: true);
        Assert.False(embeddedIncomplete.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.ProofIncomplete, embeddedIncomplete.ReasonCode);

        // 六项隔离全部证明且具备真机证据时才允许放行内嵌场景。
        var embeddedVerified = RemoteTargetIsolationPolicy.EvaluateEmbeddedIsolation(allSix, hasPhysicalDeviceEvidence: true);
        Assert.True(embeddedVerified.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.Verified, embeddedVerified.ReasonCode);

        // 远程目标禁止使用本机中继。
        var forbiddenRelay = RemoteTargetIsolationPolicy.AuthorizeLocalRelay(isRemoteTarget: true);
        Assert.False(forbiddenRelay.Allowed);
        Assert.Equal(RemoteIsolationCodes.RelayForbidden, forbiddenRelay.ReasonCode);

        var allowedRelay = RemoteTargetIsolationPolicy.AuthorizeLocalRelay(isRemoteTarget: false);
        Assert.True(allowedRelay.Allowed);
        Assert.Equal(RemoteIsolationCodes.Ok, allowedRelay.ReasonCode);

        Assert.False(RemoteTargetIsolationPolicy.CanGrantLocalRelay(isRemoteTarget: true));
    }

    [Fact]
    public void RelayPermission_IsStrictlyDeniedForRemoteTargetInCoordinatorAndPolicy()
    {
        var coordinator = new RemoteTargetIsolationCoordinator();

        var firstLease = coordinator.SwitchRemoteTarget("remote-a");
        Assert.False(coordinator.LocalTaskStoppedByRemoteSwitch);
        Assert.False(firstLease.RelayAllowed);
        Assert.False(firstLease.StopsLocalTasks);
        Assert.Equal("remote-a", firstLease.TargetId);

        var secondLease = coordinator.SwitchRemoteTarget("remote-b");
        Assert.False(coordinator.LocalTaskStoppedByRemoteSwitch);
        Assert.False(secondLease.RelayAllowed);
        Assert.False(secondLease.StopsLocalTasks);
        Assert.Equal("remote-b", secondLease.TargetId);

        coordinator.InterruptOrDisconnectRemote("remote-b");
        Assert.False(coordinator.LocalTaskStoppedByRemoteSwitch);
        Assert.Equal(RemoteTargetIsolationCoordinator.LocalTargetId, coordinator.ActiveTargetId);
        Assert.Null(coordinator.ActiveRemoteTargetId);
    }

    [Fact]
    public void HostKeyPinAndRemoteRules_EnforceFirstUseCheckChangedRefusalAndAuthRejection()
    {
        using var firstKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var secondKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var firstBlob = EcdsaPublicBlobOf(firstKey);
        var secondBlob = EcdsaPublicBlobOf(secondKey);

        var firstFingerprint = SshWire.Fingerprint(firstBlob);
        var secondFingerprint = SshWire.Fingerprint(secondBlob);
        Assert.NotEqual(firstFingerprint, secondFingerprint);

        // 未知主机：未固定时报告未知并拒绝。
        var unknownCheck = HostKeyPin.Check(pinned: null, firstBlob);
        Assert.Equal(HostKeyDecision.NotIncluded, unknownCheck.Decision);
        Assert.Equal(firstFingerprint, unknownCheck.SeenFingerprint);
        var unknownOutcome = RemoteConnectRules.Classify(null, firstFingerprint, SshFailureKind.Other, null);
        Assert.Equal(RemoteCodes.HostKeyUnknown, unknownOutcome.Code);

        // 仅允许信任最后展示的同一主机与同一指纹。
        (string HostId, string Fingerprint)? lastUnknown = ("host-1", firstFingerprint);
        Assert.True(HostKeyPin.TrustAllowed("host-1", firstFingerprint, lastUnknown));
        Assert.False(HostKeyPin.TrustAllowed("host-2", firstFingerprint, lastUnknown));
        Assert.False(HostKeyPin.TrustAllowed("host-1", secondFingerprint, lastUnknown));
        Assert.False(HostKeyPin.TrustAllowed("host-1", firstFingerprint, lastUnknown: null));

        // 已固定且指纹一致时通过。
        var pinnedCheck = HostKeyPin.Check(firstFingerprint, firstBlob);
        Assert.Equal(HostKeyDecision.Ok, pinnedCheck.Decision);
        Assert.Equal(firstFingerprint, pinnedCheck.SeenFingerprint);

        // 指纹变更时拒绝。
        var changedCheck = HostKeyPin.Check(firstFingerprint, secondBlob);
        Assert.Equal(HostKeyDecision.Changed, changedCheck.Decision);
        Assert.Equal(secondFingerprint, changedCheck.SeenFingerprint);
        var changedOutcome = RemoteConnectRules.Classify(firstFingerprint, secondFingerprint, SshFailureKind.Other, null);
        Assert.Equal(RemoteCodes.HostKeyChanged, changedOutcome.Code);

        // 认证拒绝与超时的稳定错误码。
        var authOutcome = RemoteConnectRules.Classify(firstFingerprint, firstFingerprint, SshFailureKind.AuthRejected, "Auth fail");
        Assert.Equal(RemoteCodes.AuthFailed, authOutcome.Code);
        var timeoutOutcome = RemoteConnectRules.Classify(firstFingerprint, firstFingerprint, SshFailureKind.Timeout, "connect timeout");
        Assert.Equal(RemoteCodes.Timeout, timeoutOutcome.Code);
    }

    [Fact]
    public void DiagnosticsAndLaunchMessages_NeverLeakLaunchTokenOrPrivateSecrets()
    {
        var reader = new LaunchOutputReader();
        reader.Feed(0, $"dsh web: http://127.0.0.1:3091/?token={LeakedToken}\n");
        Assert.Equal(LeakedToken, reader.Token);
        Assert.DoesNotContain(LeakedToken, reader.NoLaunchUrlMessage(), StringComparison.Ordinal);

        var redacted = RemoteLaunchToken.Redact($"err http://127.0.0.1:3091/?token={LeakedToken}");
        Assert.DoesNotContain(LeakedToken, redacted, StringComparison.Ordinal);
        Assert.Contains("token=***", redacted, StringComparison.Ordinal);

        var status = new RemoteDshStatus("READY", RemoteCodes.Ok, "ok", 41001, HasLaunchToken: true);
        Assert.DoesNotContain(LeakedToken, status.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThreeTargets_SwitchAndDisconnect_IsolatesSyntheticStateAndRevokesStaleTicketsWsCallbacksAndNotifications()
    {
        await using var localUpstream = new SyntheticTargetUpstream("target-marker:local", "tok-local", "cookie-local");
        await using var remoteAUpstream = new SyntheticTargetUpstream("target-marker:remote-a", "tok-a", "cookie-a");
        await using var remoteBUpstream = new SyntheticTargetUpstream("target-marker:remote-b", "tok-b", "cookie-b");

        var tokenLocal = new MemoryTokenSource("tok-local");
        var tokenA = new MemoryTokenSource("tok-a");
        var tokenB = new MemoryTokenSource("tok-b");

        var logs = new ConcurrentQueue<string>();
        void Log(string message) => logs.Enqueue(message);

        var localEligible = true;
        var remoteAEligible = true;
        var remoteBEligible = true;

        using var localProxy = new LoopbackPortalProxy(() => localUpstream.Port, tokenLocal, () => localEligible, log: Log);
        using var proxyA = new LoopbackPortalProxy(() => remoteAUpstream.Port, tokenA, () => remoteAEligible, log: Log);
        using var proxyB = new LoopbackPortalProxy(() => remoteBUpstream.Port, tokenB, () => remoteBEligible, log: Log);
        var coordinator = new RemoteTargetIsolationCoordinator();
        using var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(10),
        };

        // ① 本机目标签发并兑换票据，校验首跳重定向与门户会话密钥。
        var (launchLocal, secretLocal, localBody) = await RedeemAndGetAsync(client, localProxy);
        Assert.Equal("target-marker:local", localBody);
        Assert.DoesNotContain("remote-a", localBody, StringComparison.Ordinal);
        Assert.DoesNotContain("remote-b", localBody, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-local", localBody, StringComparison.Ordinal);
        var localRoot = FormattableString.Invariant($"http://127.0.0.1:{launchLocal.Port}/");

        // ② 切换到 RemoteA：远程切换不停止本机任务，RemoteA 的 HTTP 与 WebSocket 均正常。
        var leaseA = coordinator.SwitchRemoteTarget("remote-a");
        Assert.False(leaseA.RelayAllowed);
        Assert.False(leaseA.StopsLocalTasks);

        var (launchA, secretA, remoteABody) = await RedeemAndGetAsync(client, proxyA);
        Assert.Equal("target-marker:remote-a", remoteABody);

        var (tcpA, wsA) = await OpenWebSocketAsync(launchA.Port, secretA);
        using var tcpADisposable = tcpA;
        using var wsADisposable = wsA;
        await wsA.SendAsync(Encoding.UTF8.GetBytes("ping"), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        var wsBuffer = new byte[8192];
        var wsResult = await wsA.ReceiveAsync(new ArraySegment<byte>(wsBuffer), CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Text, wsResult.MessageType);
        Assert.Equal("target-marker:remote-a:ping", Encoding.UTF8.GetString(wsBuffer, 0, wsResult.Count));

        using (var localStillServed = await SendPortalGetAsync(client, localRoot, secretLocal))
        {
            Assert.Equal(HttpStatusCode.OK, localStillServed.StatusCode);
            Assert.Equal("target-marker:local", await localStillServed.Content.ReadAsStringAsync());
        }

        // ③ 留一张 RemoteA 未消费票据后切换到 RemoteB：旧票据、旧会话、旧 WebSocket 与旧回调均失效。
        var staleTicketA = proxyA.TryIssueLaunchUri()!;
        var leaseB = coordinator.SwitchRemoteTarget("remote-b", () =>
        {
            tokenA.Revoke();
            proxyA.RevokeAll();
        });

        using (var staleResponseA = await client.GetAsync(staleTicketA))
        {
            Assert.Equal(HttpStatusCode.Forbidden, staleResponseA.StatusCode);
        }
        var remoteARoot = FormattableString.Invariant($"http://127.0.0.1:{launchA.Port}/");
        using (var deniedSessionA = await SendPortalGetAsync(client, remoteARoot, secretA))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, deniedSessionA.StatusCode);
        }
        Assert.True(await WaitForCloseAsync(wsA, TimeSpan.FromSeconds(5)));
        Assert.Equal((false, RemoteIsolationCodes.CallbackStaleTarget), coordinator.ValidateDelayedFileCallback("remote-a", leaseA.Generation));
        Assert.Equal((false, RemoteIsolationCodes.NotificationStaleTarget, (string?)null), coordinator.ResolveNotificationEntry("remote-a", leaseA.Generation));

        var (launchB, secretB, remoteBBody) = await RedeemAndGetAsync(client, proxyB);
        Assert.Equal("target-marker:remote-b", remoteBBody);
        var allowedCallbackB = coordinator.ValidateDelayedFileCallback("remote-b", leaseB.Generation);
        Assert.True(allowedCallbackB.Allowed);
        Assert.Equal(RemoteIsolationCodes.Ok, allowedCallbackB.ReasonCode);
        var allowedNotificationB = coordinator.ResolveNotificationEntry("remote-b", leaseB.Generation);
        Assert.True(allowedNotificationB.Allowed);
        Assert.Equal(RemoteIsolationCodes.Ok, allowedNotificationB.ReasonCode);

        // ④ 模拟 RemoteB 隧道失联：未消费票据、旧会话与旧回调全部吊销，活跃目标回落到本机。
        var staleTicketB = proxyB.TryIssueLaunchUri()!;
        coordinator.InterruptOrDisconnectRemote("remote-b", () =>
        {
            remoteBEligible = false;
            proxyB.RevokeAll();
        });

        using (var staleResponseB = await client.GetAsync(staleTicketB))
        {
            Assert.Equal(HttpStatusCode.Forbidden, staleResponseB.StatusCode);
        }
        var remoteBRoot = FormattableString.Invariant($"http://127.0.0.1:{launchB.Port}/");
        using (var deniedSessionB = await SendPortalGetAsync(client, remoteBRoot, secretB))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, deniedSessionB.StatusCode);
        }
        Assert.Equal((false, RemoteIsolationCodes.CallbackStaleTarget), coordinator.ValidateDelayedFileCallback("remote-b", leaseB.Generation));
        Assert.Equal((false, RemoteIsolationCodes.NotificationStaleTarget, (string?)null), coordinator.ResolveNotificationEntry("remote-b", leaseB.Generation));
        Assert.Equal(RemoteTargetIsolationCoordinator.LocalTargetId, coordinator.ActiveTargetId);

        using (var localAfterDisconnect = await SendPortalGetAsync(client, localRoot, secretLocal))
        {
            Assert.Equal(HttpStatusCode.OK, localAfterDisconnect.StatusCode);
            Assert.Equal("target-marker:local", await localAfterDisconnect.Content.ReadAsStringAsync());
        }

        // ⑤ 全部代理日志不得出现令牌、Cookie 或票据 nonce。
        var allLogs = string.Join("\n", logs);
        Assert.DoesNotContain("tok-local", allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-a", allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-b", allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("cookie-", allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("nonce=", allLogs, StringComparison.Ordinal);
    }

    /// <summary>签发并兑换一次性票据，校验 303 重定向与门户 Cookie，再用会话密钥请求根路径并返回响应正文。</summary>
    private static async Task<(Uri Launch, string Secret, string Body)> RedeemAndGetAsync(HttpClient client, LoopbackPortalProxy proxy)
    {
        var launch = proxy.TryIssueLaunchUri();
        Assert.NotNull(launch);
        using var redeemed = await client.GetAsync(launch);
        Assert.Equal(HttpStatusCode.SeeOther, redeemed.StatusCode);
        Assert.Equal("/", redeemed.Headers.Location?.OriginalString);
        var setCookies = redeemed.Headers.GetValues("Set-Cookie").ToArray();
        foreach (var value in setCookies)
        {
            Assert.DoesNotContain("dsh-auth-", value, StringComparison.Ordinal);
        }
        var portalCookie = Assert.Single(setCookies, value => value.StartsWith("__dshmobile_portal=", StringComparison.Ordinal));
        var pair = portalCookie.Split(';', 2)[0];
        var secret = pair["__dshmobile_portal=".Length..];

        var root = FormattableString.Invariant($"http://127.0.0.1:{launch.Port}/");
        using var page = await SendPortalGetAsync(client, root, secret);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var body = await page.Content.ReadAsStringAsync();
        return (launch, secret, body);
    }

    /// <summary>携带门户会话 Cookie 向回环代理发送 GET 请求。</summary>
    private static async Task<HttpResponseMessage> SendPortalGetAsync(HttpClient client, string url, string secret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Cookie", $"__dshmobile_portal={secret}");
        return await client.SendAsync(request);
    }

    /// <summary>通过回环代理建立 WebSocket 连接，校验 101 握手响应并返回客户端套接字。</summary>
    private static async Task<(TcpClient Tcp, WebSocket Socket)> OpenWebSocketAsync(int proxyPort, string secret)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, proxyPort);
            var stream = tcp.GetStream();
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var handshake = FormattableString.Invariant
            (
                $"GET /api/remote.mux HTTP/1.1\r\nHost: 127.0.0.1:{proxyPort}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\nOrigin: http://127.0.0.1:{proxyPort}\r\nCookie: __dshmobile_portal={secret}\r\n\r\n"
            );
            await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake));
            await stream.FlushAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var buffer = new byte[4096];
            var builder = new StringBuilder();
            while (!builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, timeout.Token);
                if (read <= 0) break;
                builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            Assert.StartsWith("HTTP/1.1 101", builder.ToString(), StringComparison.Ordinal);

            var socket = WebSocket.CreateFromStream
            (
                stream, new WebSocketCreationOptions
                {
                    IsServer = false,
                    KeepAliveInterval = Timeout.InfiniteTimeSpan,
                }
            );
            return (tcp, socket);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>等待 WebSocket 收到关闭帧或底层连接断开，超时返回 false。</summary>
    private static async Task<bool> WaitForCloseAsync(WebSocket socket, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) return true;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (WebSocketException)
        {
            return true;
        }
        catch (IOException)
        {
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>构造六项隔离全部证明的能力声明。</summary>
    private static RemoteIsolationCapabilities AllIsolated() => new(
        DifferentLoopbackPortOnly: false,
        CookieIsolated: true,
        DomStorageIsolated: true,
        CacheIsolated: true,
        ServiceWorkerIsolated: true,
        WebSocketIsolated: true,
        DownloadCallbackIsolated: true,
        HasSharedPersistenceDomain: false,
        MutuallyExclusiveCleared: false);

    /// <summary>断言仅回环端口的判定被拒绝，且缺失全部六个隔离维度。</summary>
    private static void AssertPortOnlyInsufficient(RemoteIsolationAssessment assessment)
    {
        Assert.False(assessment.IsAllowed);
        Assert.Equal(RemoteIsolationCodes.PortOnlyInsufficient, assessment.ReasonCode);
        foreach (var dimension in AllDimensions)
        {
            Assert.Contains(dimension, assessment.MissingDimensions);
        }
    }

    /// <summary>导出 ECDSA 公钥坐标并转为 SSH 公钥 blob，坐标最高位为 1 时前置 0x00 符号字节。</summary>
    private static byte[] EcdsaPublicBlobOf(ECDsa key)
    {
        var parameters = key.ExportParameters(includePrivateParameters: false);
        return SshWire.EcdsaPublicBlob(SignedCoordinate(parameters.Q.X!), SignedCoordinate(parameters.Q.Y!));
    }

    /// <summary>模拟 Java BigInteger 有符号字节：坐标最高位为 1 时前置一个 0x00 符号字节。</summary>
    private static byte[] SignedCoordinate(byte[] coordinate)
    {
        if (coordinate.Length == 0 || (coordinate[0] & 0x80) == 0)
        {
            return coordinate;
        }

        var signed = new byte[coordinate.Length + 1];
        coordinate.CopyTo(signed, 1);
        return signed;
    }

    /// <summary>测试用内存令牌源：持锁维护令牌与版本，吊销后锁外通知变更。</summary>
    private sealed class MemoryTokenSource : IDshTokenSource
    {
        private readonly Lock _gate = new();
        private string? _token;
        private long _revision;

        public MemoryTokenSource(string? token) { _token = token; _revision = token is null ? 0 : 1; }

        public string? Token { get { lock (_gate) return _token; } }

        public long? TokenRevision { get { lock (_gate) return _token is null ? null : _revision; } }

        public event EventHandler? TokenChanged;

        /// <summary>清空令牌并递增版本，事件在锁外触发。</summary>
        public void Revoke()
        {
            lock (_gate) { _token = null; _revision++; }
            TokenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>测试用合成上游：在回环随机端口上模拟登录重定向、鉴权 Cookie 与 WebSocket 回显。</summary>
    private sealed class SyntheticTargetUpstream : IAsyncDisposable
    {
        private readonly string _marker, _token, _cookieSecret;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentBag<WebSocket> _sockets = [];
        private readonly ConcurrentBag<Task> _clients = [];
        private readonly Task _acceptLoop;

        public int Port { get; }

        public SyntheticTargetUpstream(string marker, string token, string cookieSecret)
        {
            _marker = marker; _token = token; _cookieSecret = cookieSecret;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _clients.Add(HandleClientAsync(client));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // 监听器停止或取消时结束接收循环。
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                var ct = _cts.Token;
                try
                {
                    var stream = client.GetStream();
                    var text = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
                    if (text is null) return;
                    var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    var requestLine = lines[0];
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in lines.Skip(1))
                    {
                        var colon = line.IndexOf(':');
                        if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                    }
                    headers.TryGetValue("Cookie", out var cookie);
                    var authed = cookie?.Contains($"dsh-auth-test={_cookieSecret}", StringComparison.Ordinal) == true;

                    if (requestLine.StartsWith($"GET /?token={_token} ", StringComparison.Ordinal))
                    {
                        await RespondAsync(stream, "HTTP/1.1 303 See Other\r\nLocation: /\r\n" +
                            $"Set-Cookie: dsh-auth-test={_cookieSecret}; Path=/; HttpOnly\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
                        return;
                    }
                    if (authed && requestLine.StartsWith("GET /api/remote.mux ", StringComparison.Ordinal)
                        && headers.TryGetValue("Upgrade", out var upgrade) && upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
                        && headers.TryGetValue("Sec-WebSocket-Key", out var key))
                    {
                        #pragma warning disable CA5350 // RFC 6455 握手规定使用 SHA-1 计算 Sec-WebSocket-Accept，测试伪上游必须遵循该握手约定。
                        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                        #pragma warning restore CA5350
                        await RespondAsync(stream, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                            $"Sec-WebSocket-Accept: {accept}\r\n\r\n", ct).ConfigureAwait(false);
                        var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = Timeout.InfiniteTimeSpan });
                        _sockets.Add(ws);
                        await EchoAsync(ws, ct).ConfigureAwait(false);
                        return;
                    }
                    if (authed && requestLine.StartsWith("GET / ", StringComparison.Ordinal))
                    {
                        var body = Encoding.UTF8.GetBytes(_marker);
                        await RespondAsync(stream, $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
                        await stream.WriteAsync(body, ct).ConfigureAwait(false);
                        return;
                    }
                    await RespondAsync(stream, "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or WebSocketException or ObjectDisposedException)
                {
                    // 连接被取消或对端关闭时静默结束当前连接处理。
                }
            }
        }

        private static Task RespondAsync(Stream stream, string text, CancellationToken ct) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct).AsTask();

        private static async Task<string?> ReadHeadersAsync(Stream stream, CancellationToken ct)
        {
            var buffer = new byte[4096];
            var builder = new StringBuilder();
            while (builder.Length < 64 * 1024)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) return null;
                builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
                var text = builder.ToString();
                var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end >= 0) return text[..end];
            }
            return null;
        }

        private async Task EchoAsync(WebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            var message = new List<byte>();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                message.Clear();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "close", ct).ConfigureAwait(false);
                        return;
                    }
                    message.AddRange(buffer.AsSpan(0, result.Count).ToArray());
                }
                while (!result.EndOfMessage);
                if (result.MessageType != WebSocketMessageType.Text) continue;
                var payload = Encoding.UTF8.GetBytes($"{_marker}:{Encoding.UTF8.GetString(message.ToArray())}");
                await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
            }
        }

        /// <summary>取消令牌、停止监听并安全释放已记录的 WebSocket。</summary>
        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            foreach (var ws in _sockets)
            {
                try { ws.Abort(); ws.Dispose(); }
                catch (Exception ex) when (ex is ObjectDisposedException or WebSocketException) { /* 已释放的连接忽略 */ }
            }
            try { await _acceptLoop.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { /* 停止监听引发的异常忽略 */ }
            await Task.WhenAll(_clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
        }
    }
}
