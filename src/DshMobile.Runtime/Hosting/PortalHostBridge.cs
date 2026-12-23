#region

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
    PortalWorkspaceSummary Workspace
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

    // 统一序列化选项：输出驼峰字段名并省略空值，保证页面层只看到稳定结构。
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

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
        return JsonSerializer.SerializeToUtf8Bytes(result, SerializerOptions);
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

    /// <summary>
    ///     判断目标是否为白名单 GET 路由。兼容仅路径、origin-form 请求目标与完整本机回环 http(s) 地址，
    ///     统一按路径部分做精确匹配；任何查询串、片段、百分号编码或非法字符都拒绝。
    /// </summary>
    public static bool IsAllowedGetPath(string path)
    {
        var normalizedPath = NormalizeRoutePath(path);
        return normalizedPath is StatePath or WorkspaceSummaryPath;
    }

    /// <summary>
    ///     判断目标是否为白名单 POST 路由。兼容仅路径、origin-form 请求目标与完整本机回环 http(s) 地址，
    ///     统一按路径部分做精确匹配；任何查询串、片段、百分号编码或非法字符都拒绝。
    /// </summary>
    public static bool IsAllowedPostPath(string path)
    {
        var normalizedPath = NormalizeRoutePath(path);
        return normalizedPath is PrefsPath or SandboxProbePath or OpenNativePath or WorkspaceImportPath
            or WorkspaceActionPath;
    }

    /// <summary>判断目标是否属于七条已知宿主桥接路由之一（不区分其允许的请求方法）。</summary>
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
        var isGetPath = normalizedPath is StatePath or WorkspaceSummaryPath;
        var isPostPath = normalizedPath is PrefsPath or SandboxProbePath or OpenNativePath or WorkspaceImportPath
            or WorkspaceActionPath;
        if (!isGetPath && !isPostPath) return NotFoundResult();

        var expectedMethod = isGetPath ? "GET" : "POST";
        if (!string.Equals(method, expectedMethod, StringComparison.Ordinal)) return MethodNotAllowedResult();
        if (body.Length > MaxRequestBodyBytes) return BodyTooLargeResult();
        if (handler is null) return NotFoundResult();

        try
        {
            if (isGetPath)
                return string.Equals(normalizedPath, StatePath, StringComparison.Ordinal)
                    ? await handler.GetStateAsync(cancellationToken).ConfigureAwait(false)
                    : await handler.GetWorkspaceSummaryAsync(cancellationToken).ConfigureAwait(false);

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
