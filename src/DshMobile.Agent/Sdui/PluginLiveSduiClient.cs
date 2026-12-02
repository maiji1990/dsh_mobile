using System.Text.Json;
using DshMobile.Agent.Domain;

namespace DshMobile.Agent.Sdui;

/// <summary>
/// Live SDUI 的 Host 侧 RPC 客户端（ADR-0047 切片 3.4）：
/// 只经受控的 <see cref="IPluginExtensionGateway"/> 调用 <c>&lt;namespace&gt;/render</c> 与
/// <c>&lt;namespace&gt;/dispatch</c>，在调用前后强制执行发现、路由、信封与文档校验，
/// 并叠加 8 秒 / 15 秒硬超时。请求与响应原文、令牌和载荷都不进入日志。
/// </summary>
public sealed class PluginLiveSduiClient
{
    private readonly IPluginExtensionGateway _gateway;

    /// <summary>创建客户端；网关为空时立即拒绝，避免运行期静默失效。</summary>
    public PluginLiveSduiClient(IPluginExtensionGateway gateway)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        _gateway = gateway;
    }

    /// <summary>
    /// 请求一屏 Live SDUI 文档。发现声明、路由、网关结果、反序列化与响应文档任一环节不合法
    /// 都 fail-closed，返回稳定的 Live 诊断键。
    /// </summary>
    /// <param name="discovery">当前包的 Live 发现声明。</param>
    /// <param name="request">按路由组织的 render 请求。</param>
    /// <param name="ct">外部取消令牌；外部取消按 <see cref="OperationCanceledException"/> 原样透传。</param>
    public async Task<Outcome<LiveSduiScreenResponse>> RenderAsync(
        SduiLiveDiscoveryDescriptor discovery,
        LiveSduiRenderRequest request,
        CancellationToken ct = default)
    {
        if (!PluginSduiValidator.ValidateLiveDiscovery(discovery).IsValid ||
            !PluginSduiValidator.ValidateLiveRoute(request.Route).IsValid)
        {
            return InvalidDocument<LiveSduiScreenResponse>();
        }

        var arguments = JsonSerializer.SerializeToElement(
            request,
            PluginSduiJsonContext.Default.LiveSduiRenderRequest);
        var endpoint = string.Concat(discovery.Namespace, "/render");

        Outcome<JsonElement> outcome;
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(LiveSduiDiagnostics.RenderTimeoutSec));
            try
            {
                outcome = await _gateway
                    .InvokePluginRpcAsync(endpoint, arguments, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 只有内部硬超时才算 LiveTimeout；外部取消继续向上传播，保持调用方语义。
                return Timeout<LiveSduiScreenResponse>();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 传输异常不把原始异常文本透给 UI，只保留稳定诊断键。
                return RenderFailed<LiveSduiScreenResponse>(DshFailureCode.Unavailable);
            }
        }

        if (!outcome.IsOk)
        {
            return MapGatewayFailure(outcome.Error);
        }

        if (outcome.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return InvalidDocument<LiveSduiScreenResponse>();
        }

        LiveSduiScreenResponse? screen;
        try
        {
            screen = JsonSerializer.Deserialize(
                outcome.Value,
                PluginSduiJsonContext.Default.LiveSduiScreenResponse);
        }
        catch (JsonException)
        {
            return InvalidDocument<LiveSduiScreenResponse>();
        }

        if (screen is null ||
            !PluginSduiValidator.ValidateLiveScreen(screen, request.Package).IsValid)
        {
            return InvalidDocument<LiveSduiScreenResponse>();
        }

        return Outcome<LiveSduiScreenResponse>.Ok(screen);
    }

    /// <summary>
    /// 派发一个用户显式触发的 Live 动作。动作 ID 为空、路由/发现不合法或响应未通过校验时
    /// fail-closed；冲突统一映射为 <see cref="LiveSduiDiagnostics.LiveDispatchConflict"/>，
    /// 由上层丢弃本次写结果并重新 <c>render</c> 同步，绝不自动重放。
    /// </summary>
    /// <param name="discovery">当前包的 Live 发现声明。</param>
    /// <param name="request">用户动作派发请求。</param>
    /// <param name="ct">外部取消令牌；外部取消按 <see cref="OperationCanceledException"/> 原样透传。</param>
    public async Task<Outcome<LiveSduiDispatchResponse>> DispatchAsync(
        SduiLiveDiscoveryDescriptor discovery,
        LiveSduiDispatchRequest request,
        CancellationToken ct = default)
    {
        if (!PluginSduiValidator.ValidateLiveDiscovery(discovery).IsValid ||
            !PluginSduiValidator.ValidateLiveRoute(request.Route).IsValid ||
            string.IsNullOrWhiteSpace(request.ActionId))
        {
            return InvalidDocument<LiveSduiDispatchResponse>();
        }

        var arguments = JsonSerializer.SerializeToElement(
            request,
            PluginSduiJsonContext.Default.LiveSduiDispatchRequest);
        var endpoint = string.Concat(discovery.Namespace, "/dispatch");

        Outcome<JsonElement> outcome;
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(LiveSduiDiagnostics.DispatchTimeoutSec));
            try
            {
                outcome = await _gateway
                    .InvokePluginRpcAsync(endpoint, arguments, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Timeout<LiveSduiDispatchResponse>();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return RenderFailed<LiveSduiDispatchResponse>(DshFailureCode.Unavailable);
            }
        }

        if (!outcome.IsOk)
        {
            var failure = outcome.Error;
            if (IsTimeoutFailure(failure))
            {
                return Timeout<LiveSduiDispatchResponse>();
            }
            if (IsConflictFailure(failure))
            {
                return Conflict<LiveSduiDispatchResponse>();
            }

            return RenderFailed<LiveSduiDispatchResponse>(
                failure?.Code ?? DshFailureCode.Unavailable,
                failure?.Retryable ?? false);
        }

        if (outcome.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return InvalidDocument<LiveSduiDispatchResponse>();
        }

        LiveSduiDispatchResponse? response;
        try
        {
            response = JsonSerializer.Deserialize(
                outcome.Value,
                PluginSduiJsonContext.Default.LiveSduiDispatchResponse);
        }
        catch (JsonException)
        {
            return InvalidDocument<LiveSduiDispatchResponse>();
        }

        if (response is null ||
            !PluginSduiValidator.ValidateLiveDispatchResponse(response, request.Package).IsValid)
        {
            return InvalidDocument<LiveSduiDispatchResponse>();
        }

        // 插件以合法信封报告冲突时同样丢弃结果，只暴露稳定诊断，避免上层误用旧令牌。
        if (string.Equals(response.Outcome, LiveSduiOutcomes.Conflict, StringComparison.Ordinal))
        {
            return Conflict<LiveSduiDispatchResponse>();
        }

        return Outcome<LiveSduiDispatchResponse>.Ok(response);
    }

    /// <summary>把 render 的网关失败稳定映射为超时或非超时渲染失败。</summary>
    private static Outcome<LiveSduiScreenResponse> MapGatewayFailure(DshFailure? failure)
    {
        if (IsTimeoutFailure(failure))
        {
            return Timeout<LiveSduiScreenResponse>();
        }

        return RenderFailed<LiveSduiScreenResponse>(
            failure?.Code ?? DshFailureCode.Unavailable,
            failure?.Retryable ?? false);
    }

    /// <summary>失败码或诊断键任一指向超时，都归一为 LiveTimeout，避免两条超时路径漂移。</summary>
    private static bool IsTimeoutFailure(DshFailure? failure) =>
        failure is not null &&
        (failure.Code == DshFailureCode.Timeout ||
         string.Equals(failure.DiagnosticKey, LiveSduiDiagnostics.LiveTimeout, StringComparison.Ordinal));

    /// <summary>
    /// 只识别稳定冲突诊断与陈旧请求/设置冲突码，不把普通失败误判为令牌冲突。
    /// </summary>
    private static bool IsConflictFailure(DshFailure? failure) =>
        failure is not null &&
        (string.Equals(failure.DiagnosticKey, LiveSduiDiagnostics.LiveDispatchConflict, StringComparison.Ordinal) ||
         failure.Code is DshFailureCode.StaleRequest or DshFailureCode.SettingsConflict);

    private static Outcome<T> InvalidDocument<T>() =>
        Outcome<T>.Fail(DshFailureCode.InvalidState, LiveSduiDiagnostics.LiveInvalidDocument);

    private static Outcome<T> Timeout<T>() =>
        Outcome<T>.Fail(DshFailureCode.Timeout, LiveSduiDiagnostics.LiveTimeout, retryable: true);

    private static Outcome<T> Conflict<T>() =>
        Outcome<T>.Fail(DshFailureCode.StaleRequest, LiveSduiDiagnostics.LiveDispatchConflict);

    private static Outcome<T> RenderFailed<T>(DshFailureCode code, bool retryable = false) =>
        Outcome<T>.Fail(code, LiveSduiDiagnostics.LiveRenderFailed, retryable);
}
