#region

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

#endregion

namespace DshMobile.Runtime.Hosting;

/// <summary>
///     宿主桥接稳定错误码（ADR-0054）。页面层只根据这些稳定码做降级与提示，绝不解析异常文本或堆栈。
/// </summary>
public static class PortalHostBridgeCodes
{
    public const string HOST_BRIDGE_OK = "HOST_BRIDGE_OK";
    public const string HOST_BRIDGE_INVALID_FIELD = "HOST_BRIDGE_INVALID_FIELD";
    public const string HOST_BRIDGE_UNKNOWN_TARGET = "HOST_BRIDGE_UNKNOWN_TARGET";
    public const string HOST_BRIDGE_INVALID_PATH = "HOST_BRIDGE_INVALID_PATH";
    public const string HOST_BRIDGE_BODY_TOO_LARGE = "HOST_BRIDGE_BODY_TOO_LARGE";
    public const string HOST_BRIDGE_METHOD_NOT_ALLOWED = "HOST_BRIDGE_METHOD_NOT_ALLOWED";
    public const string HOST_BRIDGE_NOT_FOUND = "HOST_BRIDGE_NOT_FOUND";
    public const string HOST_BRIDGE_INVALID_JSON = "HOST_BRIDGE_INVALID_JSON";
    public const string HOST_BRIDGE_UNAVAILABLE = "HOST_BRIDGE_UNAVAILABLE";
    public const string HOST_BRIDGE_INTERNAL_ERROR = "HOST_BRIDGE_INTERNAL_ERROR";

    // 以下驼峰别名与上面的稳定错误码逐一对应，便于调用方按既有 PascalCase 常量风格引用。
    public const string Ok = HOST_BRIDGE_OK;
    public const string InvalidField = HOST_BRIDGE_INVALID_FIELD;
    public const string UnknownTarget = HOST_BRIDGE_UNKNOWN_TARGET;
    public const string InvalidPath = HOST_BRIDGE_INVALID_PATH;
    public const string BodyTooLarge = HOST_BRIDGE_BODY_TOO_LARGE;
    public const string MethodNotAllowed = HOST_BRIDGE_METHOD_NOT_ALLOWED;
    public const string NotFound = HOST_BRIDGE_NOT_FOUND;
    public const string InvalidJson = HOST_BRIDGE_INVALID_JSON;
    public const string Unavailable = HOST_BRIDGE_UNAVAILABLE;
    public const string InternalError = HOST_BRIDGE_INTERNAL_ERROR;
}

/// <summary>
///     工作区脱敏摘要：只包含页面展示所需的项目名、文件数与 Git 变更计数，不包含任何绝对路径或文件内容。
/// </summary>
public sealed record PortalWorkspaceSummary
(
    [property: JsonPropertyName("projectName")]
    string ProjectName,
    [property: JsonPropertyName("fileCount")]
    int FileCount,
    [property: JsonPropertyName("gitChangedCount")]
    int GitChangedCount,
    [property: JsonPropertyName("isGitRepo")]
    bool IsGitRepo
)
{
    /// <summary>工作区尚未就绪或不可读取时使用的空摘要。</summary>
    public static PortalWorkspaceSummary Empty { get; } = new(string.Empty, 0, 0, false);
}

/// <summary>只读命令沙箱探测结果：对应 <c>code</c>、bubblewrap 与 landlock 的稳定分类结果。</summary>
public sealed record PortalSandboxProbeResult
(
    [property: JsonPropertyName("code")]
    string Code,
    [property: JsonPropertyName("bubblewrap")]
    string Bubblewrap,
    [property: JsonPropertyName("landlock")]
    string Landlock
);

/// <summary>
///     宿主脱敏状态快照：供「应用与手机」设置页读取当前偏好、环境摘要与工作区概况；
///     不包含启动令牌、Cookie、SSH 私钥或主机指纹等敏感信息。
///     安全区字段 <see cref="SafeAreaTopCssPx" /> 与 <see cref="SafeAreaBottomCssPx" /> 为 CSS px 整数且默认 0，
///     未提供时保持向后兼容。
/// </summary>
public sealed record PortalHostBridgeSnapshot
(
    [property: JsonPropertyName("appVersion")]
    string AppVersion,
    [property: JsonPropertyName("dshState")]
    string DshState,
    [property: JsonPropertyName("dshVersion")]
    string? DshVersion,
    [property: JsonPropertyName("themeMode")]
    string ThemeMode,
    [property: JsonPropertyName("eagerWarmup")]
    bool EagerWarmup,
    [property: JsonPropertyName("webTouch")]
    bool WebTouch,
    [property: JsonPropertyName("terminalHighlight")]
    bool TerminalHighlight,
    [property: JsonPropertyName("sandboxCode")]
    string SandboxCode,
    [property: JsonPropertyName("sandboxBubblewrap")]
    string SandboxBubblewrap,
    [property: JsonPropertyName("sandboxLandlock")]
    string SandboxLandlock,
    [property: JsonPropertyName("workspace")]
    PortalWorkspaceSummary Workspace,
    [property: JsonPropertyName("safeAreaTopCssPx")]
    int SafeAreaTopCssPx = 0,
    [property: JsonPropertyName("safeAreaBottomCssPx")]
    int SafeAreaBottomCssPx = 0
);

/// <summary>
///     普通偏好补丁：四个字段均可省略；显式出现的字段必须通过类型与取值白名单校验。
/// </summary>
public sealed record PortalHostBridgePrefsPatch
(
    [property: JsonPropertyName("themeMode")]
    string? ThemeMode = null,
    [property: JsonPropertyName("eagerWarmup")]
    bool? EagerWarmup = null,
    [property: JsonPropertyName("webTouch")]
    bool? WebTouch = null,
    [property: JsonPropertyName("terminalHighlight")]
    bool? TerminalHighlight = null
)
{
    /// <summary>补丁是否未携带任何有效字段；全空补丁必须被拒绝。</summary>
    public bool IsEmpty()
    {
        return ThemeMode is null && EagerWarmup is null && WebTouch is null && TerminalHighlight is null;
    }
}

/// <summary>
///     运行与更新状态快照：供设置页「运行与更新」模块展示应用与运行层版本、通道、占用状态与可用更新信息；
///     不包含任何启动令牌或敏感凭据。
/// </summary>
public sealed record PortalRuntimeInfo
(
    [property: JsonPropertyName("appVersion")]
    string AppVersion,
    [property: JsonPropertyName("dshState")]
    string DshState,
    [property: JsonPropertyName("dshVersion")]
    string? DshVersion,
    [property: JsonPropertyName("runtimeVersion")]
    string? RuntimeVersion,
    [property: JsonPropertyName("channel")]
    string Channel,
    [property: JsonPropertyName("autoCheckUpdates")]
    bool AutoCheckUpdates,
    [property: JsonPropertyName("hostOwnsProcesses")]
    bool HostOwnsProcesses,
    [property: JsonPropertyName("isBusy")]
    bool IsBusy,
    [property: JsonPropertyName("currentOperation")]
    string? CurrentOperation,
    [property: JsonPropertyName("hasUpdate")]
    bool HasUpdate,
    [property: JsonPropertyName("updateTarget")]
    string? UpdateTarget,
    [property: JsonPropertyName("updateSummary")]
    string? UpdateSummary,
    [property: JsonPropertyName("lastErrorCode")]
    string? LastErrorCode,
    [property: JsonPropertyName("runtimeInstalled")]
    bool RuntimeInstalled,
    [property: JsonPropertyName("linkShimOk")]
    bool LinkShimOk,
    [property: JsonPropertyName("freeBytes")]
    long? FreeBytes
);

/// <summary>运行层日志读取结果：只包含脱敏后的日志行与是否发生截断的标记。</summary>
public sealed record PortalRuntimeLogsResult
(
    [property: JsonPropertyName("lines")]
    IReadOnlyList<string> Lines,
    [property: JsonPropertyName("truncated")]
    bool Truncated
);

/// <summary>运行与更新通道补丁：两个字段均可省略；全空补丁必须被拒绝。</summary>
public sealed record PortalRuntimeChannelPatch
(
    [property: JsonPropertyName("channel")]
    string? Channel = null,
    [property: JsonPropertyName("autoCheckUpdates")]
    bool? AutoCheckUpdates = null
)
{
    /// <summary>补丁是否未携带任何有效字段；全空补丁必须被拒绝。</summary>
    public bool IsEmpty()
    {
        return Channel is null && AutoCheckUpdates is null;
    }
}

/// <summary>检查运行层更新请求：可选指定通道，省略时沿用当前通道。</summary>
public sealed record PortalRuntimeCheckUpdateRequest
(
    [property: JsonPropertyName("channel")]
    string? Channel = null
);

/// <summary>应用更新请求：<c>kind</c> 为 <c>null</c>、<c>"layers"</c> 或 <c>"app"</c>。</summary>
public sealed record PortalRuntimeApplyUpdateRequest
(
    [property: JsonPropertyName("kind")]
    string? Kind = null
);

/// <summary>网络源（镜像）描述：包含源标识、地址、启用与固定状态以及最近探测结果。</summary>
public sealed record PortalNetworkSourceDto
(
    [property: JsonPropertyName("id")]
    string Id,
    [property: JsonPropertyName("name")]
    string Name,
    [property: JsonPropertyName("kind")]
    string Kind,
    [property: JsonPropertyName("mode")]
    string Mode,
    [property: JsonPropertyName("baseUrl")]
    string BaseUrl,
    [property: JsonPropertyName("official")]
    bool Official,
    [property: JsonPropertyName("builtIn")]
    bool BuiltIn,
    [property: JsonPropertyName("enabled")]
    bool Enabled,
    [property: JsonPropertyName("pinned")]
    bool Pinned,
    [property: JsonPropertyName("latencyMs")]
    int? LatencyMs,
    [property: JsonPropertyName("reachable")]
    bool Reachable,
    [property: JsonPropertyName("errorCode")]
    string? ErrorCode
);

/// <summary>网络代理配置摘要：只包含是否启用与代理地址，不包含任何代理凭据。</summary>
public sealed record PortalNetworkProxyDto
(
    [property: JsonPropertyName("enabled")]
    bool Enabled,
    [property: JsonPropertyName("url")]
    string? Url
);

/// <summary>网络与镜像状态快照：包含自动探测开关、代理摘要、获胜源与两类源列表。</summary>
public sealed record PortalNetworkStateDto
(
    [property: JsonPropertyName("autoProbe")]
    bool AutoProbe,
    [property: JsonPropertyName("probing")]
    bool Probing,
    [property: JsonPropertyName("proxy")]
    PortalNetworkProxyDto Proxy,
    [property: JsonPropertyName("lastProbeUtc")]
    string? LastProbeUtc,
    [property: JsonPropertyName("userNpmrcPresent")]
    bool UserNpmrcPresent,
    [property: JsonPropertyName("githubWinner")]
    PortalNetworkSourceDto? GithubWinner,
    [property: JsonPropertyName("npmWinner")]
    PortalNetworkSourceDto? NpmWinner,
    [property: JsonPropertyName("github")]
    IReadOnlyList<PortalNetworkSourceDto> Github,
    [property: JsonPropertyName("npm")]
    IReadOnlyList<PortalNetworkSourceDto> Npm
);

/// <summary>
///     网络与镜像配置补丁：所有字段均可省略；<see cref="HasProxyUrl" /> 仅用于区分「未传代理地址」
///     与「显式传 <c>null</c> 清空代理」，不参与 JSON 序列化。
/// </summary>
public sealed record PortalNetworkConfigPatch
(
    [property: JsonPropertyName("autoProbe")]
    bool? AutoProbe = null,
    [property: JsonPropertyName("proxyEnabled")]
    bool? ProxyEnabled = null,
    [property: JsonPropertyName("proxyUrl")]
    string? ProxyUrl = null,
    [property: JsonIgnore]
    bool HasProxyUrl = false,
    [property: JsonPropertyName("pinnedKind")]
    string? PinnedKind = null,
    [property: JsonPropertyName("pinnedId")]
    string? PinnedId = null,
    [property: JsonPropertyName("endpointId")]
    string? EndpointId = null,
    [property: JsonPropertyName("endpointEnabled")]
    bool? EndpointEnabled = null
)
{
    /// <summary>补丁是否未携带任何有效字段；全空补丁必须被拒绝。</summary>
    public bool IsEmpty()
    {
        return AutoProbe is null && ProxyEnabled is null && !HasProxyUrl && ProxyUrl is null && PinnedKind is null &&
               PinnedId is null && EndpointId is null && EndpointEnabled is null;
    }
}

/// <summary>网络源新增或更新请求：<c>id</c> 省略表示新增，提供表示更新既有源。</summary>
public sealed record PortalNetworkSourceUpsertRequest
(
    [property: JsonPropertyName("id")]
    string? Id,
    [property: JsonPropertyName("name")]
    string Name,
    [property: JsonPropertyName("kind")]
    string Kind,
    [property: JsonPropertyName("mode")]
    string Mode,
    [property: JsonPropertyName("baseUrl")]
    string BaseUrl,
    [property: JsonPropertyName("requiresAuthentication")]
    bool RequiresAuthentication,
    [property: JsonPropertyName("enabled")]
    bool Enabled
);

/// <summary>权限与自动化状态快照：包含中继阶段、界面工具注册状态、系统授权状态与允许的能力列表。</summary>
public sealed record PortalAutomationStateDto
(
    [property: JsonPropertyName("relayPhase")]
    string RelayPhase,
    [property: JsonPropertyName("relayRunning")]
    bool RelayRunning,
    [property: JsonPropertyName("channelRunning")]
    bool ChannelRunning,
    [property: JsonPropertyName("degradedReason")]
    string? DegradedReason,
    [property: JsonPropertyName("uiToolsRegistered")]
    bool UiToolsRegistered,
    [property: JsonPropertyName("hostUiToolsLoaded")]
    bool? HostUiToolsLoaded,
    [property: JsonPropertyName("accessibilityState")]
    string AccessibilityState,
    [property: JsonPropertyName("overlayGranted")]
    bool OverlayGranted,
    [property: JsonPropertyName("overlayReadyByA11y")]
    bool OverlayReadyByA11y,
    [property: JsonPropertyName("shizukuState")]
    string ShizukuState,
    [property: JsonPropertyName("shizukuVersion")]
    int ShizukuVersion,
    [property: JsonPropertyName("shizukuUid")]
    int ShizukuUid,
    [property: JsonPropertyName("localNetworkState")]
    string LocalNetworkState,
    [property: JsonPropertyName("surfacePreference")]
    string SurfacePreference,
    [property: JsonPropertyName("allowedCapabilities")]
    IReadOnlyList<string> AllowedCapabilities
);

/// <summary>权限与自动化策略补丁：两个字段均可省略；全空补丁必须被拒绝。</summary>
public sealed record PortalAutomationPolicyPatch
(
    [property: JsonPropertyName("relayEnabled")]
    bool? RelayEnabled = null,
    [property: JsonPropertyName("surfacePreference")]
    string? SurfacePreference = null
)
{
    /// <summary>补丁是否未携带任何有效字段；全空补丁必须被拒绝。</summary>
    public bool IsEmpty()
    {
        return RelayEnabled is null && SurfacePreference is null;
    }
}

/// <summary>远程 SSH 主机描述：只包含主机指纹预览，绝不包含完整指纹或任何私钥材料。</summary>
public sealed record PortalRemoteHostDto
(
    [property: JsonPropertyName("id")]
    string Id,
    [property: JsonPropertyName("label")]
    string Label,
    [property: JsonPropertyName("host")]
    string Host,
    [property: JsonPropertyName("port")]
    int Port,
    [property: JsonPropertyName("user")]
    string User,
    [property: JsonPropertyName("dshPort")]
    int DshPort,
    [property: JsonPropertyName("hasPinnedFingerprint")]
    bool HasPinnedFingerprint,
    [property: JsonPropertyName("pinnedFingerprintPreview")]
    string? PinnedFingerprintPreview
);

/// <summary>远程 SSH 连接状态：不包含启动令牌原文，只给出是否存在启动令牌的布尔标记。</summary>
public sealed record PortalRemoteConnectionDto
(
    [property: JsonPropertyName("state")]
    string State,
    [property: JsonPropertyName("code")]
    string Code,
    [property: JsonPropertyName("message")]
    string? Message,
    [property: JsonPropertyName("hostId")]
    string? HostId,
    [property: JsonPropertyName("label")]
    string? Label,
    [property: JsonPropertyName("localPort")]
    int? LocalPort,
    [property: JsonPropertyName("dshPort")]
    int? DshPort,
    [property: JsonPropertyName("hasLaunchToken")]
    bool HasLaunchToken,
    [property: JsonPropertyName("unknownFingerprint")]
    string? UnknownFingerprint,
    [property: JsonPropertyName("unknownKeyType")]
    string? UnknownKeyType
);

/// <summary>远程 SSH 状态快照：包含本机公钥行、指纹摘要、主机列表与当前连接状态。</summary>
public sealed record PortalRemoteStateDto
(
    [property: JsonPropertyName("publicKeyLine")]
    string? PublicKeyLine,
    [property: JsonPropertyName("keyFingerprint")]
    string? KeyFingerprint,
    [property: JsonPropertyName("hardwareBacked")]
    bool? HardwareBacked,
    [property: JsonPropertyName("selfTestVerified")]
    bool? SelfTestVerified,
    [property: JsonPropertyName("keyError")]
    string? KeyError,
    [property: JsonPropertyName("hosts")]
    IReadOnlyList<PortalRemoteHostDto> Hosts,
    [property: JsonPropertyName("connection")]
    PortalRemoteConnectionDto? Connection
);

/// <summary>远程 SSH 主机新增或更新请求：<c>id</c> 省略表示新增，提供表示更新既有主机。</summary>
public sealed record PortalRemoteHostUpsertRequest
(
    [property: JsonPropertyName("id")]
    string? Id,
    [property: JsonPropertyName("label")]
    string Label,
    [property: JsonPropertyName("host")]
    string Host,
    [property: JsonPropertyName("port")]
    int Port,
    [property: JsonPropertyName("user")]
    string User,
    [property: JsonPropertyName("dshPort")]
    int DshPort
);

/// <summary>打开白名单原生界面成功结果：仅包含页面所需的目标标识。</summary>
public sealed record PortalOpenNativeResult
(
    [property: JsonPropertyName("target")]
    string Target
);

/// <summary>工作区白名单动作成功结果：包含动作名与可选的规范化工作区相对路径。</summary>
public sealed record PortalWorkspaceActionResult
(
    [property: JsonPropertyName("action")]
    string Action,
    [property: JsonPropertyName("relativePath")]
    string? RelativePath = null
);

/// <summary>宿主已触发原生流程的成功结果：包含启动标记、可选相对路径与可选更新类型。</summary>
public sealed record PortalStartedResult
(
    [property: JsonPropertyName("started")]
    bool Started,
    [property: JsonPropertyName("relativePath")]
    string? RelativePath = null,
    [property: JsonPropertyName("kind")]
    string? Kind = null
);

/// <summary>
///     宿主桥接统一结果信封：包含 HTTP 状态码、稳定错误码、可选提示文本与可选数据。
///     序列化时采用 camelCase，并省略值为 <c>null</c> 的 <c>message</c> 与 <c>data</c>。
/// </summary>
public sealed record PortalHostBridgeResult
(
    [property: JsonPropertyName("statusCode")]
    int StatusCode,
    [property: JsonPropertyName("code")]
    string Code,
    [property: JsonPropertyName("message")]
    string? Message = null,
    [property: JsonPropertyName("data")]
    object? Data = null
)
{
    /// <summary>统一响应内容类型：JSON 使用 UTF-8 编码，不允许页面按其他类型嗅探。</summary>
    public const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>构造成功结果：HTTP 200 与 <see cref="PortalHostBridgeCodes.HOST_BRIDGE_OK" />。</summary>
    public static PortalHostBridgeResult Ok(object? data = null, string? message = null)
    {
        return new PortalHostBridgeResult(200, PortalHostBridgeCodes.HOST_BRIDGE_OK, message, data);
    }

    /// <summary>构造错误结果：由调用方指定 HTTP 状态码、稳定错误码与可选提示文本。</summary>
    public static PortalHostBridgeResult Error(int statusCode, string code, string? message = null)
    {
        return new PortalHostBridgeResult(statusCode, code, message, null);
    }

    /// <summary>构造宿主桥接暂不可用结果：HTTP 503 与 <see cref="PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE" />。</summary>
    public static PortalHostBridgeResult Unavailable(string? message = null)
    {
        return new PortalHostBridgeResult(503, PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE, message ?? "宿主桥接暂不可用。");
    }

    /// <summary>将结果信封序列化为 UTF-8 编码的 camelCase JSON 字节数组。</summary>
    public static byte[] SerializeResponse(PortalHostBridgeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        // 使用源生成序列化上下文显式写出外层信封，彻底移除反射序列化回退。
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("statusCode", result.StatusCode);
            writer.WriteString("code", result.Code);
            if (result.Message is not null) writer.WriteString("message", result.Message);
            if (result.Data is { } data)
            {
                // 仅从源生成上下文查找 DTO 元数据；未登记类型直接失败，绝不悄悄回退反射。
                var dataTypeInfo = PortalHostBridgeJsonContext.Default.GetTypeInfo(data.GetType());
                if (dataTypeInfo is null)
                    throw new NotSupportedException(
                        $"Unregistered PortalHostBridge DTO type: {data.GetType().FullName}");
                writer.WritePropertyName("data");
                JsonSerializer.Serialize(writer, data, dataTypeInfo);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>将结果信封序列化为 UTF-8 编码的 camelCase JSON 文本。</summary>
    public static string SerializeResponseText(PortalHostBridgeResult result)
    {
        return System.Text.Encoding.UTF8.GetString(SerializeResponse(result));
    }

    /// <summary>将结果信封序列化为 UTF-8 编码的 camelCase JSON 字节数组（<see cref="SerializeResponse" /> 的别名）。</summary>
    public static byte[] Serialize(PortalHostBridgeResult result)
    {
        return SerializeResponse(result);
    }
}

/// <summary>
///     宿主桥接 DTO 的源生成序列化上下文：覆盖全部响应 DTO、集合类型与请求补丁，
///     输出 camelCase 字段名并省略值为 <c>null</c> 的可选字段。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PortalHostBridgeResult))]
[JsonSerializable(typeof(PortalOpenNativeResult))]
[JsonSerializable(typeof(PortalWorkspaceActionResult))]
[JsonSerializable(typeof(PortalStartedResult))]
[JsonSerializable(typeof(PortalWorkspaceSummary))]
[JsonSerializable(typeof(PortalSandboxProbeResult))]
[JsonSerializable(typeof(PortalHostBridgeSnapshot))]
[JsonSerializable(typeof(PortalHostBridgePrefsPatch))]
[JsonSerializable(typeof(PortalRuntimeInfo))]
[JsonSerializable(typeof(PortalRuntimeLogsResult))]
[JsonSerializable(typeof(PortalRuntimeChannelPatch))]
[JsonSerializable(typeof(PortalRuntimeCheckUpdateRequest))]
[JsonSerializable(typeof(PortalRuntimeApplyUpdateRequest))]
[JsonSerializable(typeof(PortalNetworkSourceDto))]
[JsonSerializable(typeof(PortalNetworkProxyDto))]
[JsonSerializable(typeof(PortalNetworkStateDto))]
[JsonSerializable(typeof(PortalNetworkConfigPatch))]
[JsonSerializable(typeof(PortalNetworkSourceUpsertRequest))]
[JsonSerializable(typeof(PortalAutomationStateDto))]
[JsonSerializable(typeof(PortalAutomationPolicyPatch))]
[JsonSerializable(typeof(PortalRemoteHostDto))]
[JsonSerializable(typeof(PortalRemoteConnectionDto))]
[JsonSerializable(typeof(PortalRemoteStateDto))]
[JsonSerializable(typeof(PortalRemoteHostUpsertRequest))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(IReadOnlyList<PortalNetworkSourceDto>))]
[JsonSerializable(typeof(IReadOnlyList<PortalRemoteHostDto>))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class PortalHostBridgeJsonContext : JsonSerializerContext;

/// <summary>
///     宿主桥接处理器接口（ADR-0054）：由 Android 宿主实现，仅通过 <see cref="PortalHostBridgeRouter" />
///     分发的白名单请求调用；不得注册为任何模型工具。
/// </summary>
public interface IPortalHostBridgeHandler
{
    /// <summary>读取宿主脱敏状态、偏好值与工作区摘要。</summary>
    Task<PortalHostBridgeResult> GetStateAsync(CancellationToken cancellationToken);

    /// <summary>更新白名单普通偏好，并返回更新后的宿主状态。</summary>
    Task<PortalHostBridgeResult> UpdatePrefsAsync
    (
        PortalHostBridgePrefsPatch patch,
        CancellationToken cancellationToken
    );

    /// <summary>触发只读命令沙箱探测。</summary>
    Task<PortalHostBridgeResult> ProbeSandboxAsync(CancellationToken cancellationToken);

    /// <summary>拉起白名单原生界面或重载确认。</summary>
    Task<PortalHostBridgeResult> OpenNativeAsync(string target, CancellationToken cancellationToken);

    /// <summary>读取工作区文件数与 Git 变更数等脱敏摘要。</summary>
    Task<PortalHostBridgeResult> GetWorkspaceSummaryAsync(CancellationToken cancellationToken);

    /// <summary>触发原生文件选择器导入文件至工作区。</summary>
    Task<PortalHostBridgeResult> ImportWorkspaceFileAsync(CancellationToken cancellationToken);

    /// <summary>对工作区相对路径执行白名单原生动作。</summary>
    Task<PortalHostBridgeResult> RunWorkspaceActionAsync
    (
        string action,
        string? relativePath,
        CancellationToken cancellationToken
    );

    /// <summary>读取运行与更新状态快照。</summary>
    Task<PortalHostBridgeResult> GetRuntimeInfoAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>读取运行层脱敏日志。</summary>
    Task<PortalHostBridgeResult> GetRuntimeLogsAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>更新运行与更新通道及自动检查开关。</summary>
    Task<PortalHostBridgeResult> UpdateRuntimeChannelAsync
    (
        PortalRuntimeChannelPatch patch,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>检查运行层或应用更新。</summary>
    Task<PortalHostBridgeResult> CheckRuntimeUpdateAsync
    (
        PortalRuntimeCheckUpdateRequest request,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>重启运行层。</summary>
    Task<PortalHostBridgeResult> RestartRuntimeAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>停止运行层。</summary>
    Task<PortalHostBridgeResult> StopRuntimeAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>应用更新：<c>kind</c> 为 <c>null</c>、<c>"layers"</c> 或 <c>"app"</c>。</summary>
    Task<PortalHostBridgeResult> ApplyRuntimeUpdateAsync
    (
        PortalRuntimeApplyUpdateRequest request,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>读取网络与镜像状态快照。</summary>
    Task<PortalHostBridgeResult> GetNetworkStateAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>触发网络源延迟探测与获胜源选择。</summary>
    Task<PortalHostBridgeResult> ProbeNetworkAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>更新网络与镜像配置补丁。</summary>
    Task<PortalHostBridgeResult> UpdateNetworkConfigAsync
    (
        PortalNetworkConfigPatch patch,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>新增或更新一个网络源。</summary>
    Task<PortalHostBridgeResult> UpsertNetworkSourceAsync
    (
        PortalNetworkSourceUpsertRequest request,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>删除指定标识的自定义网络源。</summary>
    Task<PortalHostBridgeResult> DeleteNetworkSourceAsync
    (
        string id,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>读取权限与自动化状态快照。</summary>
    Task<PortalHostBridgeResult> GetAutomationStateAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>更新权限与自动化策略补丁。</summary>
    Task<PortalHostBridgeResult> UpdateAutomationPolicyAsync
    (
        PortalAutomationPolicyPatch patch,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>请求指定系统权限的授权入口。</summary>
    Task<PortalHostBridgeResult> RequestAutomationPermissionAsync
    (
        string permission,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>读取远程 SSH 状态快照。</summary>
    Task<PortalHostBridgeResult> GetRemoteStateAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>新增或更新一个远程 SSH 主机。</summary>
    Task<PortalHostBridgeResult> UpsertRemoteHostAsync
    (
        PortalRemoteHostUpsertRequest request,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>删除指定标识的远程 SSH 主机。</summary>
    Task<PortalHostBridgeResult> DeleteRemoteHostAsync
    (
        string id,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>连接指定标识的远程 SSH 主机。</summary>
    Task<PortalHostBridgeResult> ConnectRemoteHostAsync
    (
        string id,
        CancellationToken cancellationToken
    )
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }

    /// <summary>断开当前远程 SSH 连接。</summary>
    Task<PortalHostBridgeResult> DisconnectRemoteHostAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(PortalHostBridgeResult.Unavailable());
    }
}

/// <summary>
///     宿主桥接路由器（ADR-0054）：在 C# 进程内完成私有回环路由 <c>/__dshmobile/host/*</c> 的白名单匹配、
///     请求方法校验、16 KiB 请求体上限、严格 JSON 字段校验与工作区相对路径防穿越校验，再分发给
///     <see cref="IPortalHostBridgeHandler" />；任何情况下都不向本机上游转发。
/// </summary>
public static class PortalHostBridgeRouter
{
    public const string RoutePrefix = "/__dshmobile/host/";
    public const int MaxRequestBodyBytes = 16 * 1024;
    public const int MaxWorkspacePathLength = 512;
    public const string JsonContentType = PortalHostBridgeResult.JsonContentType;

    public const string StatePath = RoutePrefix + "state";
    public const string WorkspaceSummaryPath = RoutePrefix + "workspace/summary";
    public const string PrefsPath = RoutePrefix + "prefs";
    public const string SandboxProbePath = RoutePrefix + "sandbox-probe";
    public const string OpenNativePath = RoutePrefix + "open-native";
    public const string WorkspaceImportPath = RoutePrefix + "workspace/import";
    public const string WorkspaceActionPath = RoutePrefix + "workspace/action";

    // 运行与更新路由。
    public const string RuntimeInfoPath = RoutePrefix + "runtime/info";
    public const string RuntimeLogsPath = RoutePrefix + "runtime/logs";
    public const string RuntimeChannelPath = RoutePrefix + "runtime/channel";
    public const string RuntimeCheckUpdatePath = RoutePrefix + "runtime/check-update";
    public const string RuntimeRestartPath = RoutePrefix + "runtime/restart";
    public const string RuntimeStopPath = RoutePrefix + "runtime/stop";
    public const string RuntimeApplyUpdatePath = RoutePrefix + "runtime/apply-update";

    // 网络与镜像路由。
    public const string NetworkStatePath = RoutePrefix + "network/state";
    public const string NetworkProbePath = RoutePrefix + "network/probe";
    public const string NetworkConfigPath = RoutePrefix + "network/config";
    public const string NetworkSourceUpsertPath = RoutePrefix + "network/sources/upsert";
    public const string NetworkSourceDeletePath = RoutePrefix + "network/sources/delete";

    // 权限与自动化路由。
    public const string AutomationStatePath = RoutePrefix + "automation/state";
    public const string AutomationPolicyPath = RoutePrefix + "automation/policy";
    public const string AutomationRequestPermissionPath = RoutePrefix + "automation/request-permission";

    // 远程 SSH 路由。
    public const string RemoteStatePath = RoutePrefix + "remote/state";
    public const string RemoteHostUpsertPath = RoutePrefix + "remote/hosts/upsert";
    public const string RemoteHostDeletePath = RoutePrefix + "remote/hosts/delete";
    public const string RemoteConnectPath = RoutePrefix + "remote/connect";
    public const string RemoteDisconnectPath = RoutePrefix + "remote/disconnect";

    private static readonly HashSet<string> AllowedThemeModes = new(StringComparer.Ordinal)
    {
        "system",
        "light",
        "dark"
    };

    private static readonly HashSet<string> AllowedNativeTargets = new(StringComparer.Ordinal)
    {
        "runtime",
        "automation",
        "remote",
        "network",
        "terminal",
        "credentials",
        "updates",
        "reload_chat",
        "workspace_files"
    };

    private static readonly HashSet<string> AllowedWorkspaceActions = new(StringComparer.Ordinal)
    {
        "open_native_diff",
        "open_native_files",
        "export_saf"
    };

    private static readonly HashSet<string> AllowedRuntimeChannels = new(StringComparer.Ordinal)
    {
        "stable",
        "preview"
    };

    private static readonly HashSet<string> AllowedUpdateKinds = new(StringComparer.Ordinal)
    {
        "layers",
        "app"
    };

    private static readonly HashSet<string> AllowedNetworkKinds = new(StringComparer.Ordinal)
    {
        "npm",
        "github"
    };

    private static readonly HashSet<string> AllowedNetworkModes = new(StringComparer.Ordinal)
    {
        "direct",
        "prefix_proxy",
        "mirror_base"
    };

    private static readonly HashSet<string> AllowedSurfacePreferences = new(StringComparer.Ordinal)
    {
        "foreground",
        "background_preferred"
    };

    private static readonly HashSet<string> AllowedPermissionTargets = new(StringComparer.Ordinal)
    {
        "accessibility",
        "overlay",
        "shizuku",
        "local_network",
        "notifications"
    };

    private static readonly HashSet<string> AllowedBaseUrlSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http",
        "https"
    };

    private static readonly HashSet<string> AllowedProxySchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http",
        "https",
        "socks",
        "socks5"
    };

    /// <summary>
    ///     判断目标是否为白名单 GET 路由。兼容仅路径、origin-form 请求目标与完整本机回环 http(s) 地址，
    ///     统一按路径部分做精确匹配；任何查询串、片段、百分号编码或非法字符都拒绝。
    /// </summary>
    public static bool IsAllowedGetPath(string path)
    {
        var normalizedPath = NormalizeRoutePath(path);
        return normalizedPath is StatePath or WorkspaceSummaryPath or RuntimeInfoPath or RuntimeLogsPath
            or NetworkStatePath or AutomationStatePath or RemoteStatePath;
    }

    /// <summary>
    ///     判断目标是否为白名单 POST 路由。兼容仅路径、origin-form 请求目标与完整本机回环 http(s) 地址，
    ///     统一按路径部分做精确匹配；任何查询串、片段、百分号编码或非法字符都拒绝。
    /// </summary>
    public static bool IsAllowedPostPath(string path)
    {
        var normalizedPath = NormalizeRoutePath(path);
        return normalizedPath is PrefsPath or SandboxProbePath or OpenNativePath or WorkspaceImportPath
            or WorkspaceActionPath or RuntimeChannelPath or RuntimeCheckUpdatePath or RuntimeRestartPath
            or RuntimeStopPath or RuntimeApplyUpdatePath or NetworkProbePath or NetworkConfigPath
            or NetworkSourceUpsertPath or NetworkSourceDeletePath or AutomationPolicyPath
            or AutomationRequestPermissionPath or RemoteHostUpsertPath or RemoteHostDeletePath
            or RemoteConnectPath or RemoteDisconnectPath;
    }

    /// <summary>判断目标是否属于二十七条已知宿主桥接路由之一（不区分其允许的请求方法）。</summary>
    public static bool IsKnownRoute(string path)
    {
        return IsAllowedGetPath(path) || IsAllowedPostPath(path);
    }

    /// <summary>判断目标是否属于九个白名单原生页面目标之一。</summary>
    public static bool IsAllowedNativeTarget(string? target)
    {
        return !string.IsNullOrEmpty(target) && AllowedNativeTargets.Contains(target);
    }

    /// <summary>判断动作是否属于三个白名单工作区动作之一。</summary>
    public static bool IsAllowedWorkspaceAction(string? action)
    {
        return !string.IsNullOrEmpty(action) && AllowedWorkspaceActions.Contains(action);
    }

    /// <summary>
    ///     严格校验并规范化工作区相对路径：拒绝空值与纯空白、超过 512 字符、绝对路径、盘符冒号、
    ///     反斜杠、百分号、控制字符以及 <c>.</c> / <c>..</c> 或空路径段；通过时返回原样相对路径。
    /// </summary>
    public static bool TryNormalizeWorkspaceRelativePath(string? rawPath, out string? normalizedPath)
    {
        normalizedPath = null;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        if (rawPath.Length > MaxWorkspacePathLength) return false;
        if (rawPath[0] == '/' || rawPath.Contains('\\') || rawPath.Contains(':') || rawPath.Contains('%'))
            return false;

        foreach (var character in rawPath)
            if (char.IsControl(character))
                return false;

        var segments = rawPath.Split('/');
        foreach (var segment in segments)
            if (segment.Length == 0 || segment is "." or "..")
                return false;

        normalizedPath = string.Join('/', segments);
        return true;
    }

    /// <summary>
    ///     分发一条已通过门户认证的宿主桥接请求。路由与方法先于处理器判定；请求体超过 16 KiB 返回
    ///     <c>413</c>；处理器为空返回 <c>404 HOST_BRIDGE_NOT_FOUND</c>；处理器抛出的任何异常都收敛为
    ///     <c>500 HOST_BRIDGE_INTERNAL_ERROR</c>，绝不透出异常文本或堆栈。
    /// </summary>
    public static async Task<PortalHostBridgeResult> DispatchAsync
    (
        string method,
        string path,
        ReadOnlyMemory<byte> body,
        IPortalHostBridgeHandler? handler,
        CancellationToken cancellationToken
    )
    {
        var normalizedPath = NormalizeRoutePath(path);
        var isGetPath = IsAllowedGetPath(normalizedPath);
        var isPostPath = IsAllowedPostPath(normalizedPath);
        if (!isGetPath && !isPostPath) return NotFoundResult();

        var expectedMethod = isGetPath ? "GET" : "POST";
        if (!string.Equals(method, expectedMethod, StringComparison.Ordinal)) return MethodNotAllowedResult();
        if (body.Length > MaxRequestBodyBytes) return BodyTooLargeResult();
        if (handler is null) return NotFoundResult();

        try
        {
            if (isGetPath)
            {
                switch (normalizedPath)
                {
                    case StatePath:
                        return await handler.GetStateAsync(cancellationToken).ConfigureAwait(false);
                    case WorkspaceSummaryPath:
                        return await handler.GetWorkspaceSummaryAsync(cancellationToken).ConfigureAwait(false);
                    case RuntimeInfoPath:
                        return await handler.GetRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
                    case RuntimeLogsPath:
                        return await handler.GetRuntimeLogsAsync(cancellationToken).ConfigureAwait(false);
                    case NetworkStatePath:
                        return await handler.GetNetworkStateAsync(cancellationToken).ConfigureAwait(false);
                    case AutomationStatePath:
                        return await handler.GetAutomationStateAsync(cancellationToken).ConfigureAwait(false);
                    case RemoteStatePath:
                        return await handler.GetRemoteStateAsync(cancellationToken).ConfigureAwait(false);
                    default:
                        return NotFoundResult();
                }
            }

            switch (normalizedPath)
            {
                case PrefsPath:
                {
                    var parseError = TryParsePrefsPatch(body, out var patch);
                    return parseError ?? await handler.UpdatePrefsAsync(patch!, cancellationToken).ConfigureAwait(false);
                }
                case SandboxProbePath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.ProbeSandboxAsync(cancellationToken).ConfigureAwait(false);
                }
                case OpenNativePath:
                {
                    var parseError = TryParseOpenNative(body, out var target);
                    return parseError ?? await handler.OpenNativeAsync(target!, cancellationToken).ConfigureAwait(false);
                }
                case WorkspaceImportPath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.ImportWorkspaceFileAsync(cancellationToken).ConfigureAwait(false);
                }
                case WorkspaceActionPath:
                {
                    var parseError = TryParseWorkspaceAction(body, out var action, out var relativePath);
                    return parseError ??
                           await handler.RunWorkspaceActionAsync(action!, relativePath, cancellationToken)
                               .ConfigureAwait(false);
                }
                case RuntimeChannelPath:
                {
                    var parseError = TryParseRuntimeChannelPatch(body, out var patch);
                    return parseError ??
                           await handler.UpdateRuntimeChannelAsync(patch!, cancellationToken).ConfigureAwait(false);
                }
                case RuntimeCheckUpdatePath:
                {
                    var parseError = TryParseRuntimeCheckUpdate(body, out var request);
                    return parseError ??
                           await handler.CheckRuntimeUpdateAsync(request!, cancellationToken).ConfigureAwait(false);
                }
                case RuntimeRestartPath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.RestartRuntimeAsync(cancellationToken).ConfigureAwait(false);
                }
                case RuntimeStopPath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.StopRuntimeAsync(cancellationToken).ConfigureAwait(false);
                }
                case RuntimeApplyUpdatePath:
                {
                    var parseError = TryParseRuntimeApplyUpdate(body, out var request);
                    return parseError ??
                           await handler.ApplyRuntimeUpdateAsync(request!, cancellationToken).ConfigureAwait(false);
                }
                case NetworkProbePath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.ProbeNetworkAsync(cancellationToken).ConfigureAwait(false);
                }
                case NetworkConfigPath:
                {
                    var parseError = TryParseNetworkConfigPatch(body, out var patch);
                    return parseError ??
                           await handler.UpdateNetworkConfigAsync(patch!, cancellationToken).ConfigureAwait(false);
                }
                case NetworkSourceUpsertPath:
                {
                    var parseError = TryParseNetworkSourceUpsert(body, out var request);
                    return parseError ??
                           await handler.UpsertNetworkSourceAsync(request!, cancellationToken).ConfigureAwait(false);
                }
                case NetworkSourceDeletePath:
                {
                    var parseError = TryParseIdRequest(body, out var id);
                    return parseError ??
                           await handler.DeleteNetworkSourceAsync(id!, cancellationToken).ConfigureAwait(false);
                }
                case AutomationPolicyPath:
                {
                    var parseError = TryParseAutomationPolicyPatch(body, out var patch);
                    return parseError ??
                           await handler.UpdateAutomationPolicyAsync(patch!, cancellationToken).ConfigureAwait(false);
                }
                case AutomationRequestPermissionPath:
                {
                    var parseError = TryParsePermissionRequest(body, out var permission);
                    return parseError ??
                           await handler.RequestAutomationPermissionAsync(permission!, cancellationToken)
                               .ConfigureAwait(false);
                }
                case RemoteHostUpsertPath:
                {
                    var parseError = TryParseRemoteHostUpsert(body, out var request);
                    return parseError ??
                           await handler.UpsertRemoteHostAsync(request!, cancellationToken).ConfigureAwait(false);
                }
                case RemoteHostDeletePath:
                {
                    var parseError = TryParseIdRequest(body, out var id);
                    return parseError ??
                           await handler.DeleteRemoteHostAsync(id!, cancellationToken).ConfigureAwait(false);
                }
                case RemoteConnectPath:
                {
                    var parseError = TryParseIdRequest(body, out var id);
                    return parseError ??
                           await handler.ConnectRemoteHostAsync(id!, cancellationToken).ConfigureAwait(false);
                }
                case RemoteDisconnectPath:
                {
                    var parseError = ValidateEmptyObjectBody(body);
                    return parseError ?? await handler.DisconnectRemoteHostAsync(cancellationToken).ConfigureAwait(false);
                }
                default:
                    return NotFoundResult();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 调用方已取消请求：保持取消语义，由连接处理路径统一收尾。
            throw;
        }
        catch (Exception)
        {
            // 绝不向页面层透出异常类型、消息或堆栈，只返回稳定内部错误码。
            return InternalErrorResult();
        }
    }

    /// <summary>
    ///     提取并归一化路由路径：兼容仅路径、origin-form 目标与完整本机回环 http(s) 绝对地址；
    ///     含反斜杠、控制字符、查询串、片段、百分号编码或非回环主机的目标一律返回空字符串。
    /// </summary>
    private static string NormalizeRoutePath(string? target)
    {
        if (string.IsNullOrEmpty(target)) return string.Empty;
        foreach (var character in target)
            if (char.IsControl(character) || character == '\\')
                return string.Empty;
        if (target.StartsWith('/'))
        {
            if (target.Contains('?') || target.Contains('#') || target.Contains('%') || target.Contains("//", StringComparison.Ordinal))
                return string.Empty;
            return RejectDotSegments(LoopbackPortalProxy.PathOf(target));
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out var absolute) ||
            absolute.Scheme is not ("http" or "https") ||
            !string.Equals(absolute.Host, "127.0.0.1", StringComparison.Ordinal) ||
            absolute.Query.Length != 0 || absolute.Fragment.Length != 0 ||
            absolute.AbsolutePath.Contains('%') ||
            absolute.AbsolutePath.Contains("//", StringComparison.Ordinal))
            return string.Empty;
        return RejectDotSegments(absolute.AbsolutePath);
    }

    private static string RejectDotSegments(string routePath)
    {
        foreach (var segment in routePath.Split('/'))
            if (segment is "." or "..")
                return string.Empty;
        return routePath;
    }

    private static PortalHostBridgeResult InvalidFieldResult(string message)
    {
        return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, message);
    }

    private static PortalHostBridgeResult InvalidJsonResult(string message)
    {
        return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_JSON, message);
    }

    private static PortalHostBridgeResult InvalidPathResult(string message)
    {
        return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, message);
    }

    private static PortalHostBridgeResult MethodNotAllowedResult()
    {
        return PortalHostBridgeResult.Error(405, PortalHostBridgeCodes.HOST_BRIDGE_METHOD_NOT_ALLOWED, "该地址不支持此请求方法。");
    }

    private static PortalHostBridgeResult NotFoundResult()
    {
        return PortalHostBridgeResult.Error(404, PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, "宿主桥接路由不存在或未启用。");
    }

    private static PortalHostBridgeResult BodyTooLargeResult()
    {
        return PortalHostBridgeResult.Error
            (413, PortalHostBridgeCodes.HOST_BRIDGE_BODY_TOO_LARGE, "请求体超过 16 KiB 上限。");
    }

    private static PortalHostBridgeResult InternalErrorResult()
    {
        return PortalHostBridgeResult.Error(500, PortalHostBridgeCodes.HOST_BRIDGE_INTERNAL_ERROR, "宿主桥接内部错误。");
    }

    private static bool TryParseJsonObject
    (
        ReadOnlyMemory<byte> body,
        out JsonDocument? document,
        out PortalHostBridgeResult? error
    )
    {
        document = null;
        error = null;
        if (body.IsEmpty)
        {
            error = InvalidJsonResult("请求体不能为空且必须是 JSON 对象。");
            return false;
        }

        try
        {
            var parsed = JsonDocument.Parse(body);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                error = InvalidJsonResult("请求体必须是 JSON 对象。");
                return false;
            }

            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = InvalidJsonResult("请求体不是合法的 JSON。");
            return false;
        }
    }

    /// <summary>校验无字段端点（沙箱探测、工作区导入）的请求体：只接受空请求体或空 JSON 对象。</summary>
    private static PortalHostBridgeResult? ValidateEmptyObjectBody(ReadOnlyMemory<byte> body)
    {
        if (body.IsEmpty) return null;
        if (!TryParseJsonObject(body, out var document, out var parseError) || document is null) return parseError;
        using (document)
        {
            if (document.RootElement.EnumerateObject().Any())
                return InvalidFieldResult("请求不接受任何字段。");
        }

        return null;
    }

    private static PortalHostBridgeResult? TryParsePrefsPatch
    (
        ReadOnlyMemory<byte> body,
        out PortalHostBridgePrefsPatch? patch
    )
    {
        patch = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? themeMode = null;
            bool? eagerWarmup = null;
            bool? webTouch = null;
            bool? terminalHighlight = null;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "themeMode":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("themeMode 必须是字符串。");
                        var mode = property.Value.GetString();
                        if (mode is null || !AllowedThemeModes.Contains(mode))
                            return InvalidFieldResult("themeMode 仅支持 system、light 或 dark。");
                        themeMode = mode;
                        break;
                    case "eagerWarmup":
                        if (!TryReadBoolean(property.Value, out var eagerWarmupValue))
                            return InvalidFieldResult("eagerWarmup 必须是布尔值。");
                        eagerWarmup = eagerWarmupValue;
                        break;
                    case "webTouch":
                        if (!TryReadBoolean(property.Value, out var webTouchValue))
                            return InvalidFieldResult("webTouch 必须是布尔值。");
                        webTouch = webTouchValue;
                        break;
                    case "terminalHighlight":
                        if (!TryReadBoolean(property.Value, out var terminalHighlightValue))
                            return InvalidFieldResult("terminalHighlight 必须是布尔值。");
                        terminalHighlight = terminalHighlightValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            var parsedPatch = new PortalHostBridgePrefsPatch(themeMode, eagerWarmup, webTouch, terminalHighlight);
            if (parsedPatch.IsEmpty()) return InvalidFieldResult("偏好补丁不能为空对象。");
            patch = parsedPatch;
            return null;
        }
    }

    private static PortalHostBridgeResult? TryParseOpenNative
    (
        ReadOnlyMemory<byte> body,
        out string? target
    )
    {
        target = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? rawTarget = null;
            var hasTarget = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name) ||
                    !string.Equals(property.Name, "target", StringComparison.Ordinal))
                    return InvalidFieldResult("请求包含未知或重复字段。");
                if (hasTarget) return InvalidFieldResult("target 字段重复。");
                hasTarget = true;
                if (property.Value.ValueKind != JsonValueKind.String)
                    return InvalidFieldResult("target 必须是字符串。");
                rawTarget = property.Value.GetString();
            }

            if (!hasTarget || rawTarget is null) return InvalidFieldResult("缺少 target 字段。");
            if (!AllowedNativeTargets.Contains(rawTarget))
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_UNKNOWN_TARGET, "未知的原生页面目标。");
            target = rawTarget;
            return null;
        }
    }

    private static PortalHostBridgeResult? TryParseWorkspaceAction
    (
        ReadOnlyMemory<byte> body,
        out string? action,
        out string? relativePath
    )
    {
        action = null;
        relativePath = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? rawAction = null;
            string? rawRelativePath = null;
            var hasAction = false;
            var hasRelativePath = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "action":
                        if (hasAction) return InvalidFieldResult("action 字段重复。");
                        hasAction = true;
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("action 必须是字符串。");
                        rawAction = property.Value.GetString();
                        break;
                    case "relativePath":
                    case "path":
                        if (hasRelativePath) return InvalidFieldResult("路径字段重复。");
                        hasRelativePath = true;
                        if (property.Value.ValueKind == JsonValueKind.Null)
                            rawRelativePath = null;
                        else if (property.Value.ValueKind == JsonValueKind.String)
                            rawRelativePath = property.Value.GetString();
                        else
                            return InvalidFieldResult("路径字段必须是字符串。");
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            if (rawAction is null || !AllowedWorkspaceActions.Contains(rawAction))
                return InvalidFieldResult("action 字段无效。");
            if (string.Equals(rawAction, "export_saf", StringComparison.Ordinal))
            {
                if (rawRelativePath is null ||
                    !TryNormalizeWorkspaceRelativePath(rawRelativePath, out var normalizedExportPath))
                    return InvalidPathResult("export_saf 必须提供合法的工作区相对路径。");
                action = rawAction;
                relativePath = normalizedExportPath;
                return null;
            }

            if (rawRelativePath is not null)
            {
                if (!TryNormalizeWorkspaceRelativePath(rawRelativePath, out var normalizedPath))
                    return InvalidPathResult("工作区相对路径不合法。");
                relativePath = normalizedPath;
            }

            action = rawAction;
            return null;
        }
    }

    /// <summary>解析运行与更新通道补丁：仅接受 <c>channel</c> 与 <c>autoCheckUpdates</c>，空补丁拒绝。</summary>
    private static PortalHostBridgeResult? TryParseRuntimeChannelPatch
    (
        ReadOnlyMemory<byte> body,
        out PortalRuntimeChannelPatch? patch
    )
    {
        patch = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? channel = null;
            bool? autoCheckUpdates = null;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "channel":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("channel 必须是字符串。");
                        var channelValue = property.Value.GetString();
                        if (channelValue is null || !AllowedRuntimeChannels.Contains(channelValue))
                            return InvalidFieldResult("channel 仅支持 stable 或 preview。");
                        channel = channelValue;
                        break;
                    case "autoCheckUpdates":
                        if (!TryReadBoolean(property.Value, out var autoCheckValue))
                            return InvalidFieldResult("autoCheckUpdates 必须是布尔值。");
                        autoCheckUpdates = autoCheckValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            var parsedPatch = new PortalRuntimeChannelPatch(channel, autoCheckUpdates);
            if (parsedPatch.IsEmpty()) return InvalidFieldResult("通道补丁不能为空对象。");
            patch = parsedPatch;
            return null;
        }
    }

    /// <summary>解析检查更新请求：允许空请求体或空对象，仅接受可选 <c>channel</c>（<c>null</c>、<c>stable</c> 或 <c>preview</c>）。</summary>
    private static PortalHostBridgeResult? TryParseRuntimeCheckUpdate
    (
        ReadOnlyMemory<byte> body,
        out PortalRuntimeCheckUpdateRequest? request
    )
    {
        request = null;
        if (body.IsEmpty)
        {
            request = new PortalRuntimeCheckUpdateRequest();
            return null;
        }

        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? channel = null;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                if (!string.Equals(property.Name, "channel", StringComparison.Ordinal))
                    return InvalidFieldResult("请求包含未知字段。");
                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    channel = null;
                    continue;
                }

                if (property.Value.ValueKind != JsonValueKind.String)
                    return InvalidFieldResult("channel 必须是字符串或 null。");
                var channelValue = property.Value.GetString();
                if (channelValue is null || !AllowedRuntimeChannels.Contains(channelValue))
                    return InvalidFieldResult("channel 仅支持 stable 或 preview。");
                channel = channelValue;
            }

            request = new PortalRuntimeCheckUpdateRequest(channel);
            return null;
        }
    }

    /// <summary>解析应用更新请求：允许空请求体或空对象，仅接受可选 <c>kind</c>（<c>null</c>、<c>layers</c> 或 <c>app</c>）。</summary>
    private static PortalHostBridgeResult? TryParseRuntimeApplyUpdate
    (
        ReadOnlyMemory<byte> body,
        out PortalRuntimeApplyUpdateRequest? request
    )
    {
        request = null;
        if (body.IsEmpty)
        {
            request = new PortalRuntimeApplyUpdateRequest();
            return null;
        }

        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? kind = null;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                if (!string.Equals(property.Name, "kind", StringComparison.Ordinal))
                    return InvalidFieldResult("请求包含未知字段。");
                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    kind = null;
                    continue;
                }

                if (property.Value.ValueKind != JsonValueKind.String)
                    return InvalidFieldResult("kind 必须是字符串或 null。");
                var kindValue = property.Value.GetString();
                if (kindValue is null || !AllowedUpdateKinds.Contains(kindValue))
                    return InvalidFieldResult("kind 仅支持 layers 或 app。");
                kind = kindValue;
            }

            request = new PortalRuntimeApplyUpdateRequest(kind);
            return null;
        }
    }

    /// <summary>
    ///     解析网络与镜像配置补丁：仅接受白名单字段；<c>proxyUrl</c> 允许显式 <c>null</c> 表示清空代理，
    ///     <c>pinnedKind</c>/<c>pinnedId</c> 与 <c>endpointId</c>/<c>endpointEnabled</c> 必须成对提供，空补丁拒绝。
    /// </summary>
    private static PortalHostBridgeResult? TryParseNetworkConfigPatch
    (
        ReadOnlyMemory<byte> body,
        out PortalNetworkConfigPatch? patch
    )
    {
        patch = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            bool? autoProbe = null;
            bool? proxyEnabled = null;
            string? proxyUrl = null;
            var hasProxyUrl = false;
            string? pinnedKind = null;
            string? pinnedId = null;
            var hasPinnedKind = false;
            var hasPinnedId = false;
            string? endpointId = null;
            bool? endpointEnabled = null;
            var hasEndpointId = false;
            var hasEndpointEnabled = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "autoProbe":
                        if (!TryReadBoolean(property.Value, out var autoProbeValue))
                            return InvalidFieldResult("autoProbe 必须是布尔值。");
                        autoProbe = autoProbeValue;
                        break;
                    case "proxyEnabled":
                        if (!TryReadBoolean(property.Value, out var proxyEnabledValue))
                            return InvalidFieldResult("proxyEnabled 必须是布尔值。");
                        proxyEnabled = proxyEnabledValue;
                        break;
                    case "proxyUrl":
                        hasProxyUrl = true;
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            proxyUrl = null;
                            break;
                        }

                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("proxyUrl 必须是字符串或 null。");
                        var rawProxyUrl = property.Value.GetString();
                        if (rawProxyUrl is null || !TryValidateUrl(rawProxyUrl, AllowedProxySchemes))
                            return InvalidFieldResult("proxyUrl 必须是无凭据的 http、https、socks 或 socks5 绝对地址。");
                        proxyUrl = rawProxyUrl;
                        break;
                    case "pinnedKind":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("pinnedKind 必须是字符串。");
                        var pinnedKindValue = property.Value.GetString();
                        if (pinnedKindValue is null || !AllowedNetworkKinds.Contains(pinnedKindValue))
                            return InvalidFieldResult("pinnedKind 仅支持 npm 或 github。");
                        hasPinnedKind = true;
                        pinnedKind = pinnedKindValue;
                        break;
                    case "pinnedId":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("pinnedId 必须是字符串。");
                        var pinnedIdValue = property.Value.GetString();
                        if (!IsValidAsciiId(pinnedIdValue))
                            return InvalidFieldResult("pinnedId 必须是 1 到 64 位字母、数字、连字符或下划线。");
                        hasPinnedId = true;
                        pinnedId = pinnedIdValue;
                        break;
                    case "endpointId":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("endpointId 必须是字符串。");
                        var endpointIdValue = property.Value.GetString();
                        if (!IsValidAsciiId(endpointIdValue))
                            return InvalidFieldResult("endpointId 必须是 1 到 64 位字母、数字、连字符或下划线。");
                        hasEndpointId = true;
                        endpointId = endpointIdValue;
                        break;
                    case "endpointEnabled":
                        if (!TryReadBoolean(property.Value, out var endpointEnabledValue))
                            return InvalidFieldResult("endpointEnabled 必须是布尔值。");
                        hasEndpointEnabled = true;
                        endpointEnabled = endpointEnabledValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            if (hasPinnedKind != hasPinnedId)
                return InvalidFieldResult("pinnedKind 与 pinnedId 必须成对提供。");
            if (hasEndpointId != hasEndpointEnabled)
                return InvalidFieldResult("endpointId 与 endpointEnabled 必须成对提供。");

            var parsedPatch = new PortalNetworkConfigPatch
            (
                autoProbe,
                proxyEnabled,
                proxyUrl,
                hasProxyUrl,
                pinnedKind,
                pinnedId,
                endpointId,
                endpointEnabled
            );
            if (parsedPatch.IsEmpty()) return InvalidFieldResult("网络配置补丁不能为空对象。");
            patch = parsedPatch;
            return null;
        }
    }

    /// <summary>解析网络源新增或更新请求：所有字段严格校验类型、长度、取值白名单与地址安全约束。</summary>
    private static PortalHostBridgeResult? TryParseNetworkSourceUpsert
    (
        ReadOnlyMemory<byte> body,
        out PortalNetworkSourceUpsertRequest? request
    )
    {
        request = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? id = null;
            string? name = null;
            string? kind = null;
            string? mode = null;
            string? baseUrl = null;
            var requiresAuthentication = false;
            var enabled = true;
            var hasName = false;
            var hasKind = false;
            var hasMode = false;
            var hasBaseUrl = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "id":
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            id = null;
                            break;
                        }

                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("id 必须是字符串或 null。");
                        var rawId = property.Value.GetString();
                        if (string.IsNullOrEmpty(rawId))
                        {
                            id = null;
                            break;
                        }

                        if (!IsValidAsciiId(rawId))
                            return InvalidFieldResult("id 必须是 1 到 64 位字母、数字、连字符或下划线。");
                        id = rawId;
                        break;
                    case "name":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("name 必须是字符串。");
                        var rawName = property.Value.GetString();
                        if (rawName is null || ContainsControlCharacter(rawName))
                            return InvalidFieldResult("name 不能包含控制字符。");
                        var trimmedName = rawName.Trim();
                        if (trimmedName.Length == 0 || trimmedName.Length > 128)
                            return InvalidFieldResult("name 去空白后长度必须在 1 到 128 之间。");
                        hasName = true;
                        name = trimmedName;
                        break;
                    case "kind":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("kind 必须是字符串。");
                        var kindValue = property.Value.GetString();
                        if (kindValue is null || !AllowedNetworkKinds.Contains(kindValue))
                            return InvalidFieldResult("kind 仅支持 npm 或 github。");
                        hasKind = true;
                        kind = kindValue;
                        break;
                    case "mode":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("mode 必须是字符串。");
                        var modeValue = property.Value.GetString();
                        if (modeValue is null || !AllowedNetworkModes.Contains(modeValue))
                            return InvalidFieldResult("mode 仅支持 direct、prefix_proxy 或 mirror_base。");
                        hasMode = true;
                        mode = modeValue;
                        break;
                    case "baseUrl":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("baseUrl 必须是字符串。");
                        var baseUrlValue = property.Value.GetString();
                        if (baseUrlValue is null || !TryValidateUrl(baseUrlValue, AllowedBaseUrlSchemes))
                            return InvalidFieldResult("baseUrl 必须是无凭据的 http 或 https 绝对地址。");
                        hasBaseUrl = true;
                        baseUrl = baseUrlValue;
                        break;
                    case "requiresAuthentication":
                        if (!TryReadBoolean(property.Value, out var requiresAuthenticationValue))
                            return InvalidFieldResult("requiresAuthentication 必须是布尔值。");
                        requiresAuthentication = requiresAuthenticationValue;
                        break;
                    case "enabled":
                        if (!TryReadBoolean(property.Value, out var enabledValue))
                            return InvalidFieldResult("enabled 必须是布尔值。");
                        enabled = enabledValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            if (!hasName) return InvalidFieldResult("缺少 name 字段。");
            if (!hasKind) return InvalidFieldResult("缺少 kind 字段。");
            if (!hasMode) return InvalidFieldResult("缺少 mode 字段。");
            if (!hasBaseUrl) return InvalidFieldResult("缺少 baseUrl 字段。");
            request = new PortalNetworkSourceUpsertRequest
            (
                id,
                name!,
                kind!,
                mode!,
                baseUrl!,
                requiresAuthentication,
                enabled
            );
            return null;
        }
    }

    /// <summary>解析仅含必填 <c>id</c> 字段的请求体（删除网络源、删除远程主机、连接远程主机共用）。</summary>
    private static PortalHostBridgeResult? TryParseIdRequest
    (
        ReadOnlyMemory<byte> body,
        out string? id
    )
    {
        id = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? rawId = null;
            var hasId = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                if (!string.Equals(property.Name, "id", StringComparison.Ordinal))
                    return InvalidFieldResult("请求包含未知字段。");
                hasId = true;
                if (property.Value.ValueKind != JsonValueKind.String)
                    return InvalidFieldResult("id 必须是字符串。");
                rawId = property.Value.GetString();
            }

            if (!hasId || !IsValidAsciiId(rawId))
                return InvalidFieldResult("缺少 id 字段或其取值不是合法标识。");
            id = rawId;
            return null;
        }
    }

    /// <summary>解析权限与自动化策略补丁：仅接受 <c>relayEnabled</c> 与 <c>surfacePreference</c>，空补丁拒绝。</summary>
    private static PortalHostBridgeResult? TryParseAutomationPolicyPatch
    (
        ReadOnlyMemory<byte> body,
        out PortalAutomationPolicyPatch? patch
    )
    {
        patch = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            bool? relayEnabled = null;
            string? surfacePreference = null;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "relayEnabled":
                        if (!TryReadBoolean(property.Value, out var relayEnabledValue))
                            return InvalidFieldResult("relayEnabled 必须是布尔值。");
                        relayEnabled = relayEnabledValue;
                        break;
                    case "surfacePreference":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("surfacePreference 必须是字符串。");
                        var surfacePreferenceValue = property.Value.GetString();
                        if (surfacePreferenceValue is null) return InvalidFieldResult("surfacePreference 不能为 null。");
                        if (!AllowedSurfacePreferences.Contains(surfacePreferenceValue))
                            return InvalidFieldResult("surfacePreference 仅支持 foreground 或 background_preferred。");
                        surfacePreference = surfacePreferenceValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            var parsedPatch = new PortalAutomationPolicyPatch(relayEnabled, surfacePreference);
            if (parsedPatch.IsEmpty()) return InvalidFieldResult("自动化策略补丁不能为空对象。");
            patch = parsedPatch;
            return null;
        }
    }

    /// <summary>解析系统权限请求：必填 <c>permission</c> 且必须属于五项白名单权限之一。</summary>
    private static PortalHostBridgeResult? TryParsePermissionRequest
    (
        ReadOnlyMemory<byte> body,
        out string? permission
    )
    {
        permission = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? rawPermission = null;
            var hasPermission = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                if (!string.Equals(property.Name, "permission", StringComparison.Ordinal))
                    return InvalidFieldResult("请求包含未知字段。");
                hasPermission = true;
                if (property.Value.ValueKind != JsonValueKind.String)
                    return InvalidFieldResult("permission 必须是字符串。");
                rawPermission = property.Value.GetString();
            }

            if (!hasPermission || rawPermission is null || !AllowedPermissionTargets.Contains(rawPermission))
                return InvalidFieldResult("缺少 permission 字段或其取值不在白名单内。");
            permission = rawPermission;
            return null;
        }
    }

    /// <summary>解析远程 SSH 主机新增或更新请求：严格校验主机各字段类型、长度、取值与端口范围。</summary>
    private static PortalHostBridgeResult? TryParseRemoteHostUpsert
    (
        ReadOnlyMemory<byte> body,
        out PortalRemoteHostUpsertRequest? request
    )
    {
        request = null;
        if (!TryParseJsonObject(body, out var document, out var parseError)) return parseError;
        using (document)
        {
            string? id = null;
            var label = string.Empty;
            string? host = null;
            int? port = null;
            string? user = null;
            int? dshPort = null;
            var hasHost = false;
            var hasPort = false;
            var hasUser = false;
            var hasDshPort = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document!.RootElement.EnumerateObject())
            {
                if (!seenFields.Add(property.Name)) return InvalidFieldResult("请求包含重复字段。");
                switch (property.Name)
                {
                    case "id":
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            id = null;
                            break;
                        }

                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("id 必须是字符串或 null。");
                        var rawId = property.Value.GetString();
                        if (string.IsNullOrEmpty(rawId))
                        {
                            id = null;
                            break;
                        }

                        if (!IsValidAsciiId(rawId))
                            return InvalidFieldResult("id 必须是 1 到 64 位字母、数字、连字符或下划线。");
                        id = rawId;
                        break;
                    case "label":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("label 必须是字符串。");
                        var rawLabel = property.Value.GetString();
                        if (rawLabel is null || ContainsControlCharacter(rawLabel))
                            return InvalidFieldResult("label 不能包含控制字符。");
                        var trimmedLabel = rawLabel.Trim();
                        if (trimmedLabel.Length > 128)
                            return InvalidFieldResult("label 长度不能超过 128。");
                        label = trimmedLabel;
                        break;
                    case "host":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("host 必须是字符串。");
                        var rawHost = property.Value.GetString();
                        if (rawHost is null || rawHost.Length == 0 || rawHost.Length > 253 ||
                            ContainsWhitespaceOrControl(rawHost))
                            return InvalidFieldResult("host 必须是不超过 253 字符且不含空白的主机名。");
                        hasHost = true;
                        host = rawHost;
                        break;
                    case "port":
                        if (!TryReadStrictInt(property.Value, 1, 65535, out var portValue))
                            return InvalidFieldResult("port 必须是 1 到 65535 的整数。");
                        hasPort = true;
                        port = portValue;
                        break;
                    case "user":
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return InvalidFieldResult("user 必须是字符串。");
                        var rawUser = property.Value.GetString();
                        if (rawUser is null || rawUser.Length == 0 || rawUser.Length > 128 ||
                            ContainsWhitespaceOrControl(rawUser))
                            return InvalidFieldResult("user 必须是 1 到 128 字符且不含空白的字符串。");
                        hasUser = true;
                        user = rawUser;
                        break;
                    case "dshPort":
                        if (!TryReadStrictInt(property.Value, 1, 65535, out var dshPortValue))
                            return InvalidFieldResult("dshPort 必须是 1 到 65535 的整数。");
                        hasDshPort = true;
                        dshPort = dshPortValue;
                        break;
                    default:
                        return InvalidFieldResult("请求包含未知字段。");
                }
            }

            if (!hasHost) return InvalidFieldResult("缺少 host 字段。");
            if (!hasPort) return InvalidFieldResult("缺少 port 字段。");
            if (!hasUser) return InvalidFieldResult("缺少 user 字段。");
            if (!hasDshPort) return InvalidFieldResult("缺少 dshPort 字段。");
            request = new PortalRemoteHostUpsertRequest
            (
                id,
                label,
                host!,
                port!.Value,
                user!,
                dshPort!.Value
            );
            return null;
        }
    }

    /// <summary>校验 1 到 64 位的 ASCII 标识：仅允许字母、数字、连字符与下划线。</summary>
    private static bool IsValidAsciiId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64) return false;
        foreach (var character in value)
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return false;
        return true;
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var character in value)
            if (char.IsControl(character))
                return true;
        return false;
    }

    private static bool ContainsWhitespaceOrControl(string value)
    {
        foreach (var character in value)
            if (char.IsWhiteSpace(character) || char.IsControl(character))
                return true;
        return false;
    }

    /// <summary>
    ///     校验绝对地址：必须是给定方案之一、主机非空、不含空白或控制字符、反斜杠与用户凭据信息。
    /// </summary>
    private static bool TryValidateUrl(string candidate, HashSet<string> allowedSchemes)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (ContainsWhitespaceOrControl(candidate) || candidate.Contains('\\') || candidate.Contains('@'))
            return false;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return false;
        if (!allowedSchemes.Contains(uri.Scheme)) return false;
        if (string.IsNullOrEmpty(uri.Host)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        return true;
    }

    /// <summary>严格读取 JSON 整数：仅接受整数字面量，拒绝字符串、布尔、小数与超出范围的值。</summary>
    private static bool TryReadStrictInt(JsonElement value, int minValue, int maxValue, out int result)
    {
        result = 0;
        if (value.ValueKind != JsonValueKind.Number) return false;
        if (!value.TryGetInt32(out var parsed)) return false;
        if (parsed < minValue || parsed > maxValue) return false;
        result = parsed;
        return true;
    }

    private static bool TryReadBoolean(JsonElement value, out bool result)
    {
        if (value.ValueKind == JsonValueKind.True)
        {
            result = true;
            return true;
        }

        if (value.ValueKind == JsonValueKind.False)
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }
}
