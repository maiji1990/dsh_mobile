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

        public PortalRuntimeChannelPatch? LastRuntimeChannelPatch { get; private set; }

        public PortalRuntimeCheckUpdateRequest? LastRuntimeCheckUpdateRequest { get; private set; }

        public PortalRuntimeApplyUpdateRequest? LastRuntimeApplyUpdateRequest { get; private set; }

        public PortalNetworkConfigPatch? LastNetworkConfigPatch { get; private set; }

        public PortalNetworkSourceUpsertRequest? LastNetworkSourceUpsertRequest { get; private set; }

        public string? LastDeletedNetworkSourceId { get; private set; }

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
                        CreateWorkspaceSummary(),
                        SafeAreaTopCssPx: 33,
                        SafeAreaBottomCssPx: 24)));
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
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteString("target", target))));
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
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("imported", true))));
        }

        public Task<PortalHostBridgeResult> RunWorkspaceActionAsync(
            string action,
            string? relativePath,
            CancellationToken cancellationToken)
        {
            Record(nameof(RunWorkspaceActionAsync), $"{action}:{relativePath ?? string.Empty}");
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteString("action", action);
                        writer.WriteString("relativePath", relativePath);
                    })));
        }

        public Task<PortalHostBridgeResult> GetRuntimeInfoAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetRuntimeInfoAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(CreateRuntimeInfo()));
        }

        public Task<PortalHostBridgeResult> GetRuntimeLogsAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetRuntimeLogsAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(new PortalRuntimeLogsResult(["[runtime] ready"], false)));
        }

        public Task<PortalHostBridgeResult> UpdateRuntimeChannelAsync(
            PortalRuntimeChannelPatch patch,
            CancellationToken cancellationToken)
        {
            string detail =
                $"channel={patch.Channel ?? "<null>"};"
                + $"autoCheckUpdates={patch.AutoCheckUpdates?.ToString() ?? "<null>"}";
            Record(nameof(UpdateRuntimeChannelAsync), detail);
            ThrowIfConfigured();
            LastRuntimeChannelPatch = patch;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteString("channel", patch.Channel);
                        WriteNullableBoolean(writer, "autoCheckUpdates", patch.AutoCheckUpdates);
                    })));
        }

        public Task<PortalHostBridgeResult> CheckRuntimeUpdateAsync(
            PortalRuntimeCheckUpdateRequest request,
            CancellationToken cancellationToken)
        {
            Record(nameof(CheckRuntimeUpdateAsync), request.Channel ?? "<null>");
            ThrowIfConfigured();
            LastRuntimeCheckUpdateRequest = request;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("channel", request.Channel);
                    })));
        }

        public Task<PortalHostBridgeResult> RestartRuntimeAsync(CancellationToken cancellationToken)
        {
            Record(nameof(RestartRuntimeAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("ok", true))));
        }

        public Task<PortalHostBridgeResult> StopRuntimeAsync(CancellationToken cancellationToken)
        {
            Record(nameof(StopRuntimeAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("ok", true))));
        }

        public Task<PortalHostBridgeResult> ApplyRuntimeUpdateAsync(
            PortalRuntimeApplyUpdateRequest request,
            CancellationToken cancellationToken)
        {
            Record(nameof(ApplyRuntimeUpdateAsync), request.Kind ?? "<null>");
            ThrowIfConfigured();
            LastRuntimeApplyUpdateRequest = request;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("kind", request.Kind);
                    })));
        }

        public Task<PortalHostBridgeResult> GetNetworkStateAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetNetworkStateAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(CreateNetworkState()));
        }

        public Task<PortalHostBridgeResult> ProbeNetworkAsync(CancellationToken cancellationToken)
        {
            Record(nameof(ProbeNetworkAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("ok", true))));
        }

        public Task<PortalHostBridgeResult> UpdateNetworkConfigAsync(
            PortalNetworkConfigPatch patch,
            CancellationToken cancellationToken)
        {
            string detail =
                $"autoProbe={patch.AutoProbe?.ToString() ?? "<null>"};"
                + $"proxyEnabled={patch.ProxyEnabled?.ToString() ?? "<null>"};"
                + $"proxyUrl={patch.ProxyUrl ?? "<null>"};"
                + $"hasProxyUrl={patch.HasProxyUrl};"
                + $"pinnedKind={patch.PinnedKind ?? "<null>"};"
                + $"pinnedId={patch.PinnedId ?? "<null>"};"
                + $"endpointId={patch.EndpointId ?? "<null>"};"
                + $"endpointEnabled={patch.EndpointEnabled?.ToString() ?? "<null>"}";
            Record(nameof(UpdateNetworkConfigAsync), detail);
            ThrowIfConfigured();
            LastNetworkConfigPatch = patch;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        WriteNullableBoolean(writer, "autoProbe", patch.AutoProbe);
                        WriteNullableBoolean(writer, "proxyEnabled", patch.ProxyEnabled);
                        writer.WriteString("proxyUrl", patch.ProxyUrl);
                        writer.WriteBoolean("hasProxyUrl", patch.HasProxyUrl);
                        writer.WriteString("pinnedKind", patch.PinnedKind);
                        writer.WriteString("pinnedId", patch.PinnedId);
                        writer.WriteString("endpointId", patch.EndpointId);
                        WriteNullableBoolean(writer, "endpointEnabled", patch.EndpointEnabled);
                    })));
        }

        public Task<PortalHostBridgeResult> UpsertNetworkSourceAsync(
            PortalNetworkSourceUpsertRequest request,
            CancellationToken cancellationToken)
        {
            Record(nameof(UpsertNetworkSourceAsync), $"{request.Kind}:{request.Id ?? "<new>"}");
            ThrowIfConfigured();
            LastNetworkSourceUpsertRequest = request;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("id", request.Id ?? "generated");
                    })));
        }

        public Task<PortalHostBridgeResult> DeleteNetworkSourceAsync(
            string id,
            CancellationToken cancellationToken)
        {
            Record(nameof(DeleteNetworkSourceAsync), id);
            ThrowIfConfigured();
            LastDeletedNetworkSourceId = id;
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("id", id);
                    })));
        }

        public Task<PortalHostBridgeResult> GetAutomationStateAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetAutomationStateAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(CreateAutomationState()));
        }

        public Task<PortalHostBridgeResult> UpdateAutomationPolicyAsync(
            PortalAutomationPolicyPatch patch,
            CancellationToken cancellationToken)
        {
            string detail =
                $"relayEnabled={patch.RelayEnabled?.ToString() ?? "<null>"};"
                + $"surfacePreference={patch.SurfacePreference ?? "<null>"}";
            Record(nameof(UpdateAutomationPolicyAsync), detail);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("ok", true))));
        }

        public Task<PortalHostBridgeResult> RequestAutomationPermissionAsync(
            string permission,
            CancellationToken cancellationToken)
        {
            Record(nameof(RequestAutomationPermissionAsync), permission);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("permission", permission);
                    })));
        }

        public Task<PortalHostBridgeResult> GetRemoteStateAsync(CancellationToken cancellationToken)
        {
            Record(nameof(GetRemoteStateAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(PortalHostBridgeResult.Ok(CreateRemoteState()));
        }

        public Task<PortalHostBridgeResult> UpsertRemoteHostAsync(
            PortalRemoteHostUpsertRequest request,
            CancellationToken cancellationToken)
        {
            Record(nameof(UpsertRemoteHostAsync), $"{request.Host}:{request.Port}:{request.User}:{request.DshPort}");
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("id", request.Id ?? "generated");
                    })));
        }

        public Task<PortalHostBridgeResult> DeleteRemoteHostAsync(
            string id,
            CancellationToken cancellationToken)
        {
            Record(nameof(DeleteRemoteHostAsync), id);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("id", id);
                    })));
        }

        public Task<PortalHostBridgeResult> ConnectRemoteHostAsync(
            string id,
            CancellationToken cancellationToken)
        {
            Record(nameof(ConnectRemoteHostAsync), id);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer =>
                    {
                        writer.WriteBoolean("ok", true);
                        writer.WriteString("id", id);
                    })));
        }

        public Task<PortalHostBridgeResult> DisconnectRemoteHostAsync(CancellationToken cancellationToken)
        {
            Record(nameof(DisconnectRemoteHostAsync), null);
            ThrowIfConfigured();
            return Task.FromResult(
                PortalHostBridgeResult.Ok(
                    BuildJsonObject(writer => writer.WriteBoolean("ok", true))));
        }

        private static JsonElement BuildJsonObject(Action<Utf8JsonWriter> write)
        {
            using MemoryStream stream = new();
            using (Utf8JsonWriter writer = new(stream))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }

            using JsonDocument document = JsonDocument.Parse(stream.ToArray());
            return document.RootElement.Clone();
        }

        private static void WriteNullableBoolean(Utf8JsonWriter writer, string propertyName, bool? value)
        {
            if (value is { } boolValue)
            {
                writer.WriteBoolean(propertyName, boolValue);
            }
            else
            {
                writer.WriteNull(propertyName);
            }
        }

        private static PortalWorkspaceSummary CreateWorkspaceSummary()
        {
            return new PortalWorkspaceSummary("dsh_mobile", 4, 2, true);
        }

        private static PortalRuntimeInfo CreateRuntimeInfo()
        {
            return new PortalRuntimeInfo(
                "0.1.0",
                "ready",
                "0.3.0-rc.3",
                "2026.01",
                "stable",
                true,
                true,
                false,
                null,
                false,
                null,
                null,
                null,
                true,
                true,
                536_870_912L);
        }

        private static PortalNetworkSourceDto CreateNetworkSource()
        {
            return new PortalNetworkSourceDto(
                "gh-official",
                "GitHub 官方",
                "github",
                "direct",
                "https://github.com",
                true,
                true,
                true,
                false,
                42,
                true,
                null);
        }

        private static PortalNetworkStateDto CreateNetworkState()
        {
            return new PortalNetworkStateDto(
                true,
                false,
                new PortalNetworkProxyDto(true, "http://127.0.0.1:7890"),
                null,
                false,
                CreateNetworkSource(),
                null,
                [CreateNetworkSource()],
                []);
        }

        private static PortalAutomationStateDto CreateAutomationState()
        {
            return new PortalAutomationStateDto(
                "running",
                true,
                true,
                null,
                true,
                true,
                "granted",
                true,
                true,
                "available",
                1,
                10_000,
                "granted",
                "foreground",
                ["ui_snapshot", "ui_action"]);
        }

        private static PortalRemoteStateDto CreateRemoteState()
        {
            return new PortalRemoteStateDto(
                null,
                "SHA256:fake-preview",
                true,
                true,
                null,
                [],
                null);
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
    /// 返回未登记匿名类型载荷的宿主桥接处理器桩：用于验证源生成序列化拒绝未登记类型后，
    /// 代理回退为完整的 500 JSON 响应而非零字节断连。
    /// </summary>
    private sealed class UnregisteredPayloadHostBridgeHandler : IPortalHostBridgeHandler
    {
        public Task<PortalHostBridgeResult> GetStateAsync(CancellationToken cancellationToken)
        {
            // 匿名类型未登记在 PortalHostBridgeJsonContext 中，序列化时将抛出 NotSupportedException。
            return Task.FromResult(PortalHostBridgeResult.Ok(new { unexpected = true }));
        }

        public Task<PortalHostBridgeResult> UpdatePrefsAsync(
            PortalHostBridgePrefsPatch patch,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }

        public Task<PortalHostBridgeResult> ProbeSandboxAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }

        public Task<PortalHostBridgeResult> OpenNativeAsync(string target, CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }

        public Task<PortalHostBridgeResult> GetWorkspaceSummaryAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }

        public Task<PortalHostBridgeResult> ImportWorkspaceFileAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }

        public Task<PortalHostBridgeResult> RunWorkspaceActionAsync(
            string action,
            string? relativePath,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(PortalHostBridgeResult.Unavailable());
        }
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
            Assert.Equal(33, data.GetProperty("safeAreaTopCssPx").GetInt32());
            Assert.Equal(24, data.GetProperty("safeAreaBottomCssPx").GetInt32());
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

    [Fact]
    public async Task Router_NewTwentyRoutes_AllowlistAndMethodSeparation()
    {
        string[] getRoutes =
        [
            PortalHostBridgeRouter.RuntimeInfoPath,
            PortalHostBridgeRouter.RuntimeLogsPath,
            PortalHostBridgeRouter.NetworkStatePath,
            PortalHostBridgeRouter.AutomationStatePath,
            PortalHostBridgeRouter.RemoteStatePath,
        ];
        string[] postRoutes =
        [
            PortalHostBridgeRouter.RuntimeChannelPath,
            PortalHostBridgeRouter.RuntimeCheckUpdatePath,
            PortalHostBridgeRouter.RuntimeRestartPath,
            PortalHostBridgeRouter.RuntimeStopPath,
            PortalHostBridgeRouter.RuntimeApplyUpdatePath,
            PortalHostBridgeRouter.NetworkProbePath,
            PortalHostBridgeRouter.NetworkConfigPath,
            PortalHostBridgeRouter.NetworkSourceUpsertPath,
            PortalHostBridgeRouter.NetworkSourceDeletePath,
            PortalHostBridgeRouter.AutomationPolicyPath,
            PortalHostBridgeRouter.AutomationRequestPermissionPath,
            PortalHostBridgeRouter.RemoteHostUpsertPath,
            PortalHostBridgeRouter.RemoteHostDeletePath,
            PortalHostBridgeRouter.RemoteConnectPath,
            PortalHostBridgeRouter.RemoteDisconnectPath,
        ];

        // 新增 5 条 GET 与 15 条 POST 路由必须互不重叠且全部属于已知路由。
        Assert.Equal(5, getRoutes.Length);
        Assert.Equal(15, postRoutes.Length);
        Assert.Equal(20, getRoutes.Concat(postRoutes).Distinct(StringComparer.Ordinal).Count());
        foreach (string route in getRoutes)
        {
            string absolute = $"http://127.0.0.1:3080{route}";
            Assert.True(PortalHostBridgeRouter.IsAllowedGetPath(route), $"GET 路由 origin-form 应放行：{route}");
            Assert.False(PortalHostBridgeRouter.IsAllowedPostPath(route), $"GET 路由不应进入 POST 白名单：{route}");
            Assert.True(PortalHostBridgeRouter.IsKnownRoute(route), $"GET 路由应属于已知路由：{route}");
            Assert.True(PortalHostBridgeRouter.IsAllowedGetPath(absolute), $"GET 路由完整回环地址应放行：{absolute}");
            Assert.False(PortalHostBridgeRouter.IsAllowedPostPath(absolute), $"GET 路由完整地址不应进入 POST 白名单：{absolute}");
            Assert.True(PortalHostBridgeRouter.IsKnownRoute(absolute), $"GET 路由完整地址应属于已知路由：{absolute}");
        }

        foreach (string route in postRoutes)
        {
            string absolute = $"http://127.0.0.1:3080{route}";
            Assert.True(PortalHostBridgeRouter.IsAllowedPostPath(route), $"POST 路由 origin-form 应放行：{route}");
            Assert.False(PortalHostBridgeRouter.IsAllowedGetPath(route), $"POST 路由不应进入 GET 白名单：{route}");
            Assert.True(PortalHostBridgeRouter.IsKnownRoute(route), $"POST 路由应属于已知路由：{route}");
            Assert.True(PortalHostBridgeRouter.IsAllowedPostPath(absolute), $"POST 路由完整回环地址应放行：{absolute}");
            Assert.False(PortalHostBridgeRouter.IsAllowedGetPath(absolute), $"POST 路由完整地址不应进入 GET 白名单：{absolute}");
            Assert.True(PortalHostBridgeRouter.IsKnownRoute(absolute), $"POST 路由完整地址应属于已知路由：{absolute}");
        }

        // 查询串、百分号编码与路径穿越（含 origin-form 与完整回环地址）必须一律被拒绝。
        foreach (string route in getRoutes.Concat(postRoutes))
        {
            string absolute = $"http://127.0.0.1:3080{route}";
            string[] invalidTargets =
            [
                route + "?x=1",
                absolute + "?x=1",
                route + "%2f",
                absolute + "%2f",
                route + "/../x",
                absolute + "/../x",
            ];
            foreach (string target in invalidTargets)
            {
                Assert.False(PortalHostBridgeRouter.IsAllowedGetPath(target), $"非法目标不应放行 GET：{target}");
                Assert.False(PortalHostBridgeRouter.IsAllowedPostPath(target), $"非法目标不应放行 POST：{target}");
                Assert.False(PortalHostBridgeRouter.IsKnownRoute(target), $"非法目标不应属于已知路由：{target}");
            }
        }

        // 方法错配统一返回 405 HOST_BRIDGE_METHOD_NOT_ALLOWED，且不得调用处理器。
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;
        foreach (string route in getRoutes)
        {
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                route,
                Utf8("{}"),
                handler,
                ct);
            Assert.Equal(405, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED, result.Code);
        }

        foreach (string route in postRoutes)
        {
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "GET",
                route,
                ReadOnlyMemory<byte>.Empty,
                handler,
                ct);
            Assert.Equal(405, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED, result.Code);
        }

        Assert.Empty(handler.Calls);

        // PortalNavigation 放行校验：GET 路由作为 Resource、POST 路由作为 Form 必须放行，反向请求类型必须拒绝。
        const int port = 3080;
        string origin = $"http://127.0.0.1:{port}";
        WebGeneration current = new(1, 1);
        foreach (string route in getRoutes)
        {
            Assert.Equal(
                PortalDecision.Allow,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Resource,
                    port,
                    current,
                    current,
                    null,
                    false));
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Form,
                    port,
                    current,
                    current,
                    null,
                    false));
        }

        foreach (string route in postRoutes)
        {
            Assert.Equal(
                PortalDecision.Allow,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Form,
                    port,
                    current,
                    current,
                    null,
                    false));
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Resource,
                    port,
                    current,
                    current,
                    null,
                    false));
        }

        // 未登录代次（进程/凭据为 0）或代次不匹配时必须拒绝。
        WebGeneration unbound = new(0, 0);
        WebGeneration mismatched = new(2, 1);
        foreach (string route in getRoutes)
        {
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Resource,
                    port,
                    unbound,
                    unbound,
                    null,
                    false));
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Resource,
                    port,
                    mismatched,
                    current,
                    null,
                    false));
        }

        foreach (string route in postRoutes)
        {
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Form,
                    port,
                    unbound,
                    unbound,
                    null,
                    false));
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + route,
                    PortalRequestKind.Form,
                    port,
                    mismatched,
                    current,
                    null,
                    false));
        }

        // 已知前缀下的未知子路径必须拒绝。
        string[] unknownSubPaths =
        [
            "/__dshmobile/host/unknown",
            "/__dshmobile/host/runtime/unknown",
            "/__dshmobile/host/network/unknown",
            "/__dshmobile/host/automation/unknown",
            "/__dshmobile/host/remote/unknown",
        ];
        foreach (string subPath in unknownSubPaths)
        {
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + subPath,
                    PortalRequestKind.Resource,
                    port,
                    current,
                    current,
                    null,
                    false));
            Assert.Equal(
                PortalDecision.Deny,
                PortalNavigation.Decide(
                    origin + subPath,
                    PortalRequestKind.Form,
                    port,
                    current,
                    current,
                    null,
                    false));
        }
    }

    [Fact]
    public async Task Router_RuntimeRoutes_ValidAndInvalidInputs()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        // runtime/info 正常读取运行与更新状态快照。
        PortalHostBridgeResult infoResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.RuntimeInfoPath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, infoResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, infoResult.Code);
        using (JsonDocument infoDocument = ParseSerialized(infoResult))
        {
            JsonElement data = infoDocument.RootElement.GetProperty("data");
            Assert.Equal("0.1.0", data.GetProperty("appVersion").GetString());
            Assert.Equal("ready", data.GetProperty("dshState").GetString());
            Assert.Equal("stable", data.GetProperty("channel").GetString());
            Assert.True(data.GetProperty("autoCheckUpdates").GetBoolean());
            Assert.True(data.GetProperty("hostOwnsProcesses").GetBoolean());
            Assert.True(data.GetProperty("runtimeInstalled").GetBoolean());
            Assert.True(data.GetProperty("linkShimOk").GetBoolean());
        }

        Assert.Equal("GetRuntimeInfoAsync", handler.Calls.Last().Name);

        // runtime/logs 正常读取脱敏日志。
        PortalHostBridgeResult logsResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.RuntimeLogsPath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, logsResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, logsResult.Code);
        using (JsonDocument logsDocument = ParseSerialized(logsResult))
        {
            JsonElement data = logsDocument.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("lines").GetArrayLength());
            Assert.Equal("[runtime] ready", data.GetProperty("lines")[0].GetString());
            Assert.False(data.GetProperty("truncated").GetBoolean());
        }

        Assert.Equal("GetRuntimeLogsAsync", handler.Calls.Last().Name);

        // runtime/restart 与 runtime/stop：空请求体与空对象均合法。
        foreach (string route in new[] { PortalHostBridgeRouter.RuntimeRestartPath, PortalHostBridgeRouter.RuntimeStopPath })
        {
            string expectedCall = route == PortalHostBridgeRouter.RuntimeRestartPath
                ? "RestartRuntimeAsync"
                : "StopRuntimeAsync";
            string?[] validBodies = [null, "{}"];
            foreach (string? body in validBodies)
            {
                int before = handler.Calls.Count;
                PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                    "POST",
                    route,
                    body is null ? ReadOnlyMemory<byte>.Empty : Utf8(body),
                    handler,
                    ct);
                Assert.Equal(200, result.StatusCode);
                Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
                Assert.Equal(before + 1, handler.Calls.Count);
                Assert.Equal(expectedCall, handler.Calls.Last().Name);
                using JsonDocument document = ParseSerialized(result);
                Assert.True(document.RootElement.GetProperty("data").GetProperty("ok").GetBoolean());
            }

            string[] invalidBodies = ["{\"extra\":1}", "{\"force\":true}", "{\"reason\":\"manual\"}"];
            foreach (string body in invalidBodies)
            {
                int before = handler.Calls.Count;
                PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                    "POST",
                    route,
                    Utf8(body),
                    handler,
                    ct);
                Assert.Equal(400, result.StatusCode);
                Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
                Assert.Equal(before, handler.Calls.Count);
            }
        }

        // runtime/channel：支持仅改 channel、仅改 autoCheckUpdates 或两者同改。
        (string Body, string? Channel, bool? AutoCheckUpdates)[] validChannelBodies =
        [
            ("{\"channel\":\"preview\"}", "preview", null),
            ("{\"autoCheckUpdates\":false}", null, false),
            ("{\"channel\":\"stable\",\"autoCheckUpdates\":true}", "stable", true),
        ];
        foreach ((string body, string? expectedChannel, bool? expectedAutoCheckUpdates) in validChannelBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeChannelPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("UpdateRuntimeChannelAsync", handler.Calls.Last().Name);
            Assert.NotNull(handler.LastRuntimeChannelPatch);
            Assert.Equal(expectedChannel, handler.LastRuntimeChannelPatch!.Channel);
            Assert.Equal(expectedAutoCheckUpdates, handler.LastRuntimeChannelPatch.AutoCheckUpdates);
        }

        string[] invalidChannelBodies =
        [
            "{}",
            "{\"unknown\":true}",
            "{\"channel\":\"nightly\"}",
            "{\"autoCheckUpdates\":\"true\"}",
            "{\"channel\":\"stable\",\"channel\":\"preview\"}",
        ];
        foreach (string body in invalidChannelBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeChannelPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // runtime/check-update：允许空体、空对象、channel 为 null 或白名单通道。
        (string? Body, string? ExpectedChannel)[] validCheckUpdateBodies =
        [
            (null, null),
            ("{}", null),
            ("{\"channel\":null}", null),
            ("{\"channel\":\"preview\"}", "preview"),
            ("{\"channel\":\"stable\"}", "stable"),
        ];
        foreach ((string? body, string? expectedChannel) in validCheckUpdateBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeCheckUpdatePath,
                body is null ? ReadOnlyMemory<byte>.Empty : Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("CheckRuntimeUpdateAsync", handler.Calls.Last().Name);
            Assert.NotNull(handler.LastRuntimeCheckUpdateRequest);
            Assert.Equal(expectedChannel, handler.LastRuntimeCheckUpdateRequest!.Channel);
        }

        string[] invalidCheckUpdateBodies =
        [
            "{\"channel\":\"nightly\"}",
            "{\"channel\":\"stable\",\"other\":true}",
            "{\"unknown\":true}",
            "{\"channel\":\"stable\",\"channel\":\"preview\"}",
        ];
        foreach (string body in invalidCheckUpdateBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeCheckUpdatePath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // runtime/apply-update：允许空体、空对象、kind 为 null、layers 或 app。
        (string? Body, string? ExpectedKind)[] validApplyUpdateBodies =
        [
            (null, null),
            ("{}", null),
            ("{\"kind\":null}", null),
            ("{\"kind\":\"layers\"}", "layers"),
            ("{\"kind\":\"app\"}", "app"),
        ];
        foreach ((string? body, string? expectedKind) in validApplyUpdateBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeApplyUpdatePath,
                body is null ? ReadOnlyMemory<byte>.Empty : Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("ApplyRuntimeUpdateAsync", handler.Calls.Last().Name);
            Assert.NotNull(handler.LastRuntimeApplyUpdateRequest);
            Assert.Equal(expectedKind, handler.LastRuntimeApplyUpdateRequest!.Kind);
        }

        string[] invalidApplyUpdateBodies =
        [
            "{\"kind\":\"all\"}",
            "{\"kind\":\"layers\",\"extra\":true}",
            "{\"unknown\":true}",
            "{\"kind\":\"app\",\"kind\":\"layers\"}",
        ];
        foreach (string body in invalidApplyUpdateBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RuntimeApplyUpdatePath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // 处理器抛异常时必须返回 500 HOST_BRIDGE_INTERNAL_ERROR，且响应体绝不泄露异常消息原文。
        const string secret = "runtime-leak-secret-777";
        FakeHostBridgeHandler throwingHandler = new()
        {
            ThrowOnCall = new InvalidOperationException($"token={secret}"),
        };
        PortalHostBridgeResult infoError = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.RuntimeInfoPath,
            ReadOnlyMemory<byte>.Empty,
            throwingHandler,
            ct);
        Assert.Equal(500, infoError.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR, infoError.Code);
        string infoErrorText = PortalHostBridgeResult.SerializeResponseText(infoError);
        Assert.DoesNotContain(secret, infoErrorText, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", infoErrorText, StringComparison.Ordinal);

        PortalHostBridgeResult restartError = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.RuntimeRestartPath,
            ReadOnlyMemory<byte>.Empty,
            throwingHandler,
            ct);
        Assert.Equal(500, restartError.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR, restartError.Code);
        string restartErrorText = PortalHostBridgeResult.SerializeResponseText(restartError);
        Assert.DoesNotContain(secret, restartErrorText, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", restartErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Router_NetworkRoutes_ValidAndInvalidInputs()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        // network/state 正常读取网络与镜像状态快照。
        PortalHostBridgeResult stateResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.NetworkStatePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, stateResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, stateResult.Code);
        using (JsonDocument stateDocument = ParseSerialized(stateResult))
        {
            JsonElement data = stateDocument.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("autoProbe").GetBoolean());
            Assert.True(data.GetProperty("proxy").GetProperty("enabled").GetBoolean());
            Assert.Equal("http://127.0.0.1:7890", data.GetProperty("proxy").GetProperty("url").GetString());
            Assert.Equal(1, data.GetProperty("github").GetArrayLength());
            Assert.Equal("gh-official", data.GetProperty("github")[0].GetProperty("id").GetString());
            Assert.Equal(0, data.GetProperty("npm").GetArrayLength());
        }

        Assert.Equal("GetNetworkStateAsync", handler.Calls.Last().Name);

        // network/probe：空体与空对象均合法，非空字段拒绝。
        foreach (string? body in new string?[] { null, "{}" })
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkProbePath,
                body is null ? ReadOnlyMemory<byte>.Empty : Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("ProbeNetworkAsync", handler.Calls.Last().Name);
            using JsonDocument document = ParseSerialized(result);
            Assert.True(document.RootElement.GetProperty("data").GetProperty("ok").GetBoolean());
        }

        int probeCallsBeforeInvalid = handler.Calls.Count;
        PortalHostBridgeResult probeInvalid = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.NetworkProbePath,
            Utf8("{\"force\":true}"),
            handler,
            ct);
        Assert.Equal(400, probeInvalid.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, probeInvalid.Code);
        Assert.Equal(probeCallsBeforeInvalid, handler.Calls.Count);

        // network/config 合法补丁：单字段、成对字段与全字段组合。
        async Task<PortalNetworkConfigPatch> DispatchValidConfigAsync(string body)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkConfigPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("UpdateNetworkConfigAsync", handler.Calls.Last().Name);
            Assert.NotNull(handler.LastNetworkConfigPatch);
            return handler.LastNetworkConfigPatch!;
        }

        PortalNetworkConfigPatch autoProbePatch = await DispatchValidConfigAsync("{\"autoProbe\":false}");
        Assert.False(autoProbePatch.AutoProbe);
        Assert.Null(autoProbePatch.ProxyEnabled);
        Assert.False(autoProbePatch.HasProxyUrl);
        Assert.Null(autoProbePatch.ProxyUrl);
        Assert.Null(autoProbePatch.PinnedKind);
        Assert.Null(autoProbePatch.PinnedId);
        Assert.Null(autoProbePatch.EndpointId);
        Assert.Null(autoProbePatch.EndpointEnabled);

        PortalNetworkConfigPatch proxyEnabledPatch = await DispatchValidConfigAsync("{\"proxyEnabled\":true}");
        Assert.True(proxyEnabledPatch.ProxyEnabled);
        Assert.Null(proxyEnabledPatch.AutoProbe);
        Assert.False(proxyEnabledPatch.HasProxyUrl);

        // 显式传 proxyUrl: null 必须让 HasProxyUrl 为 true 且 ProxyUrl 为 null，以区别于未传代理地址。
        PortalNetworkConfigPatch clearProxyPatch = await DispatchValidConfigAsync("{\"proxyUrl\":null}");
        Assert.True(clearProxyPatch.HasProxyUrl);
        Assert.Null(clearProxyPatch.ProxyUrl);
        Assert.False(clearProxyPatch.IsEmpty());
        Assert.Null(clearProxyPatch.ProxyEnabled);

        PortalNetworkConfigPatch httpProxyPatch = await DispatchValidConfigAsync("{\"proxyUrl\":\"http://127.0.0.1:7890\"}");
        Assert.True(httpProxyPatch.HasProxyUrl);
        Assert.Equal("http://127.0.0.1:7890", httpProxyPatch.ProxyUrl);

        PortalNetworkConfigPatch socksProxyPatch =
            await DispatchValidConfigAsync("{\"proxyUrl\":\"socks5://127.0.0.1:1080\"}");
        Assert.True(socksProxyPatch.HasProxyUrl);
        Assert.Equal("socks5://127.0.0.1:1080", socksProxyPatch.ProxyUrl);

        PortalNetworkConfigPatch pinnedPatch =
            await DispatchValidConfigAsync("{\"pinnedKind\":\"github\",\"pinnedId\":\"gh-official\"}");
        Assert.Equal("github", pinnedPatch.PinnedKind);
        Assert.Equal("gh-official", pinnedPatch.PinnedId);
        Assert.Null(pinnedPatch.EndpointId);
        Assert.Null(pinnedPatch.EndpointEnabled);

        PortalNetworkConfigPatch endpointPatch =
            await DispatchValidConfigAsync("{\"endpointId\":\"gh-official\",\"endpointEnabled\":false}");
        Assert.Equal("gh-official", endpointPatch.EndpointId);
        Assert.False(endpointPatch.EndpointEnabled);
        Assert.Null(endpointPatch.PinnedKind);
        Assert.Null(endpointPatch.PinnedId);

        PortalNetworkConfigPatch combinedPatch = await DispatchValidConfigAsync(
            "{\"autoProbe\":true,\"proxyEnabled\":true,\"proxyUrl\":\"http://127.0.0.1:7890\","
            + "\"pinnedKind\":\"npm\",\"pinnedId\":\"npm-1\",\"endpointId\":\"npm-1\",\"endpointEnabled\":false}");
        Assert.True(combinedPatch.AutoProbe);
        Assert.True(combinedPatch.ProxyEnabled);
        Assert.True(combinedPatch.HasProxyUrl);
        Assert.Equal("http://127.0.0.1:7890", combinedPatch.ProxyUrl);
        Assert.Equal("npm", combinedPatch.PinnedKind);
        Assert.Equal("npm-1", combinedPatch.PinnedId);
        Assert.Equal("npm-1", combinedPatch.EndpointId);
        Assert.False(combinedPatch.EndpointEnabled);

        // network/config 非法补丁：空对象、单边不成对、带凭据 URL、非白名单 scheme、非法 pinnedId、未知字段。
        string[] invalidConfigBodies =
        [
            "{}",
            "{\"pinnedKind\":\"github\"}",
            "{\"pinnedId\":\"gh-official\"}",
            "{\"endpointId\":\"gh-official\"}",
            "{\"endpointEnabled\":true}",
            "{\"proxyUrl\":\"http://user:pass@127.0.0.1:7890\"}",
            "{\"proxyUrl\":\"ftp://127.0.0.1:21\"}",
            "{\"pinnedKind\":\"github\",\"pinnedId\":\"../x\"}",
            "{\"unknown\":true}",
        ];
        foreach (string body in invalidConfigBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkConfigPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // network/sources/upsert 合法新增与更新。
        async Task<PortalNetworkSourceUpsertRequest> DispatchValidUpsertAsync(string body)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkSourceUpsertPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("UpsertNetworkSourceAsync", handler.Calls.Last().Name);
            Assert.NotNull(handler.LastNetworkSourceUpsertRequest);
            return handler.LastNetworkSourceUpsertRequest!;
        }

        PortalNetworkSourceUpsertRequest upsertNewNullId = await DispatchValidUpsertAsync(
            "{\"id\":null,\"name\":\"  镜像 A  \",\"kind\":\"npm\",\"mode\":\"mirror_base\","
            + "\"baseUrl\":\"https://registry.npmmirror.com\",\"requiresAuthentication\":true,\"enabled\":false}");
        Assert.Null(upsertNewNullId.Id);
        Assert.Equal("镜像 A", upsertNewNullId.Name);
        Assert.Equal("npm", upsertNewNullId.Kind);
        Assert.Equal("mirror_base", upsertNewNullId.Mode);
        Assert.Equal("https://registry.npmmirror.com", upsertNewNullId.BaseUrl);
        Assert.True(upsertNewNullId.RequiresAuthentication);
        Assert.False(upsertNewNullId.Enabled);
        Assert.Equal("npm:<new>", handler.Calls.Last().Argument);

        PortalNetworkSourceUpsertRequest upsertNewOmittedId = await DispatchValidUpsertAsync(
            "{\"name\":\"镜像 B\",\"kind\":\"github\",\"mode\":\"direct\",\"baseUrl\":\"https://github.com\"}");
        Assert.Null(upsertNewOmittedId.Id);
        Assert.Equal("镜像 B", upsertNewOmittedId.Name);
        Assert.Equal("github", upsertNewOmittedId.Kind);
        Assert.Equal("direct", upsertNewOmittedId.Mode);
        Assert.False(upsertNewOmittedId.RequiresAuthentication);
        Assert.True(upsertNewOmittedId.Enabled);

        PortalNetworkSourceUpsertRequest upsertExisting = await DispatchValidUpsertAsync(
            "{\"id\":\"custom_1\",\"name\":\"镜像 C\",\"kind\":\"npm\",\"mode\":\"prefix_proxy\","
            + "\"baseUrl\":\"http://127.0.0.1:4873\",\"requiresAuthentication\":false,\"enabled\":true}");
        Assert.Equal("custom_1", upsertExisting.Id);
        Assert.Equal("镜像 C", upsertExisting.Name);
        Assert.Equal("npm", upsertExisting.Kind);
        Assert.Equal("prefix_proxy", upsertExisting.Mode);
        Assert.Equal("http://127.0.0.1:4873", upsertExisting.BaseUrl);
        Assert.False(upsertExisting.RequiresAuthentication);
        Assert.True(upsertExisting.Enabled);
        Assert.Equal("npm:custom_1", handler.Calls.Last().Argument);

        // network/sources/upsert 非法输入：缺失必填字段、非法 mode、带凭据或非 http(s) 地址、非法 name、未知字段。
        string longNameBody = JsonSerializer.Serialize(
            new
            {
                name = new string('a', 129),
                kind = "npm",
                mode = "mirror_base",
                baseUrl = "https://registry.npmmirror.com",
            });
        string controlNameBody = JsonSerializer.Serialize(
            new
            {
                name = "bad\u0001name",
                kind = "npm",
                mode = "mirror_base",
                baseUrl = "https://registry.npmmirror.com",
            });
        string[] invalidUpsertBodies =
        [
            "{\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"mode\":\"mirror_base\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"mode\":\"socks\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"kind\":\"pypi\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://user:pass@registry.npmmirror.com\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"javascript:alert(1)\"}",
            "{\"name\":\"A\",\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\",\"extra\":true}",
            "{\"name\":\"   \",\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\"}",
            longNameBody,
            controlNameBody,
        ];
        foreach (string body in invalidUpsertBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkSourceUpsertPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // network/sources/delete 合法删除。
        foreach (string validId in new[] { "custom_1", "custom-2" })
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkSourceDeletePath,
                Utf8($"{{\"id\":\"{validId}\"}}"),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
            Assert.Equal("DeleteNetworkSourceAsync", handler.Calls.Last().Name);
            Assert.Equal(validId, handler.LastDeletedNetworkSourceId);
            Assert.Equal(validId, handler.Calls.Last().Argument);
        }

        // network/sources/delete 非法输入：空 id、含 / 或 .. 的 id、缺失 id、类型错误与未知字段。
        string[] invalidDeleteBodies =
        [
            "{\"id\":\"\"}",
            "{\"id\":\"a/b\"}",
            "{\"id\":\"../a\"}",
            "{\"id\":\"a..b\"}",
            "{}",
            "{\"id\":null}",
            "{\"id\":123}",
            "{\"id\":\"custom_1\",\"extra\":true}",
        ];
        foreach (string body in invalidDeleteBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.NetworkSourceDeletePath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }
    }

    [Fact]
    public async Task Router_AutomationRoutes_ValidAndInvalidInputs()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        // GET 自动化状态：返回 camelCase 字段。
        PortalHostBridgeResult stateResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.AutomationStatePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, stateResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, stateResult.Code);
        using (JsonDocument stateDoc = ParseSerialized(stateResult))
        {
            JsonElement data = stateDoc.RootElement.GetProperty("data");
            Assert.True(data.TryGetProperty("relayPhase", out _));
            Assert.True(data.TryGetProperty("allowedCapabilities", out _));
            Assert.False(data.TryGetProperty("RelayPhase", out _));
            Assert.False(data.TryGetProperty("AllowedCapabilities", out _));
        }

        // POST 自动化策略：支持仅 relayEnabled、仅 surfacePreference 或两者同时修改。
        string[] validPolicyBodies =
        [
            "{\"relayEnabled\":true}",
            "{\"surfacePreference\":\"foreground\"}",
            "{\"surfacePreference\":\"background_preferred\"}",
            "{\"relayEnabled\":false,\"surfacePreference\":\"background_preferred\"}",
        ];
        foreach (string body in validPolicyBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.AutomationPolicyPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
        }

        // POST 自动化策略：拒绝空体、非法枚举、错误类型、未知字段与重复字段。
        string[] invalidPolicyBodies =
        [
            "{}",
            "{\"surfacePreference\":\"hidden\"}",
            "{\"relayEnabled\":\"true\"}",
            "{\"relayEnabled\":true,\"extra\":1}",
            "{\"relayEnabled\":true,\"relayEnabled\":false}",
        ];
        foreach (string body in invalidPolicyBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.AutomationPolicyPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // POST 自动化权限申请：5 项白名单权限均命中处理器。
        string[] allowedPermissions = ["accessibility", "overlay", "shizuku", "local_network", "notifications"];
        foreach (string permission in allowedPermissions)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.AutomationRequestPermissionPath,
                Utf8($"{{\"permission\":\"{permission}\"}}"),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
        }

        // POST 自动化权限申请：拒绝空串、未知权限、空体、非字符串值与未知字段。
        string[] invalidPermissionBodies =
        [
            "{}",
            "{\"permission\":\"\"}",
            "{\"permission\":\"camera\"}",
            "{\"permission\":\"root\"}",
            "{\"permission\":123}",
            "{\"permission\":\"accessibility\",\"extra\":true}",
            "{\"permission\":\"accessibility\",\"permission\":\"overlay\"}",
        ];
        foreach (string body in invalidPermissionBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.AutomationRequestPermissionPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }
    }

    [Fact]
    public async Task Router_RemoteRoutes_ValidAndInvalidInputs()
    {
        FakeHostBridgeHandler handler = new();
        CancellationToken ct = CancellationToken.None;

        // GET 远程状态：返回 publicKeyLine 为 null（不暴露私钥字段）与 hosts 列表。
        PortalHostBridgeResult stateResult = await PortalHostBridgeRouter.DispatchAsync(
            "GET",
            PortalHostBridgeRouter.RemoteStatePath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, stateResult.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, stateResult.Code);
        using (JsonDocument stateDoc = ParseSerialized(stateResult))
        {
            JsonElement root = stateDoc.RootElement;
            JsonElement data = root.GetProperty("data");
            Assert.True(!data.TryGetProperty("publicKeyLine", out JsonElement publicKeyLine)
                || publicKeyLine.ValueKind == JsonValueKind.Null);
            Assert.Equal("SHA256:fake-preview", data.GetProperty("keyFingerprint").GetString());
            Assert.True(data.TryGetProperty("hosts", out JsonElement hosts));
            Assert.Equal(JsonValueKind.Array, hosts.ValueKind);
            Assert.False(data.TryGetProperty("privateKey", out _));
            Assert.False(data.TryGetProperty("PrivateKey", out _));
            Assert.False(root.TryGetProperty("privateKey", out _));
            Assert.False(root.TryGetProperty("PrivateKey", out _));
        }

        const string remoteBase = "\"host\":\"example.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765";
        string[] validUpsertBodies =
        [
            $"{{\"label\":\"Home\",{remoteBase}}}",
            $"{{\"id\":null,\"label\":\"Home\",{remoteBase}}}",
            "{\"id\":\"host-1\",\"host\":\"example.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"id\":\"host-1\",\"label\":\"Home\",\"host\":\"example.com\",\"port\":1,\"user\":\"demo\",\"dshPort\":1}",
            "{\"id\":\"host-1\",\"label\":\"Home\",\"host\":\"example.com\",\"port\":65535,\"user\":\"demo\",\"dshPort\":65535}",
        ];
        foreach (string body in validUpsertBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RemoteHostUpsertPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(200, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, result.Code);
            Assert.Equal(before + 1, handler.Calls.Count);
        }

        // 缺失必填字段、越界端口、非整型端口、含空白主机/用户、控制字符标签、超长主机、未知与重复字段均拒绝。
        string oversizedHost = new('a', 254);
        string[] invalidUpsertBodies =
        [
            "{\"port\":22,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":22,\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":22,\"user\":\"demo\"}",
            "{\"host\":\"example.com\",\"port\":0,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":65536,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":\"22\",\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":22.5,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"exa mple.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}",
            "{\"host\":\"example.com\",\"port\":22,\"user\":\"de mo\",\"dshPort\":8765}",
            "{\"label\":\"bad\\u0001label\",\"host\":\"example.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}",
            $"{{\"host\":\"{oversizedHost}\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}}",
            "{\"host\":\"example.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765,\"extra\":true}",
            "{\"host\":\"example.com\",\"host\":\"example.org\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}",
        ];
        foreach (string body in invalidUpsertBodies)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                PortalHostBridgeRouter.RemoteHostUpsertPath,
                Utf8(body),
                handler,
                ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
            Assert.Equal(before, handler.Calls.Count);
        }

        // 删除与连接：合法 id 成功命中处理器，空体、空串、路径穿越与未知字段被拒绝。
        string[] hostIdPaths =
        [
            PortalHostBridgeRouter.RemoteHostDeletePath,
            PortalHostBridgeRouter.RemoteConnectPath,
        ];
        foreach (string path in hostIdPaths)
        {
            int before = handler.Calls.Count;
            PortalHostBridgeResult valid = await PortalHostBridgeRouter.DispatchAsync(
                "POST",
                path,
                Utf8("{\"id\":\"host-1\"}"),
                handler,
                ct);
            Assert.Equal(200, valid.StatusCode);
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, valid.Code);
            Assert.Equal(before + 1, handler.Calls.Count);

            string[] invalidBodies =
            [
                "{}",
                "{\"id\":\"\"}",
                "{\"id\":\"../x\"}",
                "{\"id\":\"host-1\",\"extra\":true}",
            ];
            foreach (string body in invalidBodies)
            {
                int beforeInvalid = handler.Calls.Count;
                PortalHostBridgeResult result = await PortalHostBridgeRouter.DispatchAsync(
                    "POST",
                    path,
                    Utf8(body),
                    handler,
                    ct);
                Assert.Equal(400, result.StatusCode);
                Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, result.Code);
                Assert.Equal(beforeInvalid, handler.Calls.Count);
            }
        }

        // 断开连接：支持空体与 {}，拒绝非空字段。
        int beforeDisconnect = handler.Calls.Count;
        PortalHostBridgeResult emptyDisconnect = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.RemoteDisconnectPath,
            ReadOnlyMemory<byte>.Empty,
            handler,
            ct);
        Assert.Equal(200, emptyDisconnect.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, emptyDisconnect.Code);
        Assert.Equal(beforeDisconnect + 1, handler.Calls.Count);

        PortalHostBridgeResult emptyObjectDisconnect = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.RemoteDisconnectPath,
            Utf8("{}"),
            handler,
            ct);
        Assert.Equal(200, emptyObjectDisconnect.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, emptyObjectDisconnect.Code);
        Assert.Equal(beforeDisconnect + 2, handler.Calls.Count);

        int beforeInvalidDisconnect = handler.Calls.Count;
        PortalHostBridgeResult invalidDisconnect = await PortalHostBridgeRouter.DispatchAsync(
            "POST",
            PortalHostBridgeRouter.RemoteDisconnectPath,
            Utf8("{\"id\":\"host-1\"}"),
            handler,
            ct);
        Assert.Equal(400, invalidDisconnect.StatusCode);
        Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, invalidDisconnect.Code);
        Assert.Equal(beforeInvalidDisconnect, handler.Calls.Count);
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

    [Fact]
    public async Task Proxy_HostBridge_AllTwentyNewEndpoints_EndToEnd_HeadersZeroUpstreamAndZeroCredentialLeak()
    {
        FakeHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(
            token: "dsh-launch-secret-999",
            restricted: true,
            hostBridge: handler);
        string portalCookie = await harness.AuthenticateAsync();
        Assert.NotEmpty(portalCookie);

        // 显式覆盖全部 20 条新路由（5 条 GET + 15 条 POST），每条均使用真实合法 JSON。
        (HttpMethod Method, string Path, string? Body)[] requests =
        [
            (HttpMethod.Get, PortalHostBridgeRouter.AutomationStatePath, null),
            (HttpMethod.Post, PortalHostBridgeRouter.AutomationPolicyPath, "{\"relayEnabled\":true}"),
            (HttpMethod.Post, PortalHostBridgeRouter.AutomationRequestPermissionPath, "{\"permission\":\"accessibility\"}"),
            (HttpMethod.Get, PortalHostBridgeRouter.RemoteStatePath, null),
            (HttpMethod.Post, PortalHostBridgeRouter.RemoteHostUpsertPath,
                "{\"id\":\"host-1\",\"label\":\"Home\",\"host\":\"example.com\",\"port\":22,\"user\":\"demo\",\"dshPort\":8765}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RemoteHostDeletePath, "{\"id\":\"host-1\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RemoteConnectPath, "{\"id\":\"host-1\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RemoteDisconnectPath, "{}"),
            (HttpMethod.Get, PortalHostBridgeRouter.NetworkStatePath, null),
            (HttpMethod.Get, PortalHostBridgeRouter.RuntimeInfoPath, null),
            (HttpMethod.Get, PortalHostBridgeRouter.RuntimeLogsPath, null),
            (HttpMethod.Post, PortalHostBridgeRouter.NetworkConfigPath, "{\"autoProbe\":false}"),
            (HttpMethod.Post, PortalHostBridgeRouter.NetworkProbePath, "{}"),
            (HttpMethod.Post, PortalHostBridgeRouter.NetworkSourceUpsertPath,
                "{\"name\":\"镜像A\",\"kind\":\"npm\",\"mode\":\"mirror_base\",\"baseUrl\":\"https://registry.npmmirror.com\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.NetworkSourceDeletePath, "{\"id\":\"custom_1\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RuntimeChannelPath, "{\"channel\":\"preview\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RuntimeCheckUpdatePath, "{\"channel\":\"stable\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RuntimeApplyUpdatePath, "{\"kind\":\"layers\"}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RuntimeRestartPath, "{}"),
            (HttpMethod.Post, PortalHostBridgeRouter.RuntimeStopPath, "{}"),
        ];
        Assert.Equal(20, requests.Length);

        int getCount = 0;
        int postCount = 0;
        foreach ((HttpMethod method, string path, string? body) in requests)
        {
            if (method == HttpMethod.Get)
            {
                getCount++;
            }
            else
            {
                Assert.Equal(HttpMethod.Post, method);
                postCount++;
            }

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
            Assert.DoesNotContain("PRIVATE KEY", responseText, StringComparison.Ordinal);
        }

        Assert.Equal(5, getCount);
        Assert.Equal(15, postCount);
        Assert.Equal(20, handler.Calls.Count);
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

    [Fact]
    public async Task HostBridge_UnregisteredPayloadOrSerializerFailure_Returns500JsonInsteadOfZeroByteClose()
    {
        UnregisteredPayloadHostBridgeHandler handler = new();
        await using ProxyHarness harness = new(restricted: true, hostBridge: handler);
        string portalCookie = await harness.AuthenticateAsync();
        Assert.NotEmpty(portalCookie);

        using HttpRequestMessage request = harness.CreateAuthorizedRequest(
            HttpMethod.Get,
            PortalHostBridgeRouter.StatePath,
            includeOrigin: false);

        HttpResponseMessage response;
        try
        {
            response = await harness.Client.SendAsync(request);
        }
        catch (HttpRequestException exception)
        {
            Assert.Fail($"序列化失败时代理不应零字节断连或抛出 HttpRequestException：{exception.Message}");
            throw;
        }

        using (response)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.True(
                response.Content.Headers.ContentLength > 0,
                "序列化失败后的 500 响应必须包含非空 JSON 正文，禁止零字节关闭连接。");
            AssertHeaderContains(response, "Cache-Control", "no-store");

            string responseText = await response.Content.ReadAsStringAsync();
            using JsonDocument document = JsonDocument.Parse(responseText);
            JsonElement root = document.RootElement;
            Assert.Equal(500, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR, root.GetProperty("code").GetString());
            Assert.False(root.TryGetProperty("StatusCode", out _));
        }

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
