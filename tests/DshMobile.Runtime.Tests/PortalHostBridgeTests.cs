// PortalHostBridgeTests：验证宿主桥接路由 /__dshmobile/host/* 的契约与代理鉴权边界。
// 本文件包含测试类框架、4 个内部测试桩与 A 组路由单元测试；B 组端到端集成测试留待下一轮追加。

using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DshMobile.Runtime.Hosting;
using Xunit;

namespace DshMobile.Runtime.Tests;

public sealed class PortalHostBridgeTests
{
    private static readonly string[] ExpectedNativeTargets =
    [
        "runtime",
        "automation",
        "remote",
        "network",
        "terminal",
        "credentials",
        "updates",
        "reload_chat",
        "workspace_files",
    ];

    // ------------------------------------------------------------------------------------------------
    // 内部测试桩
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// 内存令牌来源测试桩：仅当令牌值真正变化时递增代次并通知订阅者。
    /// </summary>
    internal sealed class TestTokenSource : IDshTokenSource
    {
        private readonly object _gate = new();
        private string? _token;
        private long _revision;

        public TestTokenSource(string? token)
        {
            _token = token;
            _revision = token is null ? 0 : 1;
        }

        public string? Token
        {
            get
            {
                lock (_gate)
                {
                    return _token;
                }
            }
        }

        public long? TokenRevision
        {
            get
            {
                lock (_gate)
                {
                    return _token is null ? null : _revision;
                }
            }
        }

        public event EventHandler? TokenChanged;

        /// <summary>
        /// 更新内存令牌；值相等时不触发通知，值变化时递增代次并触发 TokenChanged。
        /// </summary>
        public void SetToken(string? token)
        {
            lock (_gate)
            {
                if (string.Equals(_token, token, StringComparison.Ordinal)) return;
                _token = token;
                _revision++;
            }

            TokenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 本地随机端口上游桩：记录到达的 Method + Path，模拟 DSH 启动令牌兑换与普通请求。
    /// </summary>
    internal sealed class CountingStubUpstream : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _acceptLoop;
        private readonly string _expectedToken;

        public CountingStubUpstream(string expectedToken)
        {
            _expectedToken = expectedToken;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public ConcurrentQueue<string> Requests { get; } = new();

        private async Task AcceptLoopAsync()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using NetworkStream stream = client.GetStream();
                    string? headerText = await ReadHeaderTextAsync(stream, _cancellation.Token);
                    if (headerText is null)
                    {
                        return;
                    }

                    string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0)
                    {
                        return;
                    }

                    string[] requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (requestParts.Length < 2)
                    {
                        return;
                    }

                    string method = requestParts[0];
                    string target = requestParts[1];

                    int contentLength = 0;
                    for (int index = 1; index < lines.Length; index++)
                    {
                        int separator = lines[index].IndexOf(':');
                        if (separator <= 0)
                        {
                            continue;
                        }

                        string headerName = lines[index][..separator].Trim();
                        string headerValue = lines[index][(separator + 1)..].Trim();
                        if (string.Equals(headerName, "Content-Length", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(headerValue, out int parsedLength)
                            && parsedLength > 0)
                        {
                            contentLength = parsedLength;
                        }
                    }

                    // 先完整读取 Content-Length 指定的请求体，再返回响应，避免连接被提前重置。
                    if (contentLength > 0)
                    {
                        byte[] requestBody = new byte[contentLength];
                        int received = 0;
                        while (received < requestBody.Length)
                        {
                            int read = await stream.ReadAsync(
                                requestBody.AsMemory(received),
                                _cancellation.Token);
                            if (read == 0)
                            {
                                break;
                            }

                            received += read;
                        }
                    }

                    Requests.Enqueue($"{method} {target}");

                    if (IsTokenExchangeRequest(method, target, out string? token))
                    {
                        if (string.Equals(token, _expectedToken, StringComparison.Ordinal))
                        {
                            await WriteResponseAsync(
                                stream,
                                "HTTP/1.1 303 See Other\r\n"
                                + "Set-Cookie: dsh-auth-upstream=upstream-secret-cookie; HttpOnly; Path=/\r\n"
                                + "Location: /\r\n"
                                + "Content-Length: 0\r\n"
                                + "Connection: close\r\n"
                                + "\r\n",
                                ReadOnlyMemory<byte>.Empty,
                                _cancellation.Token);
                        }
                        else
                        {
                            await WriteResponseAsync(
                                stream,
                                "HTTP/1.1 401 Unauthorized\r\n"
                                + "Content-Length: 0\r\n"
                                + "Connection: close\r\n"
                                + "\r\n",
                                ReadOnlyMemory<byte>.Empty,
                                _cancellation.Token);
                        }

                        return;
                    }

                    byte[] jsonBody = Encoding.UTF8.GetBytes("{\"upstream\":true}");
                    string responseHeader =
                        "HTTP/1.1 200 OK\r\n"
                        + "Content-Type: application/json; charset=utf-8\r\n"
                        + $"Content-Length: {jsonBody.Length}\r\n"
                        + "Connection: close\r\n"
                        + "\r\n";
                    await WriteResponseAsync(stream, responseHeader, jsonBody, _cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    // 释放阶段主动取消，无需处理。
                }
                catch (IOException)
                {
                    // 客户端提前断开连接，忽略即可。
                }
                catch (SocketException)
                {
                    // 客户端提前断开连接，忽略即可。
                }
                catch (ObjectDisposedException)
                {
                    // 监听器已释放，忽略即可。
                }
            }
        }

        private bool IsTokenExchangeRequest(string method, string target, out string? token)
        {
            token = null;
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
            {
                return false;
            }

            const string prefix = "/?token=";
            if (!target.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            token = Uri.UnescapeDataString(target[prefix.Length..]);
            return true;
        }

        private static async Task<string?> ReadHeaderTextAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            List<byte> buffer = [];
            byte[] singleByte = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(singleByte.AsMemory(0, 1), cancellationToken);
                if (read == 0)
                {
                    return buffer.Count == 0 ? null : Encoding.ASCII.GetString(buffer.ToArray());
                }

                buffer.Add(singleByte[0]);
                int count = buffer.Count;
                if (count >= 4
                    && buffer[count - 4] == (byte)'\r'
                    && buffer[count - 3] == (byte)'\n'
                    && buffer[count - 2] == (byte)'\r'
                    && buffer[count - 1] == (byte)'\n')
                {
                    return Encoding.ASCII.GetString(buffer.ToArray());
                }
            }
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream,
            string header,
            ReadOnlyMemory<byte> body,
            CancellationToken cancellationToken)
        {
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, cancellationToken);
            if (!body.IsEmpty)
            {
                await stream.WriteAsync(body, cancellationToken);
            }

            await stream.FlushAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            _listener.Stop();

            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _cancellation.Dispose();
            }
        }
    }

    /// <summary>
    /// 宿主桥接处理器假实现：记录调用名称与参数，支持按需注入异常并返回标准结果信封。
    /// </summary>
    internal sealed class FakeHostBridgeHandler : IPortalHostBridgeHandler
    {
        public Exception? ThrowOnCall { get; set; }

        public ConcurrentQueue<CallRecord> Calls { get; } = new();

        public Task<PortalHostBridgeResult> GetStateAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetStateAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    new PortalHostBridgeSnapshot(
                        "0.1.0",
                        "ready",
                        "0.3.0-rc.3",
                        "system",
                        false,
                        true,
                        true,
                        "ok",
                        "ok",
                        "ok",
                        CreateWorkspaceSummary())));
        }

        public Task<PortalHostBridgeResult> UpdatePrefsAsync(
            PortalHostBridgePrefsPatch patch,
            CancellationToken cancellationToken)
        {
            string detail =
                $"themeMode={patch.ThemeMode ?? "<null>"};"
                + $"eagerWarmup={patch.EagerWarmup?.ToString() ?? "<null>"};"
                + $"webTouch={patch.WebTouch?.ToString() ?? "<null>"};"
                + $"terminalHighlight={patch.TerminalHighlight?.ToString() ?? "<null>"}";
            Record(nameof(UpdatePrefsAsync), detail);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(patch));
        }

        public Task<PortalHostBridgeResult> ProbeSandboxAsync(CancellationToken cancellationToken)
        {
            Record(nameof(ProbeSandboxAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(new PortalSandboxProbeResult("ok", "ok", "ok")));
        }

        public Task<PortalHostBridgeResult> OpenNativeAsync(string target, CancellationToken cancellationToken)
        {
            Record(nameof(OpenNativeAsync), target);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(new { target }));
        }

        public Task<PortalHostBridgeResult> GetWorkspaceSummaryAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetWorkspaceSummaryAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(CreateWorkspaceSummary()));
        }

        public Task<PortalHostBridgeResult> ImportWorkspaceFileAsync(CancellationToken cancellationToken)
        {
            Record(nameof(ImportWorkspaceFileAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(new { imported = true }));
        }

        public Task<PortalHostBridgeResult> RunWorkspaceActionAsync(
            string action,
            string? relativePath,
            CancellationToken cancellationToken)
        {
            Record(nameof(RunWorkspaceActionAsync), $"{action}:{relativePath ?? string.Empty}");
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(new { action, relativePath }));
        }

        private static PortalWorkspaceSummary CreateWorkspaceSummary()
        {
            return new PortalWorkspaceSummary("dsh_mobile", 4, 2, true);
        }

        private void Record(string name, string? argument)
        {
            Calls.Enqueue(new CallRecord(name, argument));
        }

        private void ThrowIfConfigured()
        {
            if (ThrowOnCall is { } exception)
            {
                throw exception;
            }
        }

        public sealed record CallRecord(string Name, string? Argument);
    }

    /// <summary>
    /// 代理测试夹具：组合本地上游、令牌来源、LoopbackPortalProxy 与测试用 HttpClient。
    /// </summary>
    internal sealed class ProxyHarness : IAsyncDisposable
    {
        private string? _portalCookie;

        public ProxyHarness(
            string token = "portal-test-token",
            bool restricted = true,
            IPortalHostBridgeHandler? hostBridge = null)
        {
            Upstream = new CountingStubUpstream(token);
            TokenSource = new TestTokenSource(token);

            Proxy = new LoopbackPortalProxy(
                () => Upstream.Port,
                TokenSource,
                () => true,
                generation: () => new WebGeneration(1, 1))
            {
                Restricted = restricted,
                HostBridge = hostBridge,
            };

            // 代理没有 Port 属性，通过首次签发启动 URI 取得实际绑定端口，并保留该票据供 AuthenticateAsync 使用。
            _pendingLaunchUri = Proxy.TryIssueLaunchUri()
                ?? throw new InvalidOperationException("代理未签发一次性启动 URI。");
            Port = _pendingLaunchUri.Port;

            BaseUri = new Uri($"http://127.0.0.1:{Port}/");
            Origin = $"http://127.0.0.1:{Port}";

            SocketsHttpHandler handler = new()
            {
                AllowAutoRedirect = false,
                UseCookies = false,
            };
            Client = new HttpClient(handler, disposeHandler: true)
            {
                BaseAddress = BaseUri,
            };
        }

        private Uri? _pendingLaunchUri;

        public CountingStubUpstream Upstream { get; }

        public TestTokenSource TokenSource { get; }

        public LoopbackPortalProxy Proxy { get; }

        public int Port { get; }

        public Uri BaseUri { get; }

        public string Origin { get; }

        public string? PortalCookie => _portalCookie;

        public HttpClient Client { get; }

        /// <summary>
        /// 通过一次性票据完成门户认证，并从 303 响应的 Set-Cookie 中提取 __dshmobile_portal 值。
        /// </summary>
        public async Task<string> AuthenticateAsync()
        {
            Uri launchUri = _pendingLaunchUri ?? Proxy.TryIssueLaunchUri()
                ?? throw new InvalidOperationException("代理未签发一次性启动 URI。");
            _pendingLaunchUri = null;

            using HttpResponseMessage response = await Client.GetAsync(launchUri);
            if (response.StatusCode != HttpStatusCode.SeeOther)
            {
                throw new InvalidOperationException(
                    $"启动票据兑换期望 303 See Other，实际为 {(int)response.StatusCode} {response.StatusCode}。");
            }

            string? cookiePair = response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? setCookieValues)
                ? setCookieValues
                    .SelectMany(value => value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .FirstOrDefault(part => part.StartsWith("__dshmobile_portal=", StringComparison.Ordinal))
                : null;

            if (cookiePair is null)
            {
                throw new InvalidOperationException("启动票据兑换响应缺少 __dshmobile_portal Cookie。");
            }

            _portalCookie = cookiePair["__dshmobile_portal=".Length..];
            return _portalCookie;
        }

        /// <summary>
        /// 构造带有门户 Cookie、可选 Origin 与 Sec-Fetch-Site 的授权请求。
        /// </summary>
        public HttpRequestMessage CreateAuthorizedRequest(
            HttpMethod method,
            string path,
            HttpContent? content = null,
            bool includeOrigin = true,
            string? overrideOrigin = null,
            string? secFetchSite = "same-origin")
        {
            Uri requestUri = Uri.TryCreate(path, UriKind.Absolute, out Uri? absoluteUri)
                ? absoluteUri
                : new Uri(BaseUri, path);

            HttpRequestMessage request = new(method, requestUri);
            if (_portalCookie is not null)
            {
                request.Headers.TryAddWithoutValidation("Cookie", $"__dshmobile_portal={_portalCookie}");
            }

            if (includeOrigin)
            {
                request.Headers.TryAddWithoutValidation("Origin", overrideOrigin ?? Origin);
            }

            if (secFetchSite is not null)
            {
                request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", secFetchSite);
            }

            if (content is not null)
            {
                request.Content = content;
            }

            return request;
        }

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Proxy.Dispose();
            return Upstream.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------------------------------------
    // A 组：PortalHostBridgeRouter 路由与契约单元测试
    // ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Router_AllowsAllSevenEndpoints_AndSerializesCamelCaseJson()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        // 1. GET /state
        PortalHostBridgeResult stateResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.StatePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, stateResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, stateResult.Code);
        using (JsonDocument stateDocument = ParseSerialized(stateResult))
        {
            JsonElement root = stateDocument.RootElement;
            Assert.Equal(200, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, root.GetProperty("code").GetString());
            JsonElement data = root.GetProperty("data");
            Assert.Equal("0.1.0", data.GetProperty("appVersion").GetString());
            Assert.Equal("ready", data.GetProperty("dshState").GetString());
            Assert.Equal("system", data.GetProperty("themeMode").GetString());
            Assert.False(data.GetProperty("eagerWarmup").GetBoolean());
            Assert.True(data.GetProperty("webTouch").GetBoolean());
            Assert.Equal("dsh_mobile", data.GetProperty("workspace").GetProperty("projectName").GetString());
        }

        Assert.Equal("GetStateAsync", handler.Calls.Last().Name);

        // 2. POST /prefs
        PortalHostBridgeResult prefsResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.PrefsPath,
            Utf8("{\"themeMode\":\"dark\",\"eagerWarmup\":true}"),
            handler,
            ct);
        Assert.Equal(200, prefsResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, prefsResult.Code);
        using (JsonDocument prefsDocument = ParseSerialized(prefsResult))
        {
            JsonElement data = prefsDocument.RootElement.GetProperty("data");
            Assert.Equal("dark", data.GetProperty("themeMode").GetString());
            Assert.True(data.GetProperty("eagerWarmup").GetBoolean());
        }

        Assert.Equal("UpdatePrefsAsync", handler.Calls.Last().Name);

        // 3. POST /sandbox-probe（空请求体）
        PortalHostBridgeResult probeResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.SandboxProbePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, probeResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, probeResult.Code);
        using (JsonDocument probeDocument = ParseSerialized(probeResult))
        {
            JsonElement data = probeDocument.RootElement.GetProperty("data");
            Assert.Equal("ok", data.GetProperty("code").GetString());
            Assert.Equal("ok", data.GetProperty("bubblewrap").GetString());
            Assert.Equal("ok", data.GetProperty("landlock").GetString());
        }

        Assert.Equal("ProbeSandboxAsync", handler.Calls.Last().Name);

        // 4. POST /open-native，遍历全部 9 个白名单目标
        foreach (string target in ExpectedNativeTargets)
        {
            PortalHostBridgeResult openResult = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.OpenNativePath,
                Utf8($"{{\"target\":\"{target}\"}}"),
                handler,
                ct);
            Assert.Equal(200, openResult.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, openResult.Code);
            using JsonDocument openDocument = ParseSerialized(openResult);
            Assert.Equal(
                target,
                openDocument.RootElement.GetProperty("data").GetProperty("target").GetString());
            Assert.Equal("OpenNativeAsync", handler.Calls.Last().Name);
            Assert.Equal(target, handler.Calls.Last().Argument);
        }

        // 5. GET /workspace/summary
        PortalHostBridgeResult summaryResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.WorkspaceSummaryPath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, summaryResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, summaryResult.Code);
        using (JsonDocument summaryDocument = ParseSerialized(summaryResult))
        {
            JsonElement data = summaryDocument.RootElement.GetProperty("data");
            Assert.Equal("dsh_mobile", data.GetProperty("projectName").GetString());
            Assert.Equal(4, data.GetProperty("fileCount").GetInt32());
            Assert.Equal(2, data.GetProperty("gitChangedCount").GetInt32());
            Assert.True(data.GetProperty("isGitRepo").GetBoolean());
        }

        Assert.Equal("GetWorkspaceSummaryAsync", handler.Calls.Last().Name);

        // 6. POST /workspace/import（空 JSON 对象）
        PortalHostBridgeResult importResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.WorkspaceImportPath,
            Utf8("{}"),
            handler,
            ct);
        Assert.Equal(200, importResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, importResult.Code);
        using (JsonDocument importDocument = ParseSerialized(importResult))
        {
            Assert.True(importDocument.RootElement.GetProperty("data").GetProperty("imported").GetBoolean());
        }

        Assert.Equal("ImportWorkspaceFileAsync", handler.Calls.Last().Name);

        // 7. POST /workspace/action，遍历 3 个白名单动作
        PortalHostBridgeResult diffResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.WorkspaceActionPath,
            Utf8("{\"action\":\"open_native_diff\",\"relativePath\":\"src/app.cs\"}"),
            handler,
            ct);
        Assert.Equal(200, diffResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, diffResult.Code);
        using (JsonDocument diffDocument = ParseSerialized(diffResult))
        {
            JsonElement data = diffDocument.RootElement.GetProperty("data");
            Assert.Equal("open_native_diff", data.GetProperty("action").GetString());
            Assert.Equal("src/app.cs", data.GetProperty("relativePath").GetString());
        }

        PortalHostBridgeResult filesResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.WorkspaceActionPath,
            Utf8("{\"action\":\"open_native_files\"}"),
            handler,
            ct);
        Assert.Equal(200, filesResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, filesResult.Code);

        PortalHostBridgeResult exportResult = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.WorkspaceActionPath,
            Utf8("{\"action\":\"export_saf\",\"path\":\"docs/report.md\"}"),
            handler,
            ct);
        Assert.Equal(200, exportResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, exportResult.Code);
        using (JsonDocument exportDocument = ParseSerialized(exportResult))
        {
            JsonElement data = exportDocument.RootElement.GetProperty("data");
            Assert.Equal("export_saf", data.GetProperty("action").GetString());
            Assert.Equal("docs/report.md", data.GetProperty("relativePath").GetString());
        }

        Assert.Equal("RunWorkspaceActionAsync", handler.Calls.Last().Name);
    }

    [Fact]
    public async Task Router_UnknownPath_AndMethodMismatch_ReturnExpectedErrors()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        PortalHostBridgeResult unknownPath = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            "/__dshmobile/host/unknown",
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(404, unknownPath.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, unknownPath.Code);

        PortalHostBridgeResult getOnPrefs = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.PrefsPath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(405, getOnPrefs.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED, getOnPrefs.Code);

        PortalHostBridgeResult postOnState = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.StatePath,
            Utf8("{}"),
            handler,
            ct);
        Assert.Equal(405, postOnState.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED, postOnState.Code);

        PortalHostBridgeResult nullHandler = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.StatePath,
            ReadOnlyMemory<byte>.Empty,
            null,
            ct);
        Assert.Equal(404, nullHandler.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, nullHandler.Code);

        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("{\"unknownKey\":true}", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD)]
    [InlineData("{\"themeMode\":\"midnight\"}", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD)]
    [InlineData("{\"eagerWarmup\":\"yes\"}", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD)]
    [InlineData("{\"webTouch\":1}", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD)]
    [InlineData("{}", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD)]
    [InlineData("{not-json", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON)]
    [InlineData("[]", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON)]
    [InlineData("null", PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON)]
    public async Task Router_PrefsValidation_RejectsUnknownKeysInvalidThemeTypeMismatchAndEmptyPatch(
        string rawBody,
        string expectedCode)
    {
        FakeHostBridgeHandler handler = new();

        PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.PrefsPath,
            Utf8(rawBody),
            handler,
            CancellationToken.None);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(expectedCode, result.Code);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("shell")]
    [InlineData("webview")]
    [InlineData("files")]
    [InlineData("plugins")]
    [InlineData("ssh-keys")]
    [InlineData("diagnostics")]
    [InlineData("")]
    [InlineData("internal")]
    public async Task Router_OpenNative_RejectsUnknownTarget(string target)
    {
        FakeHostBridgeHandler handler = new();

        PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.OpenNativePath,
            Utf8($"{{\"target\":\"{target}\"}}"),
            handler,
            CancellationToken.None);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_UNKNOWN_TARGET, result.Code);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("a/../b")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("\\\\server\\share")]
    [InlineData("%2e%2e/secret")]
    [InlineData("sub\\file")]
    public async Task Router_WorkspaceAction_RejectsPathTraversalAndAbsolutePaths(string badPath)
    {
        FakeHostBridgeHandler handler = new();
        string body = JsonSerializer.Serialize(new { action = "open_native_diff", relativePath = badPath });

        PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.WorkspaceActionPath,
            Utf8(body),
            handler,
            CancellationToken.None);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, result.Code);
        Assert.Empty(handler.Calls);

        Assert.False(
            PortalHostBridgeRouter.TryNormalizeWorkspaceRelativePath(badPath, out _),
            $"路径应被拒绝：{badPath}");
    }

    [Fact]
    public void Router_TryNormalizeWorkspaceRelativePath_AcceptsSafeRelativePaths()
    {
        string[] validPaths = ["README.md", "src/Program.cs", "docs/a/b/c.md", ".github/workflows/ci.yml"];
        foreach (string validPath in validPaths)
        {
            Assert.True(
                PortalHostBridgeRouter.TryNormalizeWorkspaceRelativePath(validPath, out string? normalized),
                $"路径应被接受：{validPath}");
            Assert.Equal(validPath, normalized);
        }

        string[] invalidPaths =
        [
            null,
            "",
            "   ",
            ".",
            "..",
            "./a",
            "a/./b",
            "a//b",
            "a/",
            new string('a', PortalHostBridgeRouter.MaxWorkspacePathLength + 1),
        ];
        foreach (string? invalidPath in invalidPaths)
        {
            Assert.False(
                PortalHostBridgeRouter.TryNormalizeWorkspaceRelativePath(invalidPath, out _),
                $"路径应被拒绝：{invalidPath ?? "<null>"}");
        }
    }

    [Fact]
    public async Task Router_HandlerException_RedactsMessageAndReturns500()
    {
        const string secret = "leak-secret-999";
        FakeHostBridgeHandler handler = new()
        {
            ThrowOnCall = new InvalidOperationException($"token={secret}"),
        };

        PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.StatePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            CancellationToken.None);

        Assert.Equal(500, result.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR, result.Code);

        string serialized = PortalHostBridgeResult.SerializeResponseText(result);
        Assert.DoesNotContain(secret, serialized, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------
    // B 组：真实 LoopbackPortalProxy 端到端集成测试
    // ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Proxy_HostBridge_UnauthenticatedGet_Returns401_AndNeverTouchesUpstream()
    {
        FakeHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(restricted: true, hostBridge: handler);

        // 尚未认证：请求不携带 __dshmobile_portal Cookie。
        using HttpRequestMessage request = harness.CreateAuthorizedRequest(
            HttpMethod.Get,
            PortalHostBridgeRouter.StatePath,
            includeOrigin: false);
        using HttpResponseMessage response = await harness.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(handler.Calls);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));
    }

    [Fact]
    public async Task Proxy_HostBridge_MissingOrForgedOriginOrCrossSitePost_Returns403()
    {
        FakeHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(restricted: true, hostBridge: handler);
        string portalCookie = await harness.AuthenticateAsync();
        Assert.NotEmpty(portalCookie);
        const string body = "{\"themeMode\":\"dark\"}";

        // 1. 缺少 Origin 的写请求。
        using (HttpRequestMessage missingOriginRequest = harness.CreateAuthorizedRequest(
                   HttpMethod.Post,
                   PortalHostBridgeRouter.PrefsPath,
                   new StringContent(body, Encoding.UTF8, "application/json"),
                   includeOrigin: false))
        using (HttpResponseMessage response = await harness.Client.SendAsync(missingOriginRequest))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // 2. 伪造外部 Origin 的写请求。
        using (HttpRequestMessage forgedOriginRequest = harness.CreateAuthorizedRequest(
                   HttpMethod.Post,
                   PortalHostBridgeRouter.PrefsPath,
                   new StringContent(body, Encoding.UTF8, "application/json"),
                   includeOrigin: true,
                   overrideOrigin: "https://evil.example"))
        using (HttpResponseMessage response = await harness.Client.SendAsync(forgedOriginRequest))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // 3. 同源 Origin 但声明跨站来源的写请求。
        using (HttpRequestMessage crossSiteRequest = harness.CreateAuthorizedRequest(
                   HttpMethod.Post,
                   PortalHostBridgeRouter.PrefsPath,
                   new StringContent(body, Encoding.UTF8, "application/json"),
                   includeOrigin: true,
                   secFetchSite: "cross-site"))
        using (HttpResponseMessage response = await harness.Client.SendAsync(crossSiteRequest))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Empty(handler.Calls);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));
    }

    [Fact]
    public async Task Proxy_HostBridge_RestrictedUnknownPathAndMethodMismatch_Return403_WithoutTouchingUpstream()
    {
        FakeHostBridgeHandler handler = new();

        await using (ProxyHarness restrictedHarness = new(restricted: true, hostBridge: handler))
        {
            await restrictedHarness.AuthenticateAsync();

            // 受限容器准入先于宿主桥路由：未知宿主桥路径与错误方法均被 403 拦截。
            using (HttpRequestMessage unknownRequest = restrictedHarness.CreateAuthorizedRequest(
                       HttpMethod.Get,
                       "/__dshmobile/host/unknown",
                       includeOrigin: false))
            using (HttpResponseMessage response = await restrictedHarness.Client.SendAsync(unknownRequest))
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            using (HttpRequestMessage wrongMethodRequest = restrictedHarness.CreateAuthorizedRequest(
                       HttpMethod.Get,
                       PortalHostBridgeRouter.PrefsPath,
                       includeOrigin: false))
            using (HttpResponseMessage response = await restrictedHarness.Client.SendAsync(wrongMethodRequest))
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            Assert.Equal(0, CountHostBridgeUpstreamRequests(restrictedHarness));
        }

        await using (ProxyHarness nonRestrictedHarness = new(restricted: false, hostBridge: handler))
        {
            await nonRestrictedHarness.AuthenticateAsync();

            using (HttpRequestMessage unknownRequest = nonRestrictedHarness.CreateAuthorizedRequest(
                       HttpMethod.Get,
                       "/__dshmobile/host/unknown",
                       includeOrigin: false))
            using (HttpResponseMessage response = await nonRestrictedHarness.Client.SendAsync(unknownRequest))
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                string responseText = await response.Content.ReadAsStringAsync();
                using JsonDocument document = JsonDocument.Parse(responseText);
                Assert.Equal(
                    PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND,
                    document.RootElement.GetProperty("code").GetString());
            }

            using (HttpRequestMessage wrongMethodRequest = nonRestrictedHarness.CreateAuthorizedRequest(
                       HttpMethod.Get,
                       PortalHostBridgeRouter.PrefsPath,
                       includeOrigin: false))
            using (HttpResponseMessage response = await nonRestrictedHarness.Client.SendAsync(wrongMethodRequest))
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
                string responseText = await response.Content.ReadAsStringAsync();
                using JsonDocument document = JsonDocument.Parse(responseText);
                Assert.Equal(
                    PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED,
                    document.RootElement.GetProperty("code").GetString());
            }

            Assert.Equal(0, CountHostBridgeUpstreamRequests(nonRestrictedHarness));
        }

        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Proxy_HostBridge_PayloadTooLarge_ContentLengthAndChunked_Return413()
    {
        FakeHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(restricted: true, hostBridge: handler);
        string portalCookie = await harness.AuthenticateAsync();
        Assert.NotEmpty(portalCookie);

        // 1. Content-Length 超过 16 KiB：附带 Expect: 100-continue，服务端在读取请求体前直接返回 413。
        string paddedJson = BuildPaddedPrefsJson(PortalHostBridgeRouter.MaxRequestBodyBytes + 1);
        Assert.Equal(
            PortalHostBridgeRouter.MaxRequestBodyBytes + 1,
            Encoding.UTF8.GetByteCount(paddedJson));

        using (HttpRequestMessage bigRequest = harness.CreateAuthorizedRequest(
                   HttpMethod.Post,
                   PortalHostBridgeRouter.PrefsPath,
                   new StringContent(paddedJson, Encoding.UTF8, "application/json")))
        {
            bigRequest.Headers.ExpectContinue = true;
            using HttpResponseMessage bigResponse = await harness.Client.SendAsync(bigRequest);

            Assert.Equal((HttpStatusCode)413, bigResponse.StatusCode);
            AssertHeaderContains(bigResponse, "Cache-Control", "no-store");
            string responseText = await bigResponse.Content.ReadAsStringAsync();
            using JsonDocument document = JsonDocument.Parse(responseText);
            Assert.Equal(
                PortalHostBridgeCodes.HOST_BRIDGE_BODY_TOO_LARGE,
                document.RootElement.GetProperty("code").GetString());
        }

        Assert.Empty(handler.Calls);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));

        // 2. Transfer-Encoding: chunked 超过 16 KiB：使用原始 TcpClient 发送分块请求。
        using (TcpClient rawClient = new())
        {
            await rawClient.ConnectAsync(IPAddress.Loopback, harness.Port);
            using NetworkStream stream = rawClient.GetStream();

            byte[] headBytes = Encoding.ASCII.GetBytes(
                "POST /__dshmobile/host/prefs HTTP/1.1\r\n"
                + $"Host: 127.0.0.1:{harness.Port}\r\n"
                + $"Cookie: __dshmobile_portal={harness.PortalCookie}\r\n"
                + $"Origin: {harness.Origin}\r\n"
                + "Sec-Fetch-Site: same-origin\r\n"
                + "Content-Type: application/json\r\n"
                + "Transfer-Encoding: chunked\r\n"
                + "Connection: close\r\n"
                + "\r\n");

            // 先发送两个 8192 字节完整分块（合计 16384 字节），再声明第三个 1 字节分块头以触发上限；
            // 不发送该分块的数据字节，避免服务端拒绝并关闭连接时残留未读字节导致 RST。
            using MemoryStream requestBuffer = new();
            requestBuffer.Write(headBytes);
            requestBuffer.Write(Encoding.ASCII.GetBytes("2000\r\n"));
            byte[] chunkPayload = Encoding.ASCII.GetBytes(new string('a', 8192));
            requestBuffer.Write(chunkPayload);
            requestBuffer.Write(Encoding.ASCII.GetBytes("\r\n2000\r\n"));
            requestBuffer.Write(chunkPayload);
            requestBuffer.Write(Encoding.ASCII.GetBytes("\r\n1\r\n"));
            await stream.WriteAsync(requestBuffer.ToArray());
            await stream.FlushAsync();

            using StreamReader responseReader = new(stream, Encoding.UTF8);
            string responseText = await responseReader.ReadToEndAsync();
            Assert.StartsWith("HTTP/1.1 413", responseText, StringComparison.Ordinal);
            Assert.Contains(
                PortalHostBridgeCodes.HOST_BRIDGE_BODY_TOO_LARGE,
                responseText,
                StringComparison.Ordinal);
        }

        Assert.Empty(handler.Calls);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));
    }

    [Fact]
    public async Task Proxy_HostBridge_NullHandler_Returns404Json_WithoutForwardingToUpstream()
    {
        await using ProxyHarness harness = new(restricted: true, hostBridge: null);
        await harness.AuthenticateAsync();

        using HttpRequestMessage request = harness.CreateAuthorizedRequest(
            HttpMethod.Get,
            PortalHostBridgeRouter.StatePath,
            includeOrigin: false);
        using HttpResponseMessage response = await harness.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertHeaderContains(response, "Cache-Control", "no-store");

        string responseText = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(responseText);
        Assert.Equal(
            PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND,
            document.RootElement.GetProperty("code").GetString());
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));
    }

    [Fact]
    public async Task Proxy_HostBridge_AllSevenEndpoints_EndToEnd_HeadersZeroUpstreamAndZeroCredentialLeak()
    {
        FakeHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(
            token: "dsh-launch-secret-999",
            restricted: true,
            hostBridge: handler);
        string portalCookie = await harness.AuthenticateAsync();
        Assert.NotEmpty(portalCookie);

        (HttpMethod Method, string Path, string? Body)[] requests =
        [
            (HttpMethod.Get, PortalHostBridgeRouter.StatePath, null),
            (HttpMethod.Post, PortalHostBridgeRouter.PrefsPath, "{\"themeMode\":\"dark\",\"eagerWarmup\":true}"),
            (HttpMethod.Post, PortalHostBridgeRouter.SandboxProbePath, "{}"),
            (HttpMethod.Post, PortalHostBridgeRouter.OpenNativePath, "{\"target\":\"runtime\"}"),
            (HttpMethod.Get, PortalHostBridgeRouter.WorkspaceSummaryPath, null),
            (HttpMethod.Post, PortalHostBridgeRouter.WorkspaceImportPath, "{}"),
            (HttpMethod.Post, PortalHostBridgeRouter.WorkspaceActionPath,
                "{\"action\":\"open_native_diff\",\"relativePath\":\"src/App.cs\"}"),
        ];

        foreach ((HttpMethod method, string path, string? body) in requests)
        {
            using HttpRequestMessage request = harness.CreateAuthorizedRequest(
                method,
                path,
                body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"));
            using HttpResponseMessage response = await harness.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertHeaderContains(response, "Cache-Control", "no-store");
            AssertHeaderContains(response, "Referrer-Policy", "no-referrer");
            AssertHeaderContains(response, "X-Content-Type-Options", "nosniff");

            string responseText = await response.Content.ReadAsStringAsync();
            using JsonDocument document = JsonDocument.Parse(responseText);
            JsonElement root = document.RootElement;
            Assert.Equal(200, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, root.GetProperty("code").GetString());
            Assert.True(root.TryGetProperty("data", out _));
            Assert.False(root.TryGetProperty("StatusCode", out _));
            Assert.DoesNotContain("dsh-launch-secret-999", responseText, StringComparison.Ordinal);
            Assert.DoesNotContain("upstream-secret-cookie", responseText, StringComparison.Ordinal);
            Assert.DoesNotContain(portalCookie, responseText, StringComparison.Ordinal);
        }

        Assert.Equal(7, handler.Calls.Count);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));

        // 再发一个普通同源请求，确认上游桩本身工作正常，而宿主桥请求从未转发到上游。
        using HttpRequestMessage pingRequest = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/ping");
        using HttpResponseMessage pingResponse = await harness.Client.SendAsync(pingRequest);
        Assert.Equal(HttpStatusCode.OK, pingResponse.StatusCode);
        string pingBody = await pingResponse.Content.ReadAsStringAsync();
        Assert.Contains("\"upstream\":true", pingBody, StringComparison.Ordinal);
        Assert.Contains("GET /api/ping", harness.Upstream.Requests);
        Assert.Equal(0, CountHostBridgeUpstreamRequests(harness));
    }

    // ------------------------------------------------------------------------------------------------
    // 测试辅助
    // ------------------------------------------------------------------------------------------------

    private static ReadOnlyMemory<byte> Utf8(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    private static JsonDocument ParseSerialized(PortalHostBridgeResult result)
    {
        // 序列化结果必须是合法 JSON，且外层字段统一为 camelCase。
        string text = PortalHostBridgeResult.SerializeResponseText(result);
        JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement;
        Assert.True(root.TryGetProperty("statusCode", out _));
        Assert.True(root.TryGetProperty("code", out _));
        Assert.False(root.TryGetProperty("StatusCode", out _));
        Assert.False(root.TryGetProperty("Code", out _));
        return document;
    }

    private static void AssertHeaderContains(HttpResponseMessage response, string name, string expected)
    {
        Assert.True(
            response.Headers.TryGetValues(name, out IEnumerable<string>? values),
            $"响应缺少 {name} 头。");
        Assert.Contains(
            values,
            value => value.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    private static string BuildPaddedPrefsJson(int totalBytes)
    {
        const string prefix = "{\"themeMode\":\"dark\",\"pad\":\"";
        const string suffix = "\"}";
        int paddingLength = totalBytes - prefix.Length - suffix.Length;
        Assert.True(paddingLength > 0);
        return prefix + new string('a', paddingLength) + suffix;
    }

    private static int CountHostBridgeUpstreamRequests(ProxyHarness harness)
    {
        return harness.Upstream.Requests.Count(
            request => request.Contains("/__dshmobile/host/", StringComparison.Ordinal));
    }
}
