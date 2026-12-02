using System.Text.Json;
using System.Text.Json.Serialization;

namespace DshMobile.Agent.Sdui;

/// <summary>
/// Live SDUI 的 <c>render</c> 请求：按路由请求一屏完整文档。
/// 请求只携带协议字段，不包含任何可执行脚本或布局指令。
/// </summary>
/// <param name="Package">目标插件 npm 包名（wire 字段为 <c>packageName</c>，避开 ESM 保留字 <c>package</c>）。</param>
/// <param name="Route">目标路由，必须以 <c>/</c> 开头。</param>
/// <param name="Params">可选的只读路由参数。</param>
/// <param name="Locale">可选的界面语言提示。</param>
public sealed record LiveSduiRenderRequest(
    [property: JsonPropertyName("packageName")] string Package,
    string Route,
    IReadOnlyDictionary<string, JsonElement>? Params = null,
    string? Locale = null);

/// <summary>
/// Live SDUI 的 <c>render</c> 响应：一屏可独立校验的 SDUI v1 文档及其并发令牌。
/// </summary>
/// <param name="ProtocolVersion">Live 协议版本，当前只接受 1。</param>
/// <param name="Route">本屏对应的路由。</param>
/// <param name="Title">本屏标题。</param>
/// <param name="StateToken">下一次 <c>dispatch</c> 必须回传的不透明并发令牌。</param>
/// <param name="Document">完整 SDUI v1 文档。</param>
public sealed record LiveSduiScreenResponse(
    int ProtocolVersion,
    string Route,
    string Title,
    string StateToken,
    PluginSduiDocument Document);

/// <summary>
/// Live SDUI 的 <c>dispatch</c> 请求：提交一个用户显式触发的 <c>live_dispatch</c> 动作。
/// </summary>
/// <param name="Package">目标插件 npm 包名（wire 字段为 <c>packageName</c>，避开 ESM 保留字 <c>package</c>）。</param>
/// <param name="Route">动作发生时所在路由。</param>
/// <param name="ActionId">当前文档声明的动作 ID。</param>
/// <param name="StateToken">当前屏幕的并发令牌；缺失或过期会产生冲突诊断。</param>
/// <param name="Payload">动作载荷；敏感字段只允许留在内存中。</param>
public sealed record LiveSduiDispatchRequest(
    [property: JsonPropertyName("packageName")] string Package,
    string Route,
    string ActionId,
    string? StateToken = null,
    JsonElement? Payload = null);

/// <summary>
/// Live SDUI 的导航效果：由插件决定替换、入栈、出栈或保持当前页。
/// </summary>
/// <param name="Kind">效果类型，取值见 <see cref="LiveSduiEffectKinds"/>。</param>
/// <param name="Route">目标路由；<c>push</c> 必填，其它效果按协议可选。</param>
/// <param name="Params">目标路由的可选只读参数。</param>
/// <param name="Screen">可选的下一屏完整响应；缺省时由 Host 对目标路由调用 <c>render</c>。</param>
public sealed record LiveSduiEffect(
    string Kind,
    string? Route = null,
    IReadOnlyDictionary<string, JsonElement>? Params = null,
    LiveSduiScreenResponse? Screen = null);

/// <summary>
/// Live SDUI 的 <c>dispatch</c> 响应：动作结果、字段级错误与可选的导航效果。
/// </summary>
/// <param name="Outcome">动作结果，取值见 <see cref="LiveSduiOutcomes"/>。</param>
/// <param name="Message">可选的短文本结果说明；不得回显敏感输入。</param>
/// <param name="FieldErrors">字段级错误，键必须属于当前表单声明的字段。</param>
/// <param name="Effect">可选的导航效果；缺省按 <c>noop</c> 处理。</param>
public sealed record LiveSduiDispatchResponse(
    string Outcome,
    string? Message = null,
    IReadOnlyDictionary<string, string>? FieldErrors = null,
    LiveSduiEffect? Effect = null);

/// <summary>Live SDUI 的 <c>dispatch</c> 结果白名单。</summary>
public static class LiveSduiOutcomes
{
    public const string Ok = "ok";
    public const string ValidationError = "validation_error";
    public const string Conflict = "conflict";
    public const string Error = "error";
}

/// <summary>Live SDUI 的 <c>effect.kind</c> 五项枚举。</summary>
public static class LiveSduiEffectKinds
{
    public const string Replace = "replace";
    public const string Push = "push";
    public const string Pop = "pop";
    public const string PopAndRefresh = "pop_and_refresh";
    public const string Noop = "noop";
}

/// <summary>
/// Live SDUI 的稳定诊断键与协议硬上限。UI、日志与测试都不得临时造同义键。
/// </summary>
public static class LiveSduiDiagnostics
{
    /// <summary>Live 协议版本，当前只接受 1。</summary>
    public const int ProtocolVersion = 1;

    /// <summary>内存路由栈最大深度（含当前页）。</summary>
    public const int MaxRouteStackDepth = 5;

    /// <summary>路由最大长度（含前导 <c>/</c>）。</summary>
    public const int MaxRouteLength = 128;

    /// <summary>并发令牌最大长度。</summary>
    public const int MaxStateTokenLength = 128;

    /// <summary>单个 <c>inline.data</c> 序列化后的最大 UTF-8 字节数。</summary>
    public const int MaxInlineDataBytes = 128 * 1024;

    /// <summary><c>render</c> 硬超时（秒）。</summary>
    public const int RenderTimeoutSec = 8;

    /// <summary><c>dispatch</c> 硬超时（秒）。</summary>
    public const int DispatchTimeoutSec = 15;

    /// <summary><c>render</c> 非超时失败。</summary>
    public const string LiveRenderFailed = "plugin_sdui.live_render_failed";

    /// <summary><c>render</c> / <c>dispatch</c> 超时。</summary>
    public const string LiveTimeout = "plugin_sdui.live_timeout";

    /// <summary>Live 文档或响应结构非法。</summary>
    public const string LiveInvalidDocument = "plugin_sdui.live_invalid_document";

    /// <summary><c>stateToken</c> 缺失、过期或不匹配。</summary>
    public const string LiveDispatchConflict = "plugin_sdui.live_dispatch_conflict";

    /// <summary>路由栈超过最大深度。</summary>
    public const string LiveStackLimit = "plugin_sdui.live_stack_limit";
}
