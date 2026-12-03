#region

using DshMobile.Agent.Domain;
using System.Text.Json;
using System.Text.Json.Serialization;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     <c>sduiDescribe/describe</c> 的请求参数（ADR-0038 B2）：只查询一个 npm 包的公开契约。
/// </summary>
public sealed record SduiDescribeRequest(string PackageName);

/// <summary>
///     Live SDUI 的发现声明：由插件原生服务或 <c>@dshmobile/sdui-adapters</c> 在
///     <c>sduiDescribe/describe</c> 响应中可选提供。
/// </summary>
/// <param name="Namespace">插件自身的 Live 命名空间，必须通过扩展 RPC 白名单。</param>
/// <param name="ProtocolVersion">Live 协议版本，当前只接受 1。</param>
/// <param name="InitialRoute">打开面板时的初始路由，必须以 <c>/</c> 开头。</param>
public sealed record SduiLiveDiscoveryDescriptor(
    string Namespace,
    int ProtocolVersion,
    string InitialRoute);

/// <summary>
///     Host 侧 <c>sduiDescribe/describe</c> 的响应（契约协议 v1）。
///     字段与 <c>runtime-bundle/plugins/dshmobile-sdui-describe</c> 的 JSON 一一对应；
///     缺失 JSON Schema 的参数只带 <see cref="SduiParameterContract.JsonSchemaError" /> 并标记
///     <see cref="SduiParameterContract.Opaque" />。
/// </summary>
public sealed class SduiDescribeResult
{
    /// <summary>契约协议版本，当前只接受 1。</summary>
    public int SchemaVersion { get; init; }

    /// <summary>被查询的 npm 包名。</summary>
    public string Package { get; init; } = string.Empty;

    /// <summary>插件版本（Host 未提供时为空）。</summary>
    public string? Version { get; init; }

    /// <summary>公开端点契约。</summary>
    public IReadOnlyList<SduiEndpointContract> Endpoints { get; init; } = [];

    /// <summary>活动中的 Cordis service key，仅用于诊断。</summary>
    public IReadOnlyList<string>? Services { get; init; }

    /// <summary>
    /// 可选的 Live SDUI 发现声明；缺失或非法时视为不支持 Live。
    /// </summary>
    public SduiLiveDiscoveryDescriptor? LiveSdui { get; init; }

    /// <summary>稳定诊断码（如 <c>package_not_active</c>）；空表示契约完整。</summary>
    public IReadOnlyList<string>? Diagnostics { get; init; }

    /// <summary>响应是否因 512 KiB 上限被截断。</summary>
    public bool Truncated { get; init; }
}

/// <summary>一个公开端点的契约：命名空间、方法名、参数与结果 JSON Schema。</summary>
public sealed class SduiEndpointContract
{
    /// <summary>Wire 命名空间（Cordis service key）。</summary>
    public string Namespace { get; init; } = string.Empty;

    /// <summary>Wire 方法名（与导出方法同名）。</summary>
    public string Method { get; init; } = string.Empty;

    /// <summary>导出方法名；与 <see cref="Method" /> 相同时可省略。</summary>
    public string? ExportName { get; init; }

    /// <summary>源码 JSDoc 摘要。</summary>
    public string? Description { get; init; }

    /// <summary>有序业务参数。</summary>
    public IReadOnlyList<SduiParameterContract> Parameters { get; init; } = [];

    /// <summary>结果 JSON Schema；不可无损投影时为 <see langword="null" />。</summary>
    public JsonElement? Result { get; init; }

    /// <summary>结果 JSON Schema 缺失的原因。</summary>
    public string? ResultSchemaError { get; init; }
}

/// <summary>一个端点参数的契约。</summary>
public sealed class SduiParameterContract
{
    /// <summary>源码参数名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Wire 字段名（args 对象的键）。</summary>
    public string Wire { get; init; } = string.Empty;

    /// <summary><c>json</c> 或 <c>lookup</c>；lookup 参数由 Host 侧身份注入，不可用于表单。</summary>
    public string Source { get; init; } = SduiParameterSources.Json;

    /// <summary>是否必填。</summary>
    public bool Required { get; init; }

    /// <summary>JSON Schema 缺失时为真：不得用于强类型表单或试跑。</summary>
    public bool Opaque { get; init; }

    /// <summary>参数 JSDoc 摘要。</summary>
    public string? Description { get; init; }

    /// <summary>参数的 JSON Schema；缺失时为 <see langword="null" />。</summary>
    public JsonElement? JsonSchema { get; init; }

    /// <summary>参数 JSON Schema 缺失的原因。</summary>
    public string? JsonSchemaError { get; init; }
}

/// <summary>参数来源常量。</summary>
public static class SduiParameterSources
{
    public const string Json = "json";
    public const string Lookup = "lookup";
}

/// <summary>
///     派生器的统一中间模型（ADR-0038 决策 2）：<c>describe</c> RPC 与（后续）<c>.d.ts</c> 解析
///     都规整到本模型，派生规则只依赖这里，不再区分输入来源。
/// </summary>
public sealed class PluginContract
{
    /// <summary>契约协议版本。</summary>
    public int SchemaVersion { get; init; }

    /// <summary>npm 包名。</summary>
    public string Package { get; init; } = string.Empty;

    /// <summary>插件版本（可空）。</summary>
    public string? Version { get; init; }

    /// <summary>规整后的端点契约。</summary>
    public IReadOnlyList<PluginContractEndpoint> Endpoints { get; init; } = [];

    /// <summary>规范化后的 Live SDUI 发现声明；缺失或非法时为 <see langword="null"/>。</summary>
    public SduiLiveDiscoveryDescriptor? LiveSdui { get; init; }

    /// <summary>契约诊断码。</summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    /// <summary>Host 是否因大小上限截断了契约。</summary>
    public bool Truncated { get; init; }

    /// <summary>
    ///     把 describe 响应规整为派生输入：丢弃非法/不可调用的端点与参数，绝不补造缺失的 Schema。
    /// </summary>
    /// <param name="describe">Host 返回的契约；为空表示 describe 不可用。</param>
    /// <param name="fallbackPackage">Host 未回传包名时使用的目标包名。</param>
    /// <param name="fallbackVersion">Host 未回传版本时使用的目标版本。</param>
    public static PluginContract FromDescribe
    (
        SduiDescribeResult? describe,
        string fallbackPackage,
        string? fallbackVersion = null
    )
    {
        var packageName = !string.IsNullOrWhiteSpace(describe?.Package)
                              ? describe.Package.Trim()
                              : fallbackPackage;
        if (describe is null)
            return new PluginContract
            {
                SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
                Package = packageName,
                Version = fallbackVersion,
                Diagnostics = ["package_not_instrumented"]
            };

        var liveSdui = describe.LiveSdui;
        var normalizedLiveSdui = liveSdui is not null &&
                                 PluginSduiValidator.ValidateLiveDiscovery(liveSdui).IsValid
            ? new SduiLiveDiscoveryDescriptor(
                liveSdui.Namespace.Trim(),
                liveSdui.ProtocolVersion,
                liveSdui.InitialRoute.Trim())
            : null;

        var endpoints = new List<PluginContractEndpoint>();
        foreach (var endpoint in describe.Endpoints ?? [])
        {
            if (endpoint is null ||
                !IsSafeSegment(endpoint.Namespace) ||
                !IsSafeSegment(endpoint.Method))
                // 端点名无法无损放进 SDUI 绑定路径/端点字符串：跳过而不是改写。
                continue;

            // 端点必须能通过扩展 RPC 白名单（保留命名空间、两段式、无控制字符），否则派生出来的
            // sources/actions 一定过不了 PluginSduiValidator。
            if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint
                    (
                     string.Concat(endpoint.Namespace, "/", endpoint.Method)
                    ))
                continue;

            var parameters = new List<PluginContractParameter>();
            foreach (var parameter in endpoint.Parameters ?? [])
            {
                if (parameter is null) continue;

                var wire = !string.IsNullOrWhiteSpace(parameter.Wire) ? parameter.Wire.Trim() : parameter.Name?.Trim();
                if (string.IsNullOrWhiteSpace(wire)) continue;

                parameters.Add
                    (
                     new PluginContractParameter
                     {
                         Name = string.IsNullOrWhiteSpace(parameter.Name) ? wire : parameter.Name.Trim(),
                         Wire = wire,
                         Source = string.Equals(parameter.Source, SduiParameterSources.Lookup, StringComparison.Ordinal)
                                      ? SduiParameterSources.Lookup
                                      : SduiParameterSources.Json,
                         Required = parameter.Required,
                         Opaque = parameter.Opaque || parameter.JsonSchema is not { ValueKind: JsonValueKind.Object },
                         Description = NormalizeText(parameter.Description, 240),
                         JsonSchema = parameter.JsonSchema is { ValueKind: JsonValueKind.Object } schema
                                          ? schema.Clone()
                                          : null,
                         JsonSchemaError = NormalizeText(parameter.JsonSchemaError, 240)
                     }
                    );
            }

            endpoints.Add
                (
                 new PluginContractEndpoint
                 {
                     Namespace = endpoint.Namespace.Trim(),
                     Method = endpoint.Method.Trim(),
                     Description = NormalizeText(endpoint.Description, 240),
                     Parameters = parameters,
                     Result = endpoint.Result is { ValueKind: JsonValueKind.Object } result ? result.Clone() : null,
                     ResultSchemaError = NormalizeText(endpoint.ResultSchemaError, 240)
                 }
                );
        }

        return new PluginContract
        {
            SchemaVersion = describe.SchemaVersion == 0
                                ? PluginSduiValidator.CurrentSchemaVersion
                                : describe.SchemaVersion,
            Package = packageName,
            Version = !string.IsNullOrWhiteSpace(describe.Version) ? describe.Version.Trim() : fallbackVersion,
            Endpoints = endpoints,
            LiveSdui = normalizedLiveSdui,
            Diagnostics = (describe.Diagnostics ?? [])
                         .Where(diagnostic => !string.IsNullOrWhiteSpace(diagnostic))
                         .Select(diagnostic => diagnostic.Trim())
                         .ToArray(),
            Truncated = describe.Truncated
        };
    }

    private static string? NormalizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static bool IsSafeSegment(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
               value.Length <= PluginRpcEndpointValidator.MaxSegmentLength &&
               value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
    }
}

/// <summary>规整后的端点契约。</summary>
public sealed class PluginContractEndpoint
{
    /// <summary>Wire 命名空间。</summary>
    public string Namespace { get; init; } = string.Empty;

    /// <summary>Wire 方法名。</summary>
    public string Method { get; init; } = string.Empty;

    /// <summary>JSDoc 摘要。</summary>
    public string? Description { get; init; }

    /// <summary>有序业务参数。</summary>
    public IReadOnlyList<PluginContractParameter> Parameters { get; init; } = [];

    /// <summary>结果 JSON Schema。</summary>
    public JsonElement? Result { get; init; }

    /// <summary>结果 JSON Schema 缺失原因。</summary>
    public string? ResultSchemaError { get; init; }

    /// <summary>完整 RPC 端点（<c>namespace/method</c>）。</summary>
    [JsonIgnore]
    public string Endpoint => string.Concat(Namespace, "/", Method);
}

/// <summary>规整后的端点参数契约。</summary>
public sealed class PluginContractParameter
{
    /// <summary>源码参数名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Wire 字段名。</summary>
    public string Wire { get; init; } = string.Empty;

    /// <summary><c>json</c> 或 <c>lookup</c>。</summary>
    public string Source { get; init; } = SduiParameterSources.Json;

    /// <summary>是否必填。</summary>
    public bool Required { get; init; }

    /// <summary>JSON Schema 是否缺失。</summary>
    public bool Opaque { get; init; }

    /// <summary>参数 JSDoc 摘要。</summary>
    public string? Description { get; init; }

    /// <summary>参数 JSON Schema。</summary>
    public JsonElement? JsonSchema { get; init; }

    /// <summary>JSON Schema 缺失原因。</summary>
    public string? JsonSchemaError { get; init; }
}
