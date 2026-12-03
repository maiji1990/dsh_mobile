using System.Text.Json;
using System.Text.RegularExpressions;
using DshMobile.Agent.Domain;

namespace DshMobile.Agent.Sdui;

/// <summary>SDUI 文档校验结果：失败时携带全部可展示的中文错误原因，绝不放行部分合法文档。</summary>
public sealed record SduiValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    /// <summary>校验通过的共享结果。</summary>
    public static SduiValidationResult Success { get; } = new(true, []);

    /// <summary>由错误列表构造失败结果；空列表仍视为失败，避免“零错误却拒绝”语义混乱。</summary>
    public static SduiValidationResult Failure(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new SduiValidationResult(false, errors.Count == 0 ? ["SDUI 文档校验失败。"] : errors);
    }
}

/// <summary>
/// 插件 SDUI 文档的安全校验器（Slice 1B）：在渲染与执行任何动作之前，
/// 对版本、包名、节点数量、RPC 端点白名单、绑定路径、模板生成器、外链协议与刷新间隔做 fail-closed 校验。
/// </summary>
public static partial class PluginSduiValidator
{
    /// <summary>当前协议版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>允许的标签页数量上限。</summary>
    public const int MaxTabs = 8;

    /// <summary>整份文档允许的区块总数上限。</summary>
    public const int MaxBlocksPerDocument = 64;

    /// <summary>允许的数据源数量上限。</summary>
    public const int MaxSources = 16;

    /// <summary>允许的动作数量上限。</summary>
    public const int MaxActions = 32;

    /// <summary>自动刷新间隔下限（秒），防止把插件 RPC 当作高频轮询通道。</summary>
    public const int MinRefreshIntervalSec = 15;

    // ADR-0046：对话插件槽（Chat Plugin Slots）的硬上限与长度约束。

    /// <summary>状态胶囊刷新间隔下限（秒），防止对话页把第三方 RPC 当作高频轮询通道。</summary>
    public const int MinChatPillRefreshIntervalSec = 60;

    /// <summary>单插件状态胶囊上限；聚合层全局最多展示 3 个。</summary>
    public const int MaxChatStatusPillsPerPlugin = 3;

    /// <summary>单插件快捷托盘动作上限；聚合层全局最多展示 4 个。</summary>
    public const int MaxChatComposerActionsPerPlugin = 2;

    /// <summary>单插件时间线工具富卡片渲染器上限。</summary>
    public const int MaxChatToolRenderersPerPlugin = 4;

    /// <summary>单个工具富卡片的静态键值行上限。</summary>
    public const int MaxChatToolRendererItems = 6;

    /// <summary>单个插件 ChatSlots 所有声明项的总上限（3 胶囊 + 2 动作 + 4 渲染器）。</summary>
    public const int MaxChatSlotsItemsPerPlugin =
        MaxChatStatusPillsPerPlugin + MaxChatComposerActionsPerPlugin + MaxChatToolRenderersPerPlugin;

    /// <summary>状态胶囊标签最大长度。</summary>
    public const int MaxChatPillLabelLength = 24;

    /// <summary>状态胶囊单位最大长度。</summary>
    public const int MaxChatPillUnitLength = 16;

    /// <summary>快捷托盘动作 ID 最大长度。</summary>
    public const int MaxChatComposerActionIdLength = 32;

    /// <summary>快捷托盘按钮文本最大长度。</summary>
    public const int MaxChatComposerLabelLength = 20;

    /// <summary>斜杠命令最大长度（含前导 <c>/</c>）。</summary>
    public const int MaxChatComposerCommandLength = 120;

    /// <summary>工具名匹配模式最大长度。</summary>
    public const int MaxChatToolPatternLength = 80;

    /// <summary>工具富卡片标题最大长度。</summary>
    public const int MaxChatToolTitleLength = 40;

    /// <summary>工具富卡片行标签最大长度。</summary>
    public const int MaxChatToolItemLabelLength = 24;

    /// <summary>标签页 ID 最大长度（用于胶囊与快捷动作的跳转目标）。</summary>
    public const int MaxChatTabIdLength = 64;

    /// <summary>绑定路径根命名空间白名单。</summary>
    private static readonly HashSet<string> AllowedBindRoots = new(StringComparer.Ordinal)
    {
        "sources",
        "ui",
        "item",
        "form",
        "result",
    };

    private static readonly HashSet<string> AllowedBlockTypes = new(StringComparer.Ordinal)
    {
        SduiBlockTypes.StatusBanner,
        SduiBlockTypes.MetricGrid,
        SduiBlockTypes.QuotaBar,
        SduiBlockTypes.KeyValueList,
        SduiBlockTypes.SegmentedSwitch,
        SduiBlockTypes.ListSection,
        SduiBlockTypes.ActionBar,
        SduiBlockTypes.ExternalLink,
        SduiBlockTypes.SettingsBridge,
    };

    private static readonly HashSet<string> AllowedActionKinds = new(StringComparer.Ordinal)
    {
        SduiActionKinds.Rpc,
        SduiActionKinds.SettingsMutate,
        SduiActionKinds.OpenForm,
        SduiActionKinds.OpenUrl,
        SduiActionKinds.RefreshSources,
        SduiActionKinds.SetUiState,
        SduiActionKinds.LiveDispatch,
    };

    private static readonly HashSet<string> AllowedLiveOutcomes = new(StringComparer.Ordinal)
    {
        LiveSduiOutcomes.Ok,
        LiveSduiOutcomes.ValidationError,
        LiveSduiOutcomes.Conflict,
        LiveSduiOutcomes.Error,
    };

    private static readonly HashSet<string> AllowedLiveEffectKinds = new(StringComparer.Ordinal)
    {
        LiveSduiEffectKinds.Replace,
        LiveSduiEffectKinds.Push,
        LiveSduiEffectKinds.Pop,
        LiveSduiEffectKinds.PopAndRefresh,
        LiveSduiEffectKinds.Noop,
    };

    private static readonly HashSet<string> AllowedFieldTypes = new(StringComparer.Ordinal)
    {
        SduiFormFieldTypes.Text,
        SduiFormFieldTypes.SecretInput,
        SduiFormFieldTypes.Password,
        SduiFormFieldTypes.Number,
        SduiFormFieldTypes.Select,
        SduiFormFieldTypes.Bool,
    };

    private static readonly HashSet<string> AllowedGeneratorKinds = new(StringComparer.Ordinal)
    {
        "hex32",
        "uuid",
    };

    private static readonly HashSet<string> AllowedValueFormats = new(StringComparer.Ordinal)
    {
        SduiValueFormats.Plain,
        SduiValueFormats.Number,
        SduiValueFormats.MicroCentsUsd,
        SduiValueFormats.RelativeTime,
    };

    private static readonly HashSet<string> AllowedChatPillTones = new(StringComparer.Ordinal)
    {
        SduiChatPillTones.Info,
        SduiChatPillTones.Success,
        SduiChatPillTones.Warn,
        SduiChatPillTones.Danger,
        SduiChatPillTones.Neutral,
    };

    private static readonly HashSet<string> AllowedChatComposerActionKinds = new(StringComparer.Ordinal)
    {
        SduiChatComposerActionKinds.OpenPanel,
        SduiChatComposerActionKinds.SlashCommand,
    };

    [GeneratedRegex(@"^(sources|ui|item|form|result)(\.[A-Za-z0-9_-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex BindPathRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ChatComposerActionIdRegex();

    /// <summary>
    /// 校验整份静态 SDUI 文档。等价于 <c>Validate(document, allowLiveContext: false)</c>。
    /// </summary>
    public static SduiValidationResult Validate(PluginSduiDocument? document) =>
        Validate(document, allowLiveContext: false);

    /// <summary>
    /// 校验整份 SDUI 文档。返回全部失败原因，便于诊断页一次性展示；任何一条失败即 <see cref="SduiValidationResult.IsValid"/> = false。
    /// </summary>
    /// <param name="document">待校验文档。</param>
    /// <param name="allowLiveContext">
    /// 为 <see langword="true"/> 时允许 Live 专属的 <c>inline</c> 数据源与 <c>live_dispatch</c> 动作；
    /// 静态清单、缓存与派生文档必须传 <see langword="false"/>。
    /// </param>
    public static SduiValidationResult Validate(PluginSduiDocument? document, bool allowLiveContext)
    {
        var errors = new List<string>();
        if (document is null)
        {
            return SduiValidationResult.Failure(["SDUI 文档内容为空。"]);
        }

        if (document.SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add($"schemaVersion 必须为 {CurrentSchemaVersion}，实际为 {document.SchemaVersion}。");
        }

        if (!PluginPackageValidator.IsValidPackageName(document.PluginPackage))
        {
            errors.Add("pluginPackage 不是合法的 npm 包名。");
        }

        if (string.IsNullOrWhiteSpace(document.Title))
        {
            errors.Add("title 不能为空。");
        }

        var tabs = document.Tabs ?? [];
        if (tabs.Count is < 1 or > MaxTabs)
        {
            errors.Add($"tabs 数量必须为 1..{MaxTabs}，实际为 {tabs.Count}。");
        }

        var sources = document.Sources ?? [];
        if (sources.Count > MaxSources)
        {
            errors.Add($"sources 数量不能超过 {MaxSources}，实际为 {sources.Count}。");
        }

        var actions = document.Actions ?? [];
        if (actions.Count > MaxActions)
        {
            errors.Add($"actions 数量不能超过 {MaxActions}，实际为 {actions.Count}。");
        }

        ValidateSources(sources, allowLiveContext, errors);
        ValidateActions(actions, allowLiveContext, errors);
        ValidateTabs(tabs, errors);
        ValidateInteractiveSources(sources, actions, tabs, allowLiveContext, errors);

        // ADR-0046 C1–C8：只在文档显式声明 ChatSlots 时执行，旧文档与旧缓存完全不受影响。
        if (document.ChatSlots is { } chatSlots)
        {
            ValidateChatSlots(chatSlots, sources, tabs, errors);
        }

        return errors.Count == 0 ? SduiValidationResult.Success : SduiValidationResult.Failure(errors);
    }

    /// <summary>
    /// L3：校验 Live 发现声明。命名空间必须能作为扩展 RPC 的一段，且
    /// <c>&lt;namespace&gt;/render</c> 必须通过全部扩展端点白名单与保留命名空间过滤。
    /// </summary>
    public static SduiValidationResult ValidateLiveDiscovery(SduiLiveDiscoveryDescriptor? discovery)
    {
        if (discovery is null)
        {
            return SduiValidationResult.Failure(["Live 发现声明为空。"]);
        }

        var errors = new List<string>();
        if (discovery.ProtocolVersion != LiveSduiDiagnostics.ProtocolVersion)
        {
            errors.Add(
                $"liveSdui.protocolVersion 必须为 {LiveSduiDiagnostics.ProtocolVersion}，实际为 {discovery.ProtocolVersion}。");
        }

        var liveNamespace = discovery.Namespace?.Trim();
        if (string.IsNullOrWhiteSpace(liveNamespace) || !IsSafeLiveNamespace(liveNamespace))
        {
            errors.Add("liveSdui.namespace 必须为非空的安全命名空间段。");
        }
        else if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(
                     string.Concat(liveNamespace, "/render")))
        {
            errors.Add($"liveSdui.namespace 不是允许的插件扩展命名空间：{liveNamespace}。");
        }

        AppendErrors(errors, ValidateLiveRoute(discovery.InitialRoute));
        return errors.Count == 0 ? SduiValidationResult.Success : SduiValidationResult.Failure(errors);
    }

    /// <summary>
    /// L4：校验 Live 路由。必须以 <c>/</c> 开头，长度 1..128，仅允许
    /// <c>[A-Za-z0-9/_.-]</c>，且不得包含 <c>..</c>、控制字符或空白。
    /// </summary>
    public static SduiValidationResult ValidateLiveRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return SduiValidationResult.Failure(["Live 路由不能为空。"]);
        }

        var errors = new List<string>();
        if (!route.StartsWith('/'))
        {
            errors.Add("Live 路由必须以 / 开头。");
        }
        if (route.Length is < 1 or > LiveSduiDiagnostics.MaxRouteLength)
        {
            errors.Add(
                $"Live 路由长度必须为 1..{LiveSduiDiagnostics.MaxRouteLength}，实际为 {route.Length}。");
        }
        if (route.Contains("..", StringComparison.Ordinal))
        {
            errors.Add("Live 路由不得包含 ..。");
        }

        for (var index = 1; index < route.Length; index++)
        {
            if (char.IsWhiteSpace(route[index]) && char.IsWhiteSpace(route[index - 1]))
            {
                errors.Add("Live 路由不得包含连续空白。");
                break;
            }
        }

        foreach (var character in route)
        {
            if (char.IsControl(character))
            {
                errors.Add("Live 路由不得包含控制字符。");
                break;
            }

            if (char.IsWhiteSpace(character))
            {
                errors.Add("Live 路由不得包含空白。");
                break;
            }

            if (!char.IsAsciiLetterOrDigit(character) && character is not ('/' or '_' or '.' or '-'))
            {
                errors.Add($"Live 路由包含非法字符：{character}。");
                break;
            }
        }

        return errors.Count == 0 ? SduiValidationResult.Success : SduiValidationResult.Failure(errors);
    }

    /// <summary>
    /// L5：校验 Live 一屏响应。文档必须完整、包名一致，并以 Live 上下文通过全量 SDUI 校验。
    /// </summary>
    public static SduiValidationResult ValidateLiveScreen(
        LiveSduiScreenResponse? screen,
        string expectedPackage)
    {
        if (screen is null)
        {
            return SduiValidationResult.Failure(["Live screen 响应为空。"]);
        }

        var errors = new List<string>();
        if (screen.ProtocolVersion != LiveSduiDiagnostics.ProtocolVersion)
        {
            errors.Add(
                $"Live screen.protocolVersion 必须为 {LiveSduiDiagnostics.ProtocolVersion}，实际为 {screen.ProtocolVersion}。");
        }

        AppendErrors(errors, ValidateLiveRoute(screen.Route));

        if (string.IsNullOrWhiteSpace(screen.Title))
        {
            errors.Add("Live screen.title 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(screen.StateToken))
        {
            errors.Add("Live screen.stateToken 不能为空。");
        }
        else
        {
            if (screen.StateToken.Length is < 1 or > LiveSduiDiagnostics.MaxStateTokenLength)
            {
                errors.Add(
                    $"Live screen.stateToken 长度必须为 1..{LiveSduiDiagnostics.MaxStateTokenLength}，实际为 {screen.StateToken.Length}。");
            }
            if (ContainsControlCharacter(screen.StateToken))
            {
                errors.Add("Live screen.stateToken 不得包含控制字符。");
            }
        }

        if (screen.Document is null)
        {
            errors.Add("Live screen.document 不能为空。");
        }
        else
        {
            if (!string.Equals(
                    screen.Document.PluginPackage?.Trim(),
                    expectedPackage?.Trim(),
                    StringComparison.Ordinal))
            {
                errors.Add("Live screen.document.pluginPackage 与发现包名不一致。");
            }

            AppendErrors(errors, Validate(screen.Document, allowLiveContext: true));
        }

        return errors.Count == 0 ? SduiValidationResult.Success : SduiValidationResult.Failure(errors);
    }

    /// <summary>
    /// L6：校验 Live dispatch 响应、结果白名单、effect 枚举、路由与可选的下一屏。
    /// </summary>
    public static SduiValidationResult ValidateLiveDispatchResponse(
        LiveSduiDispatchResponse? response,
        string expectedPackage)
    {
        if (response is null)
        {
            return SduiValidationResult.Failure(["Live dispatch 响应为空。"]);
        }

        var errors = new List<string>();
        if (!AllowedLiveOutcomes.Contains(response.Outcome))
        {
            errors.Add($"Live dispatch.outcome 非法：{response.Outcome}。");
        }

        if (response.Effect is { } effect)
        {
            if (!AllowedLiveEffectKinds.Contains(effect.Kind))
            {
                errors.Add($"Live dispatch.effect.kind 非法：{effect.Kind}。");
            }

            var hasRoute = !string.IsNullOrWhiteSpace(effect.Route);
            if (hasRoute)
            {
                AppendErrors(errors, ValidateLiveRoute(effect.Route));
            }

            if (string.Equals(effect.Kind, LiveSduiEffectKinds.Push, StringComparison.Ordinal) && !hasRoute)
            {
                errors.Add("Live dispatch.effect 为 push 时必须提供 route。");
            }

            if (string.Equals(effect.Kind, LiveSduiEffectKinds.Replace, StringComparison.Ordinal) &&
                !hasRoute &&
                effect.Screen is null)
            {
                errors.Add("Live dispatch.effect 为 replace 且未携带 screen 时必须提供 route。");
            }

            if (effect.Screen is not null)
            {
                AppendErrors(errors, ValidateLiveScreen(effect.Screen, expectedPackage));
            }
        }

        return errors.Count == 0 ? SduiValidationResult.Success : SduiValidationResult.Failure(errors);
    }

    /// <summary>
    /// 判断一个 JSON 元素是否存在且不是 JSON null/undefined。
    /// </summary>
    private static bool HasJsonValue(JsonElement? element) =>
        element is { } value &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    /// <summary>
    /// 判断 Live 命名空间是否为安全的一段：字母或数字开头，仅含字母、数字、下划线、点和连字符。
    /// 最终的保留命名空间过滤仍由 <see cref="PluginRpcEndpointValidator"/> 完成。
    /// </summary>
    private static bool IsSafeLiveNamespace(string value)
    {
        if (value.Length is < 1 or > PluginRpcEndpointValidator.MaxSegmentLength ||
            !char.IsAsciiLetterOrDigit(value[0]))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendErrors(List<string> errors, SduiValidationResult result)
    {
        if (!result.IsValid)
        {
            errors.AddRange(result.Errors);
        }
    }

    private static void ValidateSources(
        IReadOnlyList<SduiDataSource> sources,
        bool allowLiveContext,
        List<string> errors)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            var location = $"sources[{index}]";
            if (source is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            if (string.IsNullOrWhiteSpace(source.Id))
            {
                errors.Add($"{location}.id 不能为空。");
            }
            else if (!seenIds.Add(source.Id))
            {
                errors.Add($"{location}.id 重复：{source.Id}。");
            }

            switch (source.Kind)
            {
                case SduiDataSourceKinds.Rpc:
                    if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(source.Endpoint))
                    {
                        errors.Add($"{location}.endpoint 不是允许的插件扩展 RPC 端点：{source.Endpoint}。");
                    }
                    if (HasJsonValue(source.Data))
                    {
                        errors.Add($"{location}.data 只允许出现在 inline 数据源中。");
                    }
                    break;

                case SduiDataSourceKinds.Settings:
                    if (string.IsNullOrWhiteSpace(source.Namespace))
                    {
                        errors.Add($"{location}.namespace 在 settings 数据源中不能为空。");
                    }
                    if (HasJsonValue(source.Data))
                    {
                        errors.Add($"{location}.data 只允许出现在 inline 数据源中。");
                    }
                    break;

                case SduiDataSourceKinds.Inline:
                    ValidateInlineSource(source, location, allowLiveContext, errors);
                    break;

                default:
                    errors.Add($"{location}.kind 非法：{source.Kind}。");
                    break;
            }

            if (source.RefreshIntervalSec is { } interval && interval < MinRefreshIntervalSec)
            {
                errors.Add($"{location}.refreshIntervalSec 必须大于等于 {MinRefreshIntervalSec}，实际为 {interval}。");
            }

            ValidateTemplate(source.ArgsTemplate, $"{location}.argsTemplate", errors);
        }
    }

    /// <summary>
    /// L1：<c>inline</c> 源只允许在 Live 上下文使用，数据必须非空且不超过 128 KiB；
    /// 不得携带 RPC/设置/刷新字段，且必须是自动加载源。
    /// </summary>
    private static void ValidateInlineSource(
        SduiDataSource source,
        string location,
        bool allowLiveContext,
        List<string> errors)
    {
        if (!allowLiveContext)
        {
            errors.Add($"{location}.kind=inline 只允许在 Live 上下文中使用。");
        }

        if (!HasJsonValue(source.Data))
        {
            errors.Add($"{location}.data 在 inline 数据源中不能为空。");
        }
        else
        {
            try
            {
                var dataBytes = JsonSerializer.SerializeToUtf8Bytes(
                    source.Data!.Value,
                    PluginSduiJsonContext.Default.JsonElement);
                if (dataBytes.Length > LiveSduiDiagnostics.MaxInlineDataBytes)
                {
                    errors.Add(
                        $"{location}.data 超过 {LiveSduiDiagnostics.MaxInlineDataBytes} 字节上限，实际为 {dataBytes.Length} 字节。");
                }
            }
            catch (JsonException)
            {
                errors.Add($"{location}.data 不是合法 JSON。");
            }
        }

        if (!string.IsNullOrWhiteSpace(source.Endpoint))
        {
            errors.Add($"{location}.endpoint 不允许出现在 inline 数据源中。");
        }
        if (!string.IsNullOrWhiteSpace(source.Namespace))
        {
            errors.Add($"{location}.namespace 不允许出现在 inline 数据源中。");
        }
        if (source.ArgsTemplate is not null)
        {
            errors.Add($"{location}.argsTemplate 不允许出现在 inline 数据源中。");
        }
        if (source.RefreshIntervalSec is not null)
        {
            errors.Add($"{location}.refreshIntervalSec 不允许出现在 inline 数据源中。");
        }
        if (!source.AutoLoad)
        {
            errors.Add($"{location}.autoLoad 在 inline 数据源中必须为 true。");
        }
    }

    private static void ValidateActions(
        IReadOnlyList<SduiActionSpec> actions,
        bool allowLiveContext,
        List<string> errors)
    {
        for (var index = 0; index < actions.Count; index++)
        {
            var action = actions[index];
            var location = $"actions[{index}]";
            if (action is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            if (string.IsNullOrWhiteSpace(action.Id))
            {
                errors.Add($"{location}.id 不能为空。");
            }

            if (!AllowedActionKinds.Contains(action.Kind))
            {
                errors.Add($"{location}.kind 非法：{action.Kind}。");
                continue;
            }

            if (action.Kind == SduiActionKinds.LiveDispatch)
            {
                ValidateLiveDispatchAction(action, location, allowLiveContext, errors);
            }

            if (action.Kind == SduiActionKinds.Rpc &&
                !PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(action.Endpoint))
            {
                errors.Add($"{location}.endpoint 不是允许的插件扩展 RPC 端点：{action.Endpoint}。");
            }

            if (action.Kind == SduiActionKinds.OpenUrl && !IsAllowedHttpsUrl(action.Url))
            {
                errors.Add($"{location}.url 必须为合法的绝对 https:// URI。");
            }

            if (action.Kind == SduiActionKinds.OpenForm)
            {
                ValidateFormFields(action, location, errors);
            }

            if (!string.IsNullOrWhiteSpace(action.ToastResultBind))
            {
                ValidateBindPath(action.ToastResultBind, $"{location}.toastResultBind", errors);
            }

            ValidateTemplate(action.PayloadTemplate, $"{location}.payloadTemplate", errors);
        }
    }

    /// <summary>
    /// L2：<c>live_dispatch</c> 只允许在 Live 上下文中出现，且不得携带任何本地动作字段。
    /// 动作目标固定为当前 Live 命名空间的 <c>dispatch</c>，因此不接受任意 endpoint/url。
    /// </summary>
    private static void ValidateLiveDispatchAction(
        SduiActionSpec action,
        string location,
        bool allowLiveContext,
        List<string> errors)
    {
        if (!allowLiveContext)
        {
            errors.Add($"{location}.kind=live_dispatch 只允许在 Live 上下文中使用。");
        }

        if (!string.IsNullOrWhiteSpace(action.Endpoint))
        {
            errors.Add($"{location}.endpoint 不允许出现在 live_dispatch 动作中。");
        }
        if (!string.IsNullOrWhiteSpace(action.Url))
        {
            errors.Add($"{location}.url 不允许出现在 live_dispatch 动作中。");
        }
        if (!string.IsNullOrWhiteSpace(action.StateKey))
        {
            errors.Add($"{location}.stateKey 不允许出现在 live_dispatch 动作中。");
        }
        if (action.Fields is not null)
        {
            errors.Add($"{location}.fields 不允许出现在 live_dispatch 动作中。");
        }
        if (!string.IsNullOrWhiteSpace(action.SubmitAction))
        {
            errors.Add($"{location}.submitAction 不允许出现在 live_dispatch 动作中。");
        }
        if (!string.IsNullOrWhiteSpace(action.SubmitSource))
        {
            errors.Add($"{location}.submitSource 不允许出现在 live_dispatch 动作中。");
        }
    }

    private static void ValidateFormFields(SduiActionSpec action, string location, List<string> errors)
    {
        var fields = action.Fields ?? [];
        if (fields.Count == 0)
        {
            errors.Add($"{location}.fields 在 open_form 动作中不能为空。");
            return;
        }

        for (var index = 0; index < fields.Count; index++)
        {
            var field = fields[index];
            var fieldLocation = $"{location}.fields[{index}]";
            if (field is null)
            {
                errors.Add($"{fieldLocation} 为空。");
                continue;
            }

            if (string.IsNullOrWhiteSpace(field.Key))
            {
                errors.Add($"{fieldLocation}.key 不能为空。");
            }
            if (string.IsNullOrWhiteSpace(field.Label))
            {
                errors.Add($"{fieldLocation}.label 不能为空。");
            }
            if (!AllowedFieldTypes.Contains(field.Type))
            {
                errors.Add($"{fieldLocation}.type 非法：{field.Type}。");
            }
            if (field.Type == SduiFormFieldTypes.Select && (field.Options is null || field.Options.Count == 0))
            {
                errors.Add($"{fieldLocation}.options 在 select 字段中不能为空。");
            }
            if (field.MaxLength is <= 0)
            {
                errors.Add($"{fieldLocation}.maxLength 必须为正数。");
            }
        }
    }

    /// <summary>
    /// ADR-0043：`autoLoad=false` 手动源与 `open_form.submitSource` 的 fail-closed 规则。
    /// 旧文档（无手动源/无 submitSource）不受影响。
    /// </summary>
    private static void ValidateInteractiveSources(
        IReadOnlyList<SduiDataSource> sources,
        IReadOnlyList<SduiActionSpec> actions,
        IReadOnlyList<SduiTabSpec> tabs,
        bool allowLiveContext,
        List<string> errors)
    {
        var sourceById = new Dictionary<string, SduiDataSource>(StringComparer.Ordinal);
        var manualIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            if (source is null || string.IsNullOrWhiteSpace(source.Id))
            {
                continue;
            }

            sourceById[source.Id] = source;
            if (source.AutoLoad)
            {
                continue;
            }

            var location = $"sources[{index}]";
            manualIds.Add(source.Id);
            if (!string.Equals(source.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal))
            {
                errors.Add($"{location}.autoLoad=false 仅允许 rpc 数据源，实际为 {source.Kind}。");
            }
            if (source.RefreshIntervalSec is not null)
            {
                errors.Add($"{location}.autoLoad=false 的数据源不能设置 refreshIntervalSec。");
            }
        }

        var actionById = new Dictionary<string, SduiActionSpec>(StringComparer.Ordinal);
        var formActions = new List<(SduiActionSpec Action, string Location)>();
        for (var index = 0; index < actions.Count; index++)
        {
            var action = actions[index];
            if (action is null)
            {
                continue;
            }

            var actionId = action.Id?.Trim();
            if (!string.IsNullOrWhiteSpace(actionId) && !actionById.ContainsKey(actionId))
            {
                actionById[actionId] = action;
            }

            if (!string.Equals(action.Kind, SduiActionKinds.OpenForm, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(action.SubmitSource))
                {
                    errors.Add($"actions[{index}].submitSource 只允许出现在 open_form 动作中。");
                }
                continue;
            }

            formActions.Add((action, $"actions[{index}]"));
        }

        var referencedManualSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (action, location) in formActions)
        {
            var hasAction = !string.IsNullOrWhiteSpace(action.SubmitAction);
            var hasSource = !string.IsNullOrWhiteSpace(action.SubmitSource);
            if (hasAction == hasSource)
            {
                errors.Add($"{location} 必须且只能设置 submitAction 或 submitSource 之一。");
                continue;
            }

            var fieldKeys = ValidateFormFieldSafety(action, location, errors);
            if (!hasSource)
            {
                var targetActionId = action.SubmitAction!.Trim();
                if (!actionById.TryGetValue(targetActionId, out var targetAction))
                {
                    errors.Add($"{location}.submitAction 指向不存在的动作：{targetActionId}。");
                    continue;
                }

                if (string.Equals(targetAction.Kind, SduiActionKinds.OpenForm, StringComparison.Ordinal))
                {
                    errors.Add($"{location}.submitAction 不能指向另一个 open_form 动作：{targetActionId}。");
                    continue;
                }

                if (string.Equals(targetAction.Kind, SduiActionKinds.LiveDispatch, StringComparison.Ordinal) &&
                    !allowLiveContext)
                {
                    errors.Add($"{location}.submitAction 指向的 live_dispatch 动作只允许在 Live 上下文中使用：{targetActionId}。");
                }

                foreach (var formKey in EnumerateFormBinds(targetAction.PayloadTemplate))
                {
                    if (!fieldKeys.Contains(formKey))
                    {
                        errors.Add($"{location} 未声明参数 {formKey}，但动作模板引用了 form.{formKey}。");
                    }
                }

                continue;
            }

            var targetId = action.SubmitSource!.Trim();
            if (!sourceById.TryGetValue(targetId, out var target))
            {
                errors.Add($"{location}.submitSource 指向不存在的数据源：{targetId}。");
                continue;
            }

            if (!string.Equals(target.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal) ||
                target.AutoLoad)
            {
                errors.Add($"{location}.submitSource 必须指向 autoLoad=false 的 rpc 数据源：{targetId}。");
                continue;
            }

            referencedManualSources.Add(targetId);
            var fields = action.Fields ?? [];
            if (fields.Count == 0)
            {
                errors.Add($"{location}.fields 在 submitSource 表单中不能为空。");
            }

            foreach (var formKey in EnumerateFormBinds(target.ArgsTemplate))
            {
                if (!fieldKeys.Contains(formKey))
                {
                    errors.Add($"{location} 未声明参数 {formKey}，但数据源模板引用了 form.{formKey}。");
                }
            }

            if (!TabBindsSource(tabs, action.Id, targetId))
            {
                errors.Add($"{location}.submitSource 的结果没有在同一页签通过 *Bind 展示。");
            }
        }

        foreach (var manualId in manualIds)
        {
            if (!referencedManualSources.Contains(manualId))
            {
                errors.Add($"手动数据源 {manualId} 没有任何 open_form.submitSource 引用。");
            }
        }

        foreach (var source in sources)
        {
            if (source is null || !source.AutoLoad)
            {
                continue;
            }

            foreach (var bind in EnumerateBinds(source.ArgsTemplate))
            {
                if (!bind.StartsWith("sources.", StringComparison.Ordinal))
                {
                    continue;
                }

                var rest = bind["sources.".Length..];
                var dot = rest.IndexOf('.', StringComparison.Ordinal);
                var referencedId = dot < 0 ? rest : rest[..dot];
                if (manualIds.Contains(referencedId))
                {
                    errors.Add($"自动数据源 {source.Id} 不能引用手动数据源 {referencedId}。");
                }
            }
        }
    }

    /// <summary>
    /// 表单字段的通用安全规则：合法键、键唯一、敏感字段类型/默认值、select 选项与默认值一致性。
    /// 返回已声明的字段键，供 <c>submitSource</c> / <c>submitAction</c> 模板引用检查复用。
    /// </summary>
    private static HashSet<string> ValidateFormFieldSafety(
        SduiActionSpec action,
        string location,
        List<string> errors)
    {
        var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in action.Fields ?? [])
        {
            if (field is null)
            {
                continue;
            }

            var fieldLocation = $"{location}.fields[{field.Key}]";
            if (!FieldKeyRegex().IsMatch(field.Key ?? string.Empty))
            {
                errors.Add($"{fieldLocation}.key 必须是合法标识符。");
            }
            else if (!fieldKeys.Add(field.Key))
            {
                errors.Add($"{fieldLocation}.key 重复：{field.Key}。");
            }

            if (!string.Equals(field.Type, SduiFormFieldTypes.Select, StringComparison.Ordinal))
            {
                if (IsSecretFieldName(field.Key) &&
                    field.Type is not (SduiFormFieldTypes.Password or SduiFormFieldTypes.SecretInput))
                {
                    errors.Add($"{fieldLocation} 敏感字段必须使用 password/secret_input。");
                }
            }
            else if (field.Options is not { Count: > 0 })
            {
                errors.Add($"{fieldLocation}.options 在 select 字段中不能为空。");
            }
            else if (field.DefaultValue is not null &&
                     !field.Options.Any(option => string.Equals(option.Value, field.DefaultValue, StringComparison.Ordinal)))
            {
                errors.Add($"{fieldLocation}.defaultValue 必须命中 options。");
            }

            if (field.Type is SduiFormFieldTypes.Password or SduiFormFieldTypes.SecretInput &&
                field.DefaultValue is not null)
            {
                errors.Add($"{fieldLocation} 敏感字段禁止默认值。");
            }
        }

        return fieldKeys;
    }

    /// <summary>
    /// ADR-0046 C1–C8：对话插件槽的 fail-closed 校验。只在 <c>ChatSlots</c> 非空时执行；
    /// 任意一条不满足即整份文档拒绝，绝不渲染部分槽位。
    /// </summary>
    private static void ValidateChatSlots(
        SduiChatSlotsSpec chatSlots,
        IReadOnlyList<SduiDataSource> sources,
        IReadOnlyList<SduiTabSpec> tabs,
        List<string> errors)
    {
        var sourceById = new Dictionary<string, SduiDataSource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (source is not null && !string.IsNullOrWhiteSpace(source.Id))
            {
                sourceById[source.Id] = source;
            }
        }

        var tabIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in tabs)
        {
            if (tab is not null && !string.IsNullOrWhiteSpace(tab.Id))
            {
                tabIds.Add(tab.Id);
            }
        }

        var statusPills = chatSlots.StatusPills ?? [];
        var composerActions = chatSlots.ComposerActions ?? [];
        var toolRenderers = chatSlots.ToolRenderers ?? [];

        // C1：单插件数量上限与 null 元素。旧文档没有 ChatSlots，不会进入本方法。
        if (statusPills.Count > MaxChatStatusPillsPerPlugin)
        {
            errors.Add($"chatSlots.statusPills 数量不能超过 {MaxChatStatusPillsPerPlugin}，实际为 {statusPills.Count}。");
        }
        if (composerActions.Count > MaxChatComposerActionsPerPlugin)
        {
            errors.Add($"chatSlots.composerActions 数量不能超过 {MaxChatComposerActionsPerPlugin}，实际为 {composerActions.Count}。");
        }
        if (toolRenderers.Count > MaxChatToolRenderersPerPlugin)
        {
            errors.Add($"chatSlots.toolRenderers 数量不能超过 {MaxChatToolRenderersPerPlugin}，实际为 {toolRenderers.Count}。");
        }
        if (statusPills.Count + composerActions.Count + toolRenderers.Count > MaxChatSlotsItemsPerPlugin)
        {
            errors.Add($"chatSlots 声明项总数不能超过 {MaxChatSlotsItemsPerPlugin}，实际为 {statusPills.Count + composerActions.Count + toolRenderers.Count}。");
        }

        var pillUniqueness = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < statusPills.Count; index++)
        {
            var pill = statusPills[index];
            var location = $"chatSlots.statusPills[{index}]";
            if (pill is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            ValidateChatStatusPill(pill, location, sourceById, tabIds, pillUniqueness, errors);
        }

        var composerActionIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < composerActions.Count; index++)
        {
            var action = composerActions[index];
            var location = $"chatSlots.composerActions[{index}]";
            if (action is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            ValidateChatComposerAction(action, location, tabIds, composerActionIds, errors);
        }

        var toolPatterns = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < toolRenderers.Count; index++)
        {
            var renderer = toolRenderers[index];
            var location = $"chatSlots.toolRenderers[{index}]";
            if (renderer is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            ValidateChatToolRenderer(renderer, location, toolPatterns, errors);
        }
    }

    /// <summary>C2–C3：状态胶囊必须引用同文档内自动加载的只读 rpc 源，且标签、格式、色调、刷新间隔与 TabId 合法。</summary>
    private static void ValidateChatStatusPill(
        SduiChatStatusPillSpec pill,
        string location,
        Dictionary<string, SduiDataSource> sourceById,
        IReadOnlySet<string> tabIds,
        HashSet<string> pillUniqueness,
        List<string> errors)
    {
        ValidateChatText(pill.Label, $"{location}.label", MaxChatPillLabelLength, errors);

        var sourceId = TryGetChatSourceId(pill.ValueBind);
        if (sourceId is null)
        {
            errors.Add($"{location}.valueBind 必须为 sources.<数据源>.<路径>，实际为：{pill.ValueBind}。");
        }
        else if (!sourceById.TryGetValue(sourceId, out var source))
        {
            errors.Add($"{location}.valueBind 引用的数据源不存在：{sourceId}。");
        }
        else if (!string.Equals(source.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal) || !source.AutoLoad)
        {
            errors.Add($"{location}.valueBind 必须引用 kind=rpc 且 autoLoad=true 的只读数据源：{sourceId}。");
        }
        else
        {
            var uniquenessKey = string.Concat(sourceId, "\u001f", pill.Label?.Trim() ?? string.Empty);
            if (!pillUniqueness.Add(uniquenessKey))
            {
                errors.Add($"{location}.label 与数据源 {sourceId} 的胶囊重复。");
            }
        }

        if (!string.IsNullOrWhiteSpace(pill.ToneBind))
        {
            ValidateChatSourceBind(pill.ToneBind, sourceId, $"{location}.toneBind", errors);
        }

        if (pill.VisibleWhen is { } condition)
        {
            ValidateChatSourceBind(condition.Bind, sourceId, $"{location}.visibleWhen.bind", errors);
        }

        if (pill.Tone is not null)
        {
            if (ContainsControlCharacter(pill.Tone))
            {
                errors.Add($"{location}.tone 不得包含控制字符。");
            }
            if (!AllowedChatPillTones.Contains(pill.Tone.Trim()))
            {
                errors.Add($"{location}.tone 非法：{pill.Tone}。");
            }
        }

        if (pill.Format is not null && !AllowedValueFormats.Contains(pill.Format.Trim()))
        {
            errors.Add($"{location}.format 非法：{pill.Format}。");
        }

        if (pill.Unit is not null)
        {
            if (ContainsControlCharacter(pill.Unit))
            {
                errors.Add($"{location}.unit 不得包含控制字符。");
            }
            if (pill.Unit.Trim().Length > MaxChatPillUnitLength)
            {
                errors.Add($"{location}.unit 长度不能超过 {MaxChatPillUnitLength}，实际为 {pill.Unit.Trim().Length}。");
            }
        }

        if (pill.RefreshIntervalSec is { } interval && interval < MinChatPillRefreshIntervalSec)
        {
            errors.Add($"{location}.refreshIntervalSec 必须大于等于 {MinChatPillRefreshIntervalSec}，实际为 {interval}。");
        }

        if (pill.TabId is not null)
        {
            ValidateChatTabId(pill.TabId, $"{location}.tabId", tabIds, errors);
        }
    }

    /// <summary>C4：快捷托盘动作数量、ID 唯一性、类型白名单、斜杠命令与面板 TabId 引用。</summary>
    private static void ValidateChatComposerAction(
        SduiChatComposerActionSpec action,
        string location,
        IReadOnlySet<string> tabIds,
        HashSet<string> composerActionIds,
        List<string> errors)
    {
        ValidateChatText(action.Label, $"{location}.label", MaxChatComposerLabelLength, errors);

        var actionId = action.Id?.Trim() ?? string.Empty;
        if (actionId.Length == 0)
        {
            errors.Add($"{location}.id 不能为空。");
        }
        else
        {
            if (ContainsControlCharacter(actionId))
            {
                errors.Add($"{location}.id 不得包含控制字符。");
            }
            if (actionId.Length > MaxChatComposerActionIdLength)
            {
                errors.Add($"{location}.id 长度不能超过 {MaxChatComposerActionIdLength}，实际为 {actionId.Length}。");
            }
            if (!ChatComposerActionIdRegex().IsMatch(actionId))
            {
                errors.Add($"{location}.id 只允许字母、数字、下划线、点和连字符。");
            }
            if (!composerActionIds.Add(actionId))
            {
                errors.Add($"{location}.id 重复：{actionId}。");
            }
        }

        if (!AllowedChatComposerActionKinds.Contains(action.Kind))
        {
            errors.Add($"{location}.kind 非法：{action.Kind}。");
            return;
        }

        if (string.Equals(action.Kind, SduiChatComposerActionKinds.OpenPanel, StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(action.Command))
            {
                errors.Add($"{location}.command 在 open_panel 动作中必须为空。");
            }
            if (action.TabId is not null)
            {
                ValidateChatTabId(action.TabId, $"{location}.tabId", tabIds, errors);
            }
            return;
        }

        // slash_command：命令必填、必须以 / 开头、无控制字符且不超过 120 字符；不允许跳转 Tab。
        if (action.TabId is not null)
        {
            errors.Add($"{location}.tabId 只允许出现在 open_panel 动作中。");
        }

        if (string.IsNullOrWhiteSpace(action.Command))
        {
            errors.Add($"{location}.command 在 slash_command 动作中不能为空。");
            return;
        }

        if (!action.Command.StartsWith('/'))
        {
            errors.Add($"{location}.command 必须以 / 开头。");
        }
        if (ContainsControlCharacter(action.Command))
        {
            errors.Add($"{location}.command 不得包含控制字符。");
        }
        if (action.Command.Length > MaxChatComposerCommandLength)
        {
            errors.Add($"{location}.command 长度不能超过 {MaxChatComposerCommandLength}，实际为 {action.Command.Length}。");
        }
        if (action.Command.Length < 2)
        {
            errors.Add($"{location}.command 至少需要一个命令名。");
        }
    }

    /// <summary>C5–C8：工具名模式、标题、条目与可选绑定的 fail-closed 校验，并拒绝重复模式。</summary>
    private static void ValidateChatToolRenderer(
        SduiChatToolRendererSpec renderer,
        string location,
        HashSet<string> toolPatterns,
        List<string> errors)
    {
        ValidateChatText(renderer.ToolNamePattern, $"{location}.toolNamePattern", MaxChatToolPatternLength, errors);

        var pattern = renderer.ToolNamePattern?.Trim() ?? string.Empty;
        if (pattern.Length > 0)
        {
            if (ContainsControlCharacter(pattern) || pattern.Any(char.IsWhiteSpace))
            {
                errors.Add($"{location}.toolNamePattern 不得包含空白或控制字符。");
            }
            if (!IsValidChatToolPattern(pattern))
            {
                errors.Add($"{location}.toolNamePattern 只允许精确工具名或单一尾部 前缀*，禁止纯 *。");
            }
            if (!toolPatterns.Add(pattern))
            {
                errors.Add($"{location}.toolNamePattern 重复：{pattern}。");
            }
        }

        ValidateChatText(renderer.Title, $"{location}.title", MaxChatToolTitleLength, errors);

        var items = renderer.Items ?? [];
        if (items.Count is < 1 or > MaxChatToolRendererItems)
        {
            errors.Add($"{location}.items 数量必须为 1..{MaxChatToolRendererItems}，实际为 {items.Count}。");
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var itemLocation = $"{location}.items[{index}]";
            if (item is null)
            {
                errors.Add($"{itemLocation} 为空。");
                continue;
            }

            ValidateChatText(item.Label, $"{itemLocation}.label", MaxChatToolItemLabelLength, errors);
            ValidateChatResultBind(item.ValueBind, $"{itemLocation}.valueBind", errors);

            if (item.Format is not null && !AllowedValueFormats.Contains(item.Format.Trim()))
            {
                errors.Add($"{itemLocation}.format 非法：{item.Format}。");
            }

            if (item.Unit is not null)
            {
                if (ContainsControlCharacter(item.Unit))
                {
                    errors.Add($"{itemLocation}.unit 不得包含控制字符。");
                }
                if (item.Unit.Trim().Length > MaxChatPillUnitLength)
                {
                    errors.Add($"{itemLocation}.unit 长度不能超过 {MaxChatPillUnitLength}，实际为 {item.Unit.Trim().Length}。");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(renderer.PercentBind))
        {
            ValidateChatResultBind(renderer.PercentBind, $"{location}.percentBind", errors);
        }

        if (!string.IsNullOrWhiteSpace(renderer.StatusBind))
        {
            ValidateChatResultBind(renderer.StatusBind, $"{location}.statusBind", errors);
        }
    }

    /// <summary>解析 <c>sources.&lt;id&gt;.&lt;路径&gt;</c> 中的数据源 ID；不足三段或语法非法时返回 <see langword="null"/>。</summary>
    private static string? TryGetChatSourceId(string? bindPath)
    {
        if (string.IsNullOrWhiteSpace(bindPath) || !BindPathRegex().IsMatch(bindPath))
        {
            return null;
        }

        var segments = bindPath.Split('.');
        return segments.Length >= 3 && string.Equals(segments[0], "sources", StringComparison.Ordinal)
            ? segments[1]
            : null;
    }

    private static void ValidateChatSourceBind(
        string? bindPath,
        string? expectedSourceId,
        string location,
        List<string> errors)
    {
        if (expectedSourceId is null)
        {
            errors.Add($"{location} 必须为 sources.<数据源>.<路径>。");
            return;
        }

        var boundSourceId = TryGetChatSourceId(bindPath);
        if (boundSourceId is null)
        {
            errors.Add($"{location} 必须为 sources.<数据源>.<路径>，实际为：{bindPath}。");
            return;
        }

        if (!string.Equals(boundSourceId, expectedSourceId, StringComparison.Ordinal))
        {
            errors.Add($"{location} 必须与 valueBind 引用同一数据源 {expectedSourceId}，实际为 {boundSourceId}。");
        }
    }

    private static void ValidateChatResultBind(string? bindPath, string location, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(bindPath) ||
            !BindPathRegex().IsMatch(bindPath) ||
            !string.Equals(GetBindRoot(bindPath), "result", StringComparison.Ordinal) ||
            bindPath.Length <= "result.".Length)
        {
            errors.Add($"{location} 必须为 result.* 绑定，实际为：{bindPath}。");
        }
    }

    private static void ValidateChatTabId(
        string? tabId,
        string location,
        IReadOnlySet<string> tabIds,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            errors.Add($"{location} 不能为空。");
            return;
        }

        if (ContainsControlCharacter(tabId))
        {
            errors.Add($"{location} 不得包含控制字符。");
        }

        var trimmed = tabId.Trim();
        if (trimmed.Length > MaxChatTabIdLength)
        {
            errors.Add($"{location} 长度不能超过 {MaxChatTabIdLength}，实际为 {trimmed.Length}。");
        }
        if (!tabIds.Contains(trimmed))
        {
            errors.Add($"{location} 未命中文档 tabs：{trimmed}。");
        }
    }

    private static void ValidateChatText(string? value, string location, int maxLength, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{location} 不能为空。");
            return;
        }

        if (ContainsControlCharacter(value))
        {
            errors.Add($"{location} 不得包含控制字符。");
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            errors.Add($"{location} 长度不能超过 {maxLength}，实际为 {trimmed.Length}。");
        }
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>工具名模式只允许精确名称，或单一尾部 <c>*</c> 的前缀匹配；纯 <c>*</c> 与中间星号一律拒绝。</summary>
    private static bool IsValidChatToolPattern(string pattern)
    {
        if (string.Equals(pattern, "*", StringComparison.Ordinal))
        {
            return false;
        }

        var starIndex = pattern.IndexOf('*');
        if (starIndex < 0)
        {
            return true;
        }

        // 星号必须是唯一且位于末尾，前缀至少一个字符。
        return starIndex == pattern.Length - 1
            && starIndex > 0
            && pattern.IndexOf('*', starIndex + 1) < 0;
    }

    private static IEnumerable<string> EnumerateFormBinds(JsonElement? template)
    {
        foreach (var bind in EnumerateBinds(template))
        {
            if (bind.StartsWith("form.", StringComparison.Ordinal) &&
                bind.Length > "form.".Length)
            {
                yield return bind["form.".Length..];
            }
        }
    }

    private static IEnumerable<string> EnumerateBinds(JsonElement? template)
    {
        if (template is not { ValueKind: JsonValueKind.Object or JsonValueKind.Array } root)
        {
            yield break;
        }

        foreach (var bind in EnumerateBinds(root))
        {
            yield return bind;
        }
    }

    private static IEnumerable<string> EnumerateBinds(JsonElement node)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                if (node.TryGetProperty("$bind", out var bind) &&
                    bind.ValueKind == JsonValueKind.String &&
                    bind.GetString() is { Length: > 0 } path)
                {
                    yield return path;
                }
                foreach (var property in node.EnumerateObject())
                {
                    if (property.NameEquals("$bind"))
                    {
                        continue;
                    }
                    foreach (var nested in EnumerateBinds(property.Value))
                    {
                        yield return nested;
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    foreach (var nested in EnumerateBinds(item))
                    {
                        yield return nested;
                    }
                }
                break;
        }
    }

    private static bool TabBindsSource(IReadOnlyList<SduiTabSpec> tabs, string actionId, string sourceId)
    {
        foreach (var tab in tabs)
        {
            var hasButton = (tab.Blocks ?? []).Any(block =>
                block is not null &&
                block.Actions is { } buttons &&
                buttons.Any(button => button is not null &&
                    string.Equals(button.ActionId, actionId, StringComparison.Ordinal)));
            if (!hasButton)
            {
                continue;
            }

            if ((tab.Blocks ?? []).Any(block => block is not null && BlockBindsSource(block, sourceId)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool BlockBindsSource(SduiBlockSpec block, string sourceId)
    {
        static bool Matches(string? bind, string id) =>
            !string.IsNullOrWhiteSpace(bind) &&
            (string.Equals(bind, string.Concat("sources.", id), StringComparison.Ordinal) ||
             bind.StartsWith(string.Concat("sources.", id, "."), StringComparison.Ordinal));

        if (Matches(block.ItemsBind, sourceId) ||
            Matches(block.TitleBind, sourceId) ||
            Matches(block.SubtitleBind, sourceId) ||
            Matches(block.PercentBind, sourceId) ||
            Matches(block.StatusBind, sourceId) ||
            Matches(block.ResetAtBind, sourceId) ||
            Matches(block.VisibleWhen?.Bind, sourceId))
        {
            return true;
        }

        return (block.Items ?? []).Any(item => item is not null && Matches(item.ValueBind, sourceId));
    }

    private static bool IsSecretFieldName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var normalized = name.Trim().ToLowerInvariant();
        return normalized.Contains("password", StringComparison.Ordinal) ||
               normalized.Contains("passwd", StringComparison.Ordinal) ||
               normalized.Contains("secret", StringComparison.Ordinal) ||
               normalized.Contains("token", StringComparison.Ordinal) ||
               normalized.Contains("apikey", StringComparison.Ordinal) ||
               normalized.Contains("privatekey", StringComparison.Ordinal);
    }

    private static void ValidateTabs(IReadOnlyList<SduiTabSpec> tabs, List<string> errors)
    {
        var seenTabIds = new HashSet<string>(StringComparer.Ordinal);
        var totalBlocks = 0;
        for (var tabIndex = 0; tabIndex < tabs.Count; tabIndex++)
        {
            var tab = tabs[tabIndex];
            var location = $"tabs[{tabIndex}]";
            if (tab is null)
            {
                errors.Add($"{location} 为空。");
                continue;
            }

            if (string.IsNullOrWhiteSpace(tab.Id))
            {
                errors.Add($"{location}.id 不能为空。");
            }
            else if (!seenTabIds.Add(tab.Id))
            {
                errors.Add($"{location}.id 重复：{tab.Id}。");
            }

            if (string.IsNullOrWhiteSpace(tab.Label))
            {
                errors.Add($"{location}.label 不能为空。");
            }

            var blocks = tab.Blocks ?? [];
            totalBlocks += blocks.Count;
            for (var blockIndex = 0; blockIndex < blocks.Count; blockIndex++)
            {
                ValidateBlock(blocks[blockIndex], $"{location}.blocks[{blockIndex}]", errors);
            }
        }

        if (totalBlocks > MaxBlocksPerDocument)
        {
            errors.Add($"区块总数不能超过 {MaxBlocksPerDocument}，实际为 {totalBlocks}。");
        }
    }

    private static void ValidateBlock(SduiBlockSpec? block, string location, List<string> errors)
    {
        if (block is null)
        {
            errors.Add($"{location} 为空。");
            return;
        }

        if (!AllowedBlockTypes.Contains(block.Type))
        {
            errors.Add($"{location}.type 非法：{block.Type}。");
            return;
        }

        ValidateOptionalBind(block.TitleBind, $"{location}.titleBind", errors);
        ValidateOptionalBind(block.SubtitleBind, $"{location}.subtitleBind", errors);
        ValidateOptionalBind(block.PercentBind, $"{location}.percentBind", errors);
        ValidateOptionalBind(block.StatusBind, $"{location}.statusBind", errors);
        ValidateOptionalBind(block.ResetAtBind, $"{location}.resetAtBind", errors);
        ValidateOptionalBind(block.ItemsBind, $"{location}.itemsBind", errors);
        ValidateOptionalBind(block.ItemTitleBind, $"{location}.itemTitleBind", errors);
        ValidateOptionalBind(block.ItemSubtitleBind, $"{location}.itemSubtitleBind", errors);
        ValidateOptionalBind(block.ItemBadgeBind, $"{location}.itemBadgeBind", errors);
        ValidateOptionalBind(block.ItemProgressBind, $"{location}.itemProgressBind", errors);

        var items = block.Items ?? [];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var itemLocation = $"{location}.items[{index}]";
            if (item is null)
            {
                errors.Add($"{itemLocation} 为空。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(item.Label))
            {
                errors.Add($"{itemLocation}.label 不能为空。");
            }
            ValidateBindPath(item.ValueBind, $"{itemLocation}.valueBind", errors);
        }

        switch (block.Type)
        {
            case SduiBlockTypes.MetricGrid:
            case SduiBlockTypes.KeyValueList:
                if (items.Count == 0)
                {
                    errors.Add($"{location}.items 在 {block.Type} 区块中不能为空。");
                }
                break;

            case SduiBlockTypes.ListSection:
                ValidateBindPath(block.ItemsBind, $"{location}.itemsBind", errors);
                break;

            case SduiBlockTypes.SegmentedSwitch:
                if (string.IsNullOrWhiteSpace(block.StateKey))
                {
                    errors.Add($"{location}.stateKey 在 segmented_switch 区块中不能为空。");
                }
                if (block.Options is not { Count: >= 2 })
                {
                    errors.Add($"{location}.options 在 segmented_switch 区块中至少需要 2 项。");
                }
                break;

            case SduiBlockTypes.ExternalLink:
                if (!IsAllowedHttpsUrl(block.Url))
                {
                    errors.Add($"{location}.url 必须为合法的绝对 https:// URI。");
                }
                break;

            case SduiBlockTypes.ActionBar:
                if (block.Actions is not { Count: > 0 })
                {
                    errors.Add($"{location}.actions 在 action_bar 区块中不能为空。");
                }
                break;
        }

        ValidateButtons(block.Actions, $"{location}.actions", errors);
        ValidateButtons(block.ItemActions, $"{location}.itemActions", errors);

        if (block.VisibleWhen is { } condition)
        {
            ValidateBindPath(condition.Bind, $"{location}.visibleWhen.bind", errors);
        }
    }

    private static void ValidateButtons(IReadOnlyList<SduiButtonItem>? buttons, string location, List<string> errors)
    {
        if (buttons is null)
        {
            return;
        }

        for (var index = 0; index < buttons.Count; index++)
        {
            var button = buttons[index];
            var buttonLocation = $"{location}[{index}]";
            if (button is null)
            {
                errors.Add($"{buttonLocation} 为空。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(button.Label))
            {
                errors.Add($"{buttonLocation}.label 不能为空。");
            }
            if (string.IsNullOrWhiteSpace(button.ActionId))
            {
                errors.Add($"{buttonLocation}.actionId 不能为空。");
            }
        }
    }

    private static void ValidateOptionalBind(string? bindPath, string location, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(bindPath))
        {
            ValidateBindPath(bindPath, location, errors);
        }
    }

    private static void ValidateBindPath(string? bindPath, string location, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(bindPath))
        {
            errors.Add($"{location} 绑定路径不能为空。");
            return;
        }

        if (!BindPathRegex().IsMatch(bindPath) || !AllowedBindRoots.Contains(GetBindRoot(bindPath)))
        {
            errors.Add($"{location} 绑定路径非法：{bindPath}。");
        }
    }

    private static string GetBindRoot(string bindPath)
    {
        var firstSeparator = bindPath.IndexOf('.', StringComparison.Ordinal);
        return firstSeparator < 0 ? bindPath : bindPath[..firstSeparator];
    }

    private static void ValidateTemplate(JsonElement? template, string location, List<string> errors)
    {
        if (template is not { } element || element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return;
        }

        ValidateTemplateNode(element, location, errors);
    }

    private static void ValidateTemplateNode(JsonElement node, string location, List<string> errors)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                if (node.TryGetProperty("$bind", out var bindNode))
                {
                    if (bindNode.ValueKind != JsonValueKind.String ||
                        !BindPathRegex().IsMatch(bindNode.GetString() ?? string.Empty))
                    {
                        errors.Add($"{location}.$bind 绑定路径非法。");
                    }
                }

                if (node.TryGetProperty("$gen", out var generatorNode))
                {
                    var generator = generatorNode.ValueKind == JsonValueKind.String
                        ? generatorNode.GetString()
                        : null;
                    if (generator is null || !AllowedGeneratorKinds.Contains(generator))
                    {
                        errors.Add($"{location}.$gen 只允许 hex32 或 uuid，实际为 {generatorNode.GetRawText()}。");
                    }
                }

                foreach (var property in node.EnumerateObject())
                {
                    if (property.NameEquals("$bind") || property.NameEquals("$gen"))
                    {
                        continue;
                    }
                    ValidateTemplateNode(property.Value, $"{location}.{property.Name}", errors);
                }
                break;

            case JsonValueKind.Array:
                var itemIndex = 0;
                foreach (var item in node.EnumerateArray())
                {
                    ValidateTemplateNode(item, $"{location}[{itemIndex}]", errors);
                    itemIndex++;
                }
                break;

            default:
                break;
        }
    }

    /// <summary>校验是否为不含用户信息、主机非空的绝对 https URI。</summary>
    internal static bool IsAllowedHttpsUrl(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && !string.IsNullOrEmpty(uri.Host);
    }
}
