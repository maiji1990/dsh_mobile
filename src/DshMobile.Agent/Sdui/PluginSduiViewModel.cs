using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;

namespace DshMobile.Agent.Sdui;

/// <summary>标签页候选项（纯数据，供 Android 原生 TabLayout / ChipGroup 绑定）。</summary>
public sealed record SduiTabOption(string Id, string Label);

/// <summary>
/// 扁平化、强类型的 SDUI 渲染项基类：Android <c>RecyclerView</c> 直接按 <see cref="ViewType"/>
/// 选择既有 ViewHolder 绑定，绝不在宿主侧动态造控件。
/// </summary>
public abstract record SduiRenderItem
{
    /// <summary>渲染项类型（与 SDUI 区块类型同名），供列表多类型适配器分发。</summary>
    public abstract string ViewType { get; }
}

/// <summary>状态横幅渲染项。</summary>
public sealed record SduiStatusBannerRenderItem(string Tone, string Title, string Subtitle) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.StatusBanner;
}

/// <summary>指标/键值条目渲染数据。</summary>
public sealed record SduiMetricEntry(string Label, string ValueText, string? Unit, bool Monospace);

/// <summary>指标网格渲染项。</summary>
public sealed record SduiMetricGridRenderItem(IReadOnlyList<SduiMetricEntry> Items) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.MetricGrid;
}

/// <summary>额度进度条渲染项，<see cref="Percent"/> 已归一到 0..100。</summary>
public sealed record SduiQuotaBarRenderItem(string Label, double Percent, string StatusText, string ResetAtText) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.QuotaBar;
}

/// <summary>键值对列表渲染项。</summary>
public sealed record SduiKeyValueListRenderItem(IReadOnlyList<SduiMetricEntry> Items) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.KeyValueList;
}

/// <summary>分段开关渲染项。</summary>
public sealed record SduiSegmentedSwitchRenderItem(
    string Label,
    string StateKey,
    string SelectedValue,
    IReadOnlyList<SduiOptionItem> Options,
    string? OnChangeActionId) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.SegmentedSwitch;
}

/// <summary>按钮的纯展示数据（动作执行仍由 ViewModel 完成）。</summary>
public sealed record SduiButtonView(
    string Label,
    string? Style,
    string ActionId,
    bool Confirm,
    string? ConfirmTitle,
    string? ConfirmMessage);

/// <summary>列表区块标题渲染项。</summary>
public sealed record SduiListHeaderRenderItem(string Title) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.ListSection;
}

/// <summary>列表为空时的占位渲染项。</summary>
public sealed record SduiListEmptyRenderItem(string Title, string EmptyText) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.ListSection;
}

/// <summary>
/// 列表行渲染项：保留原始条目 <see cref="Item"/> 供行内动作以 <c>item.*</c> 绑定，
/// 宿主只做只读投影，不解析业务结构。
/// </summary>
public sealed record SduiListRowRenderItem(
    int ItemIndex,
    JsonElement Item,
    string Title,
    string Subtitle,
    string Badge,
    double? ProgressPercent,
    IReadOnlyList<SduiButtonView> Actions) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.ListSection;
}

/// <summary>动作栏渲染项。</summary>
public sealed record SduiActionBarRenderItem(IReadOnlyList<SduiButtonView> Actions) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.ActionBar;
}

/// <summary>外部链接渲染项。</summary>
public sealed record SduiExternalLinkRenderItem(string Label, string Url) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.ExternalLink;
}

/// <summary>官方配置桥标题渲染项。</summary>
public sealed record SduiSettingsBridgeHeaderRenderItem(string Namespace, string Title) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.SettingsBridge;
}

/// <summary>官方配置桥字段渲染项（复用 Schemastery 强类型字段视图）。</summary>
public sealed record SduiSettingsBridgeFieldRenderItem(string Namespace, PluginConfigFieldView Field) : SduiRenderItem
{
    public override string ViewType => SduiBlockTypes.SettingsBridge;
}

/// <summary>非核心数据源拉取失败的页内诊断渲染项，绝不因单个数据源失败而崩溃整页。</summary>
public sealed record SduiSourceErrorRenderItem(string SourceId, string DiagnosticKey, string Message) : SduiRenderItem
{
    public override string ViewType => "source_error";

    /// <summary>
    /// 业务/空态而非协议错误（未配置凭据、无权限、暂无数据）：宿主用中性样式与可读文案展示，
    /// 不再显示「数据加载失败」等技术诊断。
    /// </summary>
    public bool IsBusinessState { get; init; }

    /// <summary>
    /// 业务状态可直接前往的配置页签（含 <c>settings_bridge</c> 的 tab）；
    /// 为空表示没有可跳转的配置页或已在该页，宿主隐藏「去配置」。
    /// </summary>
    public string? SettingsTabId { get; init; }
}

/// <summary>
/// RPC 动作的持久结果行（第 2 项精修）：无论成功或失败都置顶显示，携带端点、稳定错误码与耗时。
/// 所有文本均已脱敏截断，绝不含明文凭据。
/// </summary>
public sealed record SduiActionResultRenderItem(
    bool Success,
    string Endpoint,
    string? ErrorCode,
    long ElapsedMs,
    string SummaryText) : SduiRenderItem
{
    public override string ViewType => "action_result";
}

/// <summary>待弹出表单字段（只含声明与默认值，绝不含用户已输入的明文）。</summary>
public sealed record PendingSduiFormFieldView(
    string Key,
    string Label,
    string Type,
    bool Required,
    int? MaxLength,
    IReadOnlyList<SduiOptionItem> Options,
    string? DefaultValue,
    string? Placeholder,
    bool IsSecret);

/// <summary>待弹出的表单请求；用户输入只存在于 <c>SubmitFormAsync</c> 的调用栈中。</summary>
public sealed record PendingSduiFormRequest(
    string ActionId,
    string? Title,
    IReadOnlyList<PendingSduiFormFieldView> Fields,
    string? SubmitActionId,
    JsonElement? ItemContext,
    string? SubmitSourceId = null);

/// <summary>待二次确认后打开的外部链接。</summary>
public sealed record PendingSduiExternalUrl(string ActionId, string Url);

/// <summary>插件 SDUI 页面的不可变状态快照。</summary>
public sealed record PluginSduiUiState(
    bool IsLoading,
    bool IsExecutingAction,
    string Title,
    string Subtitle,
    string PackageName,
    string PluginVersion,
    string? DocumentSource)
{
    /// <summary>标签页候选。</summary>
    public IReadOnlyList<SduiTabOption> Tabs { get; init; } = [];

    /// <summary>当前选中的标签页 ID。</summary>
    public string? ActiveTabId { get; init; }

    /// <summary>扁平化的原生渲染项（仅包含当前标签页）。</summary>
    public IReadOnlyList<SduiRenderItem> RenderItems { get; init; } = [];

    /// <summary>一次成功动作的提示文本。</summary>
    public string? StatusMessage { get; init; }

    /// <summary>失败分类码。</summary>
    public string? FailureCode { get; init; }

    /// <summary>稳定诊断键。</summary>
    public string? DiagnosticKey { get; init; }

    /// <summary>等待 UI 弹出的表单；不含任何已输入值。</summary>
    public PendingSduiFormRequest? PendingFormRequest { get; init; }

    /// <summary>等待 UI 二次确认的外部链接。</summary>
    public PendingSduiExternalUrl? PendingExternalUrl { get; init; }

    /// <summary>最近一次 RPC 动作的持久结果行（成功或失败），由页面顶部固定展示。</summary>
    public SduiActionResultRenderItem? LastActionResult { get; init; }

    /// <summary>动作反馈序号：每次 RPC 动作完成（成功或失败）自增，供宿主播放一次性反馈动画。</summary>
    public long ActionFeedbackSequence { get; init; }

    /// <summary>后台只读试跑状态（ADR-0042）：running / all_failed；为空表示未探测或探测成功。</summary>
    public string? ProbeState { get; init; }

    /// <summary>后台试跑中协议失败的数据源数量（仅用于页级说明）。</summary>
    public int ProbeFailureCount { get; init; }

    /// <summary>是否处于 Live SDUI 运行态；静态缓存文档恒为 <see langword="false"/>。</summary>
    public bool IsLiveMode { get; init; } = false;

    /// <summary>Live 模式是否存在可返回的上一屏（内存路由栈深度大于 1）。</summary>
    public bool CanNavigateBack { get; init; } = false;

    /// <summary>当前 Live 路由；非 Live 模式为 <see langword="null"/>。</summary>
    public string? LiveRoute { get; init; } = null;

    /// <summary>Live 表单的字段级错误（键为字段名，值为脱敏截断后的提示）；无错误时为 <see langword="null"/>。</summary>
    public IReadOnlyDictionary<string, string>? FormFieldErrors { get; init; } = null;

    /// <summary>初始空状态。</summary>
    public static readonly PluginSduiUiState Empty = new(
        IsLoading: false,
        IsExecutingAction: false,
        Title: string.Empty,
        Subtitle: string.Empty,
        PackageName: string.Empty,
        PluginVersion: string.Empty,
        DocumentSource: null);
}

/// <summary>
/// 纯托管、不可变、线程安全的插件 SDUI ViewModel（Slice 1B-3）：
/// <list type="bullet">
/// <item>把声明式文档与数据源结果扁平化为强类型 <see cref="SduiRenderItem"/>，宿主零动态造控件；</item>
/// <item>受控动作执行（rpc / settings_mutate / open_form / open_url / refresh_sources / set_ui_state）；</item>
/// <item>表单输入只存在于 <see cref="SubmitFormAsync"/> 调用栈，绝不进入状态或日志；</item>
/// <item>仅对 <c>refreshIntervalSec &gt;= 15</c> 的数据源启动后台刷新，释放即停。</item>
/// </list>
/// </summary>
public sealed class PluginSduiViewModel : IAsyncDisposable
{
    /// <summary>诊断键：数据源加载失败。</summary>
    public const string SourceFailedDiagnostic = "sdui.source_failed";

    /// <summary>业务/空态诊断的稳定后缀：允许 business- 前缀，按后缀匹配。</summary>
    private static readonly string[] BusinessStateSuffixes =
    [
        "unavailable",
        "not-configured",
        "not_configured",
        "unauthorized",
        "forbidden",
        "empty",
        "no-data",
        "no_data",
    ];

    /// <summary>诊断键：settings 数据源目标命名空间不存在。</summary>
    public const string SettingsNamespaceMissingDiagnostic = "sdui.settings_namespace_missing";

    /// <summary>诊断键：动作 ID 未声明。</summary>
    public const string UnknownActionDiagnostic = "sdui.unknown_action";

    /// <summary>诊断键：标签页 ID 未声明。</summary>
    public const string UnknownTabDiagnostic = "sdui.unknown_tab";

    /// <summary>诊断键：扩展 RPC 端点未通过白名单校验。</summary>
    public const string InvalidEndpointDiagnostic = "sdui.invalid_endpoint";

    /// <summary>诊断键：动作参数模板非法。</summary>
    public const string InvalidPayloadDiagnostic = "sdui.invalid_payload";

    /// <summary>诊断键：外链不是合法 https 地址。</summary>
    public const string InvalidUrlDiagnostic = "sdui.invalid_url";

    /// <summary>诊断键：表单必填项缺失。</summary>
    public const string FormFieldRequiredDiagnostic = "sdui.form_field_required";

    /// <summary>诊断键：表单输入超过最大长度。</summary>
    public const string FormFieldTooLongDiagnostic = "sdui.form_field_too_long";

    /// <summary>诊断键：表单输入不是该字段允许的取值。</summary>
    public const string FormInvalidValueDiagnostic = "sdui.form_invalid_value";

    /// <summary>诊断键：表单缺少提交动作。</summary>
    public const string FormSubmitMissingDiagnostic = "sdui.form_submit_missing";

    /// <summary>诊断键：网关调用意外失败。</summary>
    public const string ActionFailedDiagnostic = "sdui.action_failed";

    /// <summary>诊断键：Live 动作派发已有请求在途，本次直接拒绝。</summary>
    public const string LiveDispatchBusyDiagnostic = "plugin_sdui.live_dispatch_busy";

    /// <summary>状态提示：设置已保存。</summary>
    public const string SettingsSavedStatus = "sdui.status.settings_saved";

    private const int MaxDiagnosticLength = 240;

    /// <summary>动作反馈行（端点/错误码/提示）的最大长度。</summary>
    private const int MaxActionFeedbackLength = 120;

    /// <summary>自动摘要中单个标量值的最大长度。</summary>
    private const int MaxActionSummaryValueLength = 48;

    private readonly IDshGateway _gateway;
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _opGate = new(1, 1);

    private readonly Dictionary<string, JsonElement> _sourceData = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sourceErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SettingsNamespaceView> _settingsViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _uiState = new(StringComparer.Ordinal);

    /// <summary>最近一次 describe 快照的全局可写标志；字段只读性以它为准（与详情页一致）。</summary>
    private bool _settingsWritable;
    private readonly List<Task> _timerTasks = [];

    private PluginSduiDocument? _document;
    private PluginSduiUiState _state = PluginSduiUiState.Empty;
    private JsonElement? _lastResult;
    private SduiActionResultRenderItem? _lastActionResult;
    private long _actionFeedbackSequence;
    private CancellationTokenSource _timerCts = new();
    private int _disposed;
    private int _autoLoadRefreshInFlight;

    /// <summary>Live Host 侧 RPC 客户端；只在内存中调用 render / dispatch，不经过静态缓存。</summary>
    private readonly PluginLiveSduiClient _liveClient;

    /// <summary>Live 内存路由栈（仅当前会话，绝不写入 PluginSduiStore / sdui-cache）。</summary>
    private readonly List<LiveRouteFrame> _liveStack = [];

    private SduiLiveDiscoveryDescriptor? _liveDiscovery;
    private string? _livePackage;
    private string? _liveLocale;

    /// <summary>Live dispatch 单飞锁：同一时刻最多一个动作在途。</summary>
    private int _liveDispatchInFlight;

    /// <summary>Live 路由栈帧：路由、只读参数、并发令牌与已校验的完整一屏。</summary>
    private sealed record LiveRouteFrame(
        string Route,
        IReadOnlyDictionary<string, JsonElement>? Params,
        string StateToken,
        LiveSduiScreenResponse Screen);

    /// <summary>创建 ViewModel；网关用于扩展 RPC、官方 settings 与 describe 调用。</summary>
    /// <summary>后台试跑进行中的状态值。</summary>
    public const string ProbeStateRunning = "running";

    /// <summary>后台试跑全部失败的状态值。</summary>
    public const string ProbeStateAllFailed = "all_failed";

    private readonly PluginProbeCoordinator? _probeCoordinator;
    private string? _probePackage;
    private string? _probeVersion;
    private string? _probeDocumentKey;

    public PluginSduiViewModel(IDshGateway gateway, PluginProbeCoordinator? probeCoordinator = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _liveClient = new PluginLiveSduiClient(_gateway);
        _probeCoordinator = probeCoordinator;
        if (_probeCoordinator is not null)
        {
            _probeCoordinator.StateChanged += OnProbeStateChanged;
        }
    }

    /// <summary>当前不可变状态快照。</summary>
    public PluginSduiUiState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    /// <summary>状态变化通知（在发布线程同步触发，订阅方不得阻塞）。</summary>
    public event Action<PluginSduiUiState>? StateChanged;

    /// <summary>
    /// 初始化页面：写入文档元数据与 <c>initialUiState</c>，选中第一个标签页，并发加载全部
    /// <c>autoLoad = true</c> 的数据源（含 settings 数据源），再按刷新间隔启动受控后台刷新。
    /// </summary>
    public async Task InitializeAsync(
        PluginSduiDocument document,
        string documentSource,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(document);
        ct.ThrowIfCancellationRequested();

        var tabs = (document.Tabs ?? []).Select(tab => new SduiTabOption(tab.Id, tab.Label)).ToArray();
        var initialTabId = tabs.FirstOrDefault()?.Id;

        var initialUiState = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (document.InitialUiState is { ValueKind: JsonValueKind.Object } seed)
        {
            foreach (var property in seed.EnumerateObject())
            {
                initialUiState[property.Name] = property.Value.Clone();
            }
        }

        PluginSduiUiState loadingState;
        lock (_stateLock)
        {
            _document = document;
            _sourceData.Clear();
            _sourceErrors.Clear();
            _settingsViews.Clear();
            _settingsWritable = false;
            _uiState.Clear();
            foreach (var pair in initialUiState)
            {
                _uiState[pair.Key] = pair.Value;
            }
            _lastResult = null;
            _lastActionResult = null;
            _actionFeedbackSequence = 0;
            // 静态文档接管页面时清空 Live 运行态，避免旧路由栈污染新的渲染上下文。
            _liveStack.Clear();
            _liveDiscovery = null;
            _livePackage = null;
            _liveLocale = null;

            _state = new PluginSduiUiState(
                IsLoading: true,
                IsExecutingAction: false,
                Title: document.Title ?? string.Empty,
                Subtitle: document.Subtitle ?? string.Empty,
                PackageName: document.PluginPackage ?? string.Empty,
                PluginVersion: document.PluginVersion ?? string.Empty,
                DocumentSource: string.IsNullOrWhiteSpace(documentSource) ? null : documentSource.Trim())
            {
                Tabs = tabs,
                ActiveTabId = initialTabId,
            };
            loadingState = _state;
        }
        StateChanged?.Invoke(loadingState);

        try
        {
            // P0 收口：不再自动挂载 settings_bridge；仅当文档显式声明该区块时才加载其配置视图。
            await EnsureSettingsBridgeViewsAsync(document, ct).ConfigureAwait(false);

            var autoLoadIds = (document.Sources ?? [])
                .Where(source => source.AutoLoad)
                .Select(source => source.Id)
                .ToArray();
            await RefreshSourcesCoreAsync(autoLoadIds, ct).ConfigureAwait(false);
            StartTimers(document);
            StartProbe(document);
        }
        finally
        {
            UpdateState(current => current with { IsLoading = false });
        }
    }

    /// <summary>
    /// 初始化 Live 运行态：校验包名、发现声明与初始路由，按初始路由请求首屏，
    /// 成功后在内存中建立路由栈并应用文档；失败只发布稳定的 <c>plugin_sdui.live_*</c> 诊断。
    /// 整个流程绝不读写 <c>PluginSduiStore</c> 或 <c>sdui-cache</c>。
    /// </summary>
    /// <param name="packageName">插件 npm 包名，必须与响应文档的包名一致。</param>
    /// <param name="discovery">插件的 Live 发现声明。</param>
    /// <param name="initialRoute">可选初始路由；为空时取发现声明的初始路由。</param>
    /// <param name="initialParams">可选的只读初始路由参数。</param>
    /// <param name="locale">可选的界面语言提示。</param>
    /// <param name="ct">外部取消令牌；外部取消原样透传。</param>
    public async Task<Outcome<Unit>> InitializeLiveAsync(
        string packageName,
        SduiLiveDiscoveryDescriptor discovery,
        string? initialRoute = null,
        IReadOnlyDictionary<string, JsonElement>? initialParams = null,
        string? locale = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var normalizedPackage = packageName?.Trim();
        var normalizedRoute = string.IsNullOrWhiteSpace(initialRoute)
            ? discovery?.InitialRoute
            : initialRoute.Trim();
        if (!PluginPackageValidator.IsValidPackageName(normalizedPackage) ||
            !PluginSduiValidator.ValidateLiveDiscovery(discovery).IsValid ||
            !PluginSduiValidator.ValidateLiveRoute(normalizedRoute).IsValid)
        {
            var invalid = new DshFailure(DshFailureCode.InvalidState, LiveSduiDiagnostics.LiveInvalidDocument);
            UpdateState(current => current with
            {
                IsLoading = false,
                IsLiveMode = false,
                CanNavigateBack = false,
                LiveRoute = null,
                FormFieldErrors = null,
            });
            PublishFailure(invalid);
            return Outcome<Unit>.Fail(invalid);
        }

        UpdateState(current => current with
        {
            IsLoading = true,
            IsLiveMode = true,
            CanNavigateBack = false,
            LiveRoute = normalizedRoute,
            FormFieldErrors = null,
            FailureCode = null,
            DiagnosticKey = null,
            StatusMessage = null,
        });

        Outcome<LiveSduiScreenResponse> outcome;
        try
        {
            outcome = await _liveClient.RenderAsync(
                discovery!,
                new LiveSduiRenderRequest(
                    normalizedPackage!,
                    normalizedRoute!,
                    CloneLiveParameters(initialParams),
                    locale),
                ct).ConfigureAwait(false);
        }
        finally
        {
            UpdateState(current => current with { IsLoading = false });
        }

        if (!outcome.IsOk || outcome.Value is null)
        {
            var failure = outcome.Error ??
                          new DshFailure(DshFailureCode.Unavailable, LiveSduiDiagnostics.LiveRenderFailed);
            lock (_stateLock)
            {
                _liveStack.Clear();
                _liveDiscovery = null;
                _livePackage = null;
                _liveLocale = null;
            }
            UpdateState(current => current with
            {
                IsLiveMode = false,
                CanNavigateBack = false,
                LiveRoute = null,
                FormFieldErrors = null,
            });
            PublishFailure(failure);
            return Outcome<Unit>.Fail(failure);
        }

        var screen = outcome.Value;
        lock (_stateLock)
        {
            _liveDiscovery = discovery;
            _livePackage = normalizedPackage;
            _liveLocale = locale;
            _liveStack.Clear();
            _liveStack.Add(new LiveRouteFrame(
                screen.Route,
                CloneLiveParameters(initialParams),
                screen.StateToken,
                screen));
        }

        await ApplyLiveScreenAsync(screen, ct).ConfigureAwait(false);
        UpdateState(current => current with
        {
            IsLoading = false,
            IsLiveMode = true,
            CanNavigateBack = false,
            LiveRoute = screen.Route,
            FormFieldErrors = null,
            FailureCode = null,
            DiagnosticKey = null,
        });
        return Outcome<Unit>.Ok(Unit.Value);
    }

    /// <summary>
    /// 返回 Live 路由栈的上一屏：仅在 Live 模式且深度大于 1 时出栈并恢复，
    /// 否则返回 <see langword="false"/> 且不改动页面。
    /// </summary>
    public async Task<bool> PopLiveRouteAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        LiveRouteFrame previous;
        lock (_stateLock)
        {
            if (!_state.IsLiveMode || _liveStack.Count <= 1)
            {
                return false;
            }

            _liveStack.RemoveAt(_liveStack.Count - 1);
            previous = _liveStack[^1];
        }

        await ApplyLiveScreenAsync(previous.Screen, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>ADR-0042：文档就绪后启动/复用后台探测，并用现有快照回填页级状态。</summary>
    private void StartProbe(PluginSduiDocument document)
    {
        if (_probeCoordinator is null || string.IsNullOrWhiteSpace(document.PluginPackage))
        {
            return;
        }

        _probePackage = document.PluginPackage;
        _probeVersion = document.PluginVersion;
        _probeDocumentKey = PluginProbeCoordinator.DocumentKey(document);
        ApplyProbeSnapshot(_probeCoordinator.Start(_probePackage, _probeVersion, document));
    }

    /// <summary>协调器回调可能在后台线程：只做加锁状态更新与重建，事件由宿主切主线程。</summary>
    private void OnProbeStateChanged(PluginProbeSnapshot snapshot)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!string.Equals(snapshot.PackageName, _probePackage, StringComparison.Ordinal) ||
            !string.Equals(snapshot.DocumentKey, _probeDocumentKey, StringComparison.Ordinal))
        {
            // 迟到的探测结果（文档/版本已变化）绝不覆盖当前面板。
            return;
        }

        ApplyProbeSnapshot(snapshot);
        RebuildRenderItems();
    }

    private void ApplyProbeSnapshot(PluginProbeSnapshot snapshot)
    {
        var state = snapshot.State switch
        {
            PluginProbeState.Running => ProbeStateRunning,
            PluginProbeState.AllFailed => ProbeStateAllFailed,
            _ => null,
        };
        UpdateState(current => current with
        {
            ProbeState = state,
            ProbeFailureCount = snapshot.FailureCount,
        });
    }

    /// <summary>用户点击页级「重试」：强制重跑后台探测，不重新派生、不改缓存。</summary>
    public Task<Outcome<Unit>> RetryProbeAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var document = GetDocument();
        if (_probeCoordinator is null || document is null)
        {
            return Task.FromResult(Outcome<Unit>.Fail(
                DshFailureCode.Unsupported,
                "plugin_sdui.probe_unavailable"));
        }

        ApplyProbeSnapshot(_probeCoordinator.Start(
            document.PluginPackage ?? string.Empty,
            document.PluginVersion,
            document,
            force: true));
        RebuildRenderItems();
        return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
    }

    /// <summary>切换标签页并重建渲染项；未知标签页 ID 会发布稳定诊断。</summary>
    public void SelectTab(string tabId)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var target = tabId?.Trim() ?? string.Empty;
        var document = GetDocument();
        var tab = document?.Tabs?.FirstOrDefault(item => string.Equals(item.Id, target, StringComparison.Ordinal));
        if (tab is null)
        {
            PublishFailure(new DshFailure(DshFailureCode.InvalidState, UnknownTabDiagnostic));
            return;
        }

        UpdateState(current => current with
        {
            ActiveTabId = tab.Id,
            FailureCode = null,
            DiagnosticKey = null,
        });
        RebuildRenderItems();
    }

    /// <summary>刷新全部已声明的数据源；Live 模式下改为重新渲染当前路由栈顶。</summary>
    public async Task<Outcome<Unit>> RefreshAllAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        if (State.IsLiveMode)
        {
            return await RefreshLiveTopAsync(ct).ConfigureAwait(false);
        }

        var ids = GetDocument()?.Sources?.Select(source => source.Id).ToArray() ?? [];
        UpdateState(current => current with { IsLoading = true, FailureCode = null, DiagnosticKey = null });
        try
        {
            await RefreshSourcesCoreAsync(ids, ct).ConfigureAwait(false);
            return Outcome<Unit>.Ok(Unit.Value);
        }
        finally
        {
            UpdateState(current => current with { IsLoading = false });
        }
    }

    /// <summary>
    /// 仅刷新文档中 <c>autoLoad = true</c> 的数据源。页面已处于加载中或本方法已有调用在途时，
    /// 立即安静跳过并返回成功，绝不并发重入；取消异常原样透传。
    /// </summary>
    public async Task<Outcome<Unit>> RefreshAutoLoadSourcesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        // IsLoading 覆盖初始化/全量刷新；Interlocked 守卫覆盖同一时刻并发进入本方法的调用。
        if (State.IsLoading || Interlocked.CompareExchange(ref _autoLoadRefreshInFlight, 1, 0) != 0)
        {
            return Outcome<Unit>.Ok(Unit.Value);
        }

        try
        {
            var ids = GetDocument()?.Sources?
                .Where(source => source.AutoLoad)
                .Select(source => source.Id)
                .ToArray() ?? [];

            UpdateState(current => current with
            {
                IsLoading = true,
                FailureCode = null,
                DiagnosticKey = null,
            });
            try
            {
                await RefreshSourcesCoreAsync(ids, ct).ConfigureAwait(false);
                return Outcome<Unit>.Ok(Unit.Value);
            }
            finally
            {
                UpdateState(current => current with { IsLoading = false });
            }
        }
        finally
        {
            Interlocked.Exchange(ref _autoLoadRefreshInFlight, 0);
        }
    }

    /// <summary>按 ID 刷新指定数据源；单个数据源失败只产生页内诊断项，不抛出、不阻塞其余数据源。</summary>
    public async Task<Outcome<Unit>> RefreshSourcesAsync(
        IReadOnlyList<string> sourceIds,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(sourceIds);
        ct.ThrowIfCancellationRequested();

        await RefreshSourcesCoreAsync(sourceIds, ct).ConfigureAwait(false);
        return Outcome<Unit>.Ok(Unit.Value);
    }

    /// <summary>切换分段开关取值：写入本地 UI 状态（用于 <c>ui.*</c> 绑定），再执行声明的变化动作。</summary>
    public async Task<Outcome<Unit>> SelectSegmentedValueAsync(
        string stateKey,
        string selectedValue,
        string? onChangeActionId = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateKey);
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(selectedValue))
        {
            return FailInvalid(FormInvalidValueDiagnostic);
        }

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SetUiStateValue(stateKey, CreateStringElement(selectedValue));
            if (!string.IsNullOrWhiteSpace(onChangeActionId))
            {
                var outcome = await ExecuteActionCoreAsync(onChangeActionId.Trim(), null, null, ct).ConfigureAwait(false);
                if (!outcome.IsOk)
                {
                    return outcome;
                }
            }

            RebuildRenderItems();
            return Outcome<Unit>.Ok(Unit.Value);
        }
        finally
        {
            _opGate.Release();
        }
    }

    /// <summary>
    /// 执行按钮/行内动作：<c>rpc</c>、<c>settings_mutate</c>、<c>open_form</c>、<c>open_url</c>、
    /// <c>refresh_sources</c>、<c>set_ui_state</c>；成功后按 <c>onSuccessRefresh</c> 自动刷新并重建渲染项。
    /// </summary>
    public async Task<Outcome<Unit>> InvokeButtonActionAsync(
        string actionId,
        JsonElement? itemContext = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return FailInvalid(UnknownActionDiagnostic);
        }

        // Live dispatch 单飞检查必须在排队前完成：否则并发第二次点击会在 _opGate 上排队，
        // 等第一次结束后再重入执行，而不是立即以 Busy 拒绝。
        if (Volatile.Read(ref _liveDispatchInFlight) != 0)
        {
            return Outcome<Unit>.Fail(DshFailureCode.Busy, LiveDispatchBusyDiagnostic);
        }

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            UpdateState(current => current with
            {
                IsExecutingAction = true,
                FailureCode = null,
                DiagnosticKey = null,
            });
            return await ExecuteActionCoreAsync(actionId.Trim(), itemContext, null, ct).ConfigureAwait(false);
        }
        finally
        {
            UpdateState(current => current with { IsExecutingAction = false });
            _opGate.Release();
        }
    }

    /// <summary>
    /// 提交待弹出表单：仅按声明字段筛选并校验输入，构建只存在于本次调用栈的 <c>form</c> JSON，
    /// 物化 <c>submitAction.payloadTemplate</c> 后执行；密码等敏感值绝不写入状态或诊断。
    /// </summary>
    public async Task<Outcome<Unit>> SubmitFormAsync(
        PendingSduiFormRequest request,
        IReadOnlyDictionary<string, string> fieldValues,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fieldValues);
        ct.ThrowIfCancellationRequested();

        // 与 InvokeButtonActionAsync 相同：表单提交也必须先做 Live 单飞检查，避免在 _opGate 后排队重入。
        if (Volatile.Read(ref _liveDispatchInFlight) != 0)
        {
            return Outcome<Unit>.Fail(DshFailureCode.Busy, LiveDispatchBusyDiagnostic);
        }

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = GetDocument();
            if (document is null)
            {
                return FailInvalid(FormSubmitMissingDiagnostic);
            }

            var form = BuildFormElement(request.Fields, fieldValues, out var errorKey);
            if (form is null)
            {
                return FailInvalid(errorKey ?? FormInvalidValueDiagnostic);
            }

            UpdateState(current => current with
            {
                IsExecutingAction = true,
                FormFieldErrors = null,
                FailureCode = null,
                DiagnosticKey = null,
            });

            // ADR-0043：Tier 2 的「查询表单」提交到手动数据源，而不是动作。
            if (!string.IsNullOrWhiteSpace(request.SubmitSourceId))
            {
                return await ExecuteSourceQueryAsync(document, request.SubmitSourceId!, form.Value, ct)
                    .ConfigureAwait(false);
            }

            var submit = document.Actions?.FirstOrDefault(action =>
                string.Equals(action.Id, request.SubmitActionId, StringComparison.Ordinal));
            if (submit is null ||
                submit.Kind is not (SduiActionKinds.Rpc or SduiActionKinds.SettingsMutate or SduiActionKinds.LiveDispatch))
            {
                return FailInvalid(FormSubmitMissingDiagnostic);
            }

            var outcome = submit.Kind switch
            {
                SduiActionKinds.Rpc =>
                    await ExecuteRpcActionAsync(submit, request.ItemContext, form, ct).ConfigureAwait(false),
                SduiActionKinds.SettingsMutate =>
                    await ExecuteSettingsMutateAsync(submit, request.ItemContext, form, ct).ConfigureAwait(false),
                _ => await ExecuteLiveDispatchAsync(submit, request.ItemContext, form, ct).ConfigureAwait(false),
            };

            if (outcome.IsOk)
            {
                UpdateState(current => current with { PendingFormRequest = null });
                if (submit.OnSuccessRefresh is { Count: > 0 } refresh)
                {
                    await RefreshSourcesCoreAsync(refresh, ct).ConfigureAwait(false);
                    RebuildRenderItems();
                }
            }

            return outcome;
        }
        finally
        {
            UpdateState(current => current with { IsExecutingAction = false });
            _opGate.Release();
        }
    }

    /// <summary>关闭待弹出表单（用户取消），不执行任何提交动作，同时清空字段级错误回标。</summary>
    public void DismissPendingForm() =>
        UpdateState(current => current with
        {
            PendingFormRequest = null,
            FormFieldErrors = null,
        });

    /// <summary>清除已确认/已取消的外部链接。</summary>
    public void ClearPendingExternalUrl() =>
        UpdateState(current => current with { PendingExternalUrl = null });

    /// <summary>保存官方配置桥字段（前置强类型编码，实时热生效并携带乐观锁 revision）。</summary>
    public async Task<Outcome<Unit>> SaveSettingsBridgeFieldAsync(
        string settingsNamespace,
        PluginConfigFieldView field,
        string? rawInput,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsNamespace);
        ArgumentNullException.ThrowIfNull(field);
        ct.ThrowIfCancellationRequested();

        if (!PluginSettingsSchemaParser.TryEncodeFieldValue(field, rawInput, out var encoded, out var errorKey))
        {
            return FailInvalid(errorKey ?? "settings.invalid_value");
        }

        return await MutateSettingsFieldAsync(
            settingsNamespace.Trim(),
            [SettingsPathOp.Set(field.Path, encoded)],
            ct).ConfigureAwait(false);
    }

    /// <summary>重置官方配置桥字段为默认值（发 <c>settings/mutate</c> 的 <c>unset</c>，携带乐观锁 revision）。</summary>
    public async Task<Outcome<Unit>> ResetSettingsBridgeFieldAsync(
        string settingsNamespace,
        PluginConfigFieldView field,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsNamespace);
        ArgumentNullException.ThrowIfNull(field);
        ct.ThrowIfCancellationRequested();

        return await MutateSettingsFieldAsync(
            settingsNamespace.Trim(),
            [SettingsPathOp.Unset(field.Path)],
            ct).ConfigureAwait(false);
    }

    private async Task<Outcome<Unit>> MutateSettingsFieldAsync(
        string settingsNamespace,
        IReadOnlyList<SettingsPathOp> ops,
        CancellationToken ct)
    {
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            UpdateState(current => current with
            {
                IsExecutingAction = true,
                FailureCode = null,
                DiagnosticKey = null,
            });

            var revision = GetSettingsRevision(settingsNamespace);
            Outcome<SettingsNamespaceView> outcome;
            try
            {
                outcome = await _gateway
                    .MutateSettingsAsync(settingsNamespace, ops, revision, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex;
                outcome = Outcome<SettingsNamespaceView>.Fail(DshFailureCode.Unavailable, ActionFailedDiagnostic);
            }

            if (!outcome.IsOk || outcome.Value is null)
            {
                var failure = outcome.Error ?? new DshFailure(DshFailureCode.Unavailable, ActionFailedDiagnostic);
                PublishFailure(failure);
                if (failure.Code == DshFailureCode.SettingsConflict)
                {
                    await RefreshSettingsNamespaceAsync(settingsNamespace, ct).ConfigureAwait(false);
                }
                return Outcome<Unit>.Fail(failure);
            }

            ApplySettingsView(outcome.Value);
            // 保存/重置返回的配置视图已就位，立即重建渲染项：无需切换页签即可看到新值。
            RebuildRenderItems();
            UpdateState(current => current with
            {
                StatusMessage = SettingsSavedStatus,
                FailureCode = null,
                DiagnosticKey = null,
            });
            return Outcome<Unit>.Ok(Unit.Value);
        }
        finally
        {
            UpdateState(current => current with { IsExecutingAction = false });
            _opGate.Release();
        }
    }

    private async Task RefreshSettingsNamespaceAsync(string settingsNamespace, CancellationToken ct)
    {
        var document = GetDocument();
        if (document?.Sources is null)
        {
            return;
        }

        var ids = document.Sources
            .Where(source => string.Equals(source.Kind, SduiDataSourceKinds.Settings, StringComparison.Ordinal) &&
                             string.Equals(source.Namespace, settingsNamespace, StringComparison.Ordinal))
            .Select(source => source.Id)
            .ToArray();
        if (ids.Length > 0)
        {
            await RefreshSourcesCoreAsync(ids, ct).ConfigureAwait(false);
        }
    }

    private async Task<Outcome<Unit>> ExecuteActionCoreAsync(
        string actionId,
        JsonElement? itemContext,
        JsonElement? form,
        CancellationToken ct)
    {
        var document = GetDocument();
        var action = document?.Actions?.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, actionId, StringComparison.Ordinal));
        if (action is null)
        {
            return FailInvalid(UnknownActionDiagnostic);
        }

        Outcome<Unit> result;
        switch (action.Kind)
        {
            case SduiActionKinds.Rpc:
                result = await ExecuteRpcActionAsync(action, itemContext, form, ct).ConfigureAwait(false);
                break;

            case SduiActionKinds.SettingsMutate:
                result = await ExecuteSettingsMutateAsync(action, itemContext, form, ct).ConfigureAwait(false);
                break;

            case SduiActionKinds.OpenForm:
                result = PublishFormRequest(action, itemContext);
                break;

            case SduiActionKinds.OpenUrl:
                result = PublishExternalUrl(action);
                break;

            case SduiActionKinds.RefreshSources:
            {
                var targets = action.Targets is { Count: > 0 }
                    ? action.Targets
                    : (IReadOnlyList<string>)(document?.Sources?.Select(source => source.Id).ToArray() ?? []);
                await RefreshSourcesCoreAsync(targets, ct).ConfigureAwait(false);
                result = Outcome<Unit>.Ok(Unit.Value);
                break;
            }

            case SduiActionKinds.SetUiState:
                result = ApplyUiStateAction(action);
                break;

            case SduiActionKinds.LiveDispatch:
                result = await ExecuteLiveDispatchAsync(action, itemContext, form, ct).ConfigureAwait(false);
                break;

            default:
                result = FailInvalid(InvalidPayloadDiagnostic);
                break;
        }

        if (result.IsOk &&
            action.Kind is SduiActionKinds.Rpc or SduiActionKinds.SettingsMutate &&
            action.OnSuccessRefresh is { Count: > 0 } refresh)
        {
            await RefreshSourcesCoreAsync(refresh, ct).ConfigureAwait(false);
            RebuildRenderItems();
        }

        return result;
    }

    /// <summary>
    /// ADR-0043：用表单值物化手动源的 <c>argsTemplate</c>，调用只读 RPC 并把结果写回该源。
    /// 表单值只存在于本次调用栈；成功/失败都走既有的源状态与渲染重建。
    /// </summary>
    private async Task<Outcome<Unit>> ExecuteSourceQueryAsync(
        PluginSduiDocument document,
        string sourceId,
        JsonElement form,
        CancellationToken ct)
    {
        var source = document.Sources?.FirstOrDefault(item =>
            string.Equals(item.Id, sourceId, StringComparison.Ordinal));
        if (source is null ||
            !string.Equals(source.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal) ||
            source.AutoLoad ||
            string.IsNullOrWhiteSpace(source.Endpoint))
        {
            return FailInvalid(FormSubmitMissingDiagnostic);
        }

        var context = CreateContext(item: null, form, result: null);
        var args = PluginSduiEvaluator.MaterializeTemplate(source.ArgsTemplate, context) ?? CreateEmptyObject();

        Outcome<JsonElement> outcome;
        try
        {
            outcome = await _gateway.InvokePluginRpcAsync(source.Endpoint!, args, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            outcome = Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, ActionFailedDiagnostic);
        }

        if (outcome.IsOk && outcome.Value is { } value)
        {
            lock (_stateLock)
            {
                _sourceData[source.Id] = value.Clone();
                _sourceErrors.Remove(source.Id);
            }
            UpdateState(current => current with
            {
                PendingFormRequest = null,
                FailureCode = null,
                DiagnosticKey = null,
            });
            RebuildRenderItems();
            return Outcome<Unit>.Ok(Unit.Value);
        }

        var failure = outcome.Error ?? new DshFailure(DshFailureCode.Unavailable, ActionFailedDiagnostic);
        lock (_stateLock)
        {
            _sourceErrors[source.Id] = failure.DiagnosticKey ?? SourceFailedDiagnostic;
            _sourceData.Remove(source.Id);
        }
        UpdateState(current => current with
        {
            PendingFormRequest = null,
            FailureCode = failure.Code.ToString(),
            DiagnosticKey = failure.DiagnosticKey,
        });
        RebuildRenderItems();
        return Outcome<Unit>.Fail(failure);
    }

    private async Task<Outcome<Unit>> ExecuteRpcActionAsync(
        SduiActionSpec action,
        JsonElement? itemContext,
        JsonElement? form,
        CancellationToken ct)
    {
        var endpoint = action.Endpoint?.Trim() ?? string.Empty;
        if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(endpoint))
        {
            var invalidFailure = new DshFailure(DshFailureCode.InvalidState, InvalidEndpointDiagnostic);
            PublishFailure(invalidFailure);
            PublishActionResult(
                success: false,
                endpoint,
                invalidFailure,
                elapsedMs: 0,
                detail: null);
            return Outcome<Unit>.Fail(invalidFailure);
        }

        var context = CreateContext(itemContext, form, null);
        var args = PluginSduiEvaluator.MaterializeTemplate(action.PayloadTemplate, context) ?? CreateEmptyObject();

        var stopwatch = Stopwatch.StartNew();
        Outcome<JsonElement> outcome;
        try
        {
            outcome = await _gateway
                .InvokePluginRpcAsync(endpoint, args, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            outcome = Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, ActionFailedDiagnostic);
        }
        finally
        {
            stopwatch.Stop();
        }

        var elapsedMs = stopwatch.ElapsedMilliseconds;

        if (!outcome.IsOk)
        {
            var failure = outcome.Error ?? new DshFailure(DshFailureCode.Unavailable, ActionFailedDiagnostic);
            PublishFailure(failure);
            PublishActionResult(
                success: false,
                endpoint,
                failure,
                elapsedMs,
                detail: null);
            return Outcome<Unit>.Fail(failure);
        }

        var resultElement = outcome.Value;
        lock (_stateLock)
        {
            _lastResult = resultElement.ValueKind is JsonValueKind.Undefined ? null : resultElement.Clone();
        }

        string? detail = null;
        if (!string.IsNullOrWhiteSpace(action.ToastResultBind))
        {
            var resultContext = CreateContext(itemContext, form, resultElement);
            var resolved = PluginSduiEvaluator.ResolvePath(action.ToastResultBind, resultContext);
            var text = PluginSduiEvaluator.FormatValue(resolved);
            if (!string.IsNullOrWhiteSpace(text))
            {
                detail = SecretRedactor.RedactAndTruncate(text.Trim(), MaxActionFeedbackLength);
            }
        }

        // 未配置 toastResultBind 或绑定值为空时，自动生成返回值摘要（脱敏、最多 3 个顶层字段）。
        detail ??= BuildActionResultSummary(resultElement);

        var actionResult = PublishActionResult(
            success: true,
            endpoint,
            failure: null,
            elapsedMs,
            detail);

        UpdateState(current => current with
        {
            StatusMessage = detail ?? actionResult.SummaryText,
            FailureCode = null,
            DiagnosticKey = null,
        });
        return Outcome<Unit>.Ok(Unit.Value);
    }

    /// <summary>
    /// 发布一次 RPC 动作的持久结果行：记录 <see cref="PluginSduiUiState.LastActionResult"/>、
    /// 自增 <see cref="PluginSduiUiState.ActionFeedbackSequence"/> 并重建当前页签渲染项（置顶第 0 条）。
    /// 端点与错误码在拼接摘要前统一脱敏截断。
    /// </summary>
    private SduiActionResultRenderItem PublishActionResult(
        bool success,
        string endpoint,
        DshFailure? failure,
        long elapsedMs,
        string? detail)
    {
        var safeEndpoint = SecretRedactor.RedactAndTruncate(endpoint, MaxActionFeedbackLength);
        var errorCode = failure is null
            ? null
            : TrimDiagnostic(failure.DiagnosticKey) ?? failure.Code.ToString();
        var safeErrorCode = string.IsNullOrWhiteSpace(errorCode)
            ? null
            : SecretRedactor.RedactAndTruncate(errorCode, MaxActionFeedbackLength);

        SduiActionResultRenderItem item;
        if (success)
        {
            item = string.IsNullOrWhiteSpace(detail)
                ? new SduiActionResultRenderItem(
                    true,
                    safeEndpoint,
                    ErrorCode: null,
                    elapsedMs,
                    $"成功 · {safeEndpoint} · {elapsedMs} ms")
                : new SduiActionResultRenderItem(
                    true,
                    safeEndpoint,
                    ErrorCode: null,
                    elapsedMs,
                    $"成功 · {safeEndpoint} · {elapsedMs} ms · {detail}");
        }
        else
        {
            var code = safeErrorCode ?? "unknown";
            item = new SduiActionResultRenderItem(
                false,
                safeEndpoint,
                safeErrorCode,
                elapsedMs,
                $"失败 · {safeEndpoint} · {code} · {elapsedMs} ms");
        }

        long sequence;
        lock (_stateLock)
        {
            _lastActionResult = item;
            sequence = ++_actionFeedbackSequence;
        }

        UpdateState(current => current with
        {
            LastActionResult = item,
            ActionFeedbackSequence = sequence,
        });
        RebuildRenderItems();
        return item;
    }

    /// <summary>把 RPC 返回值压缩成单行摘要：Object 取前 3 个顶层字段，嵌套集合只显示键名，敏感值固定 <c>***</c>。</summary>
    private static string? BuildActionResultSummary(JsonElement result)
    {
        switch (result.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var parts = new List<string>(3);
                foreach (var property in result.EnumerateObject())
                {
                    if (parts.Count >= 3)
                    {
                        break;
                    }

                    parts.Add(SummarizeResultProperty(property));
                }

                return parts.Count == 0 ? null : string.Join(" · ", parts);
            }

            case JsonValueKind.Array:
                return $"{result.GetArrayLength()} 项";

            case JsonValueKind.String:
            {
                var text = SecretRedactor.RedactAndTruncate(result.GetString() ?? string.Empty, MaxActionFeedbackLength);
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }

            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                return SecretRedactor.RedactAndTruncate(
                    SummarizeScalar(result),
                    MaxActionFeedbackLength);

            default:
                return null;
        }
    }

    private static string SummarizeResultProperty(JsonProperty property)
    {
        if (IsSensitivePropertyName(property.Name))
        {
            return $"{property.Name}=***";
        }

        return property.Value.ValueKind switch
        {
            JsonValueKind.Object or JsonValueKind.Array => property.Name,
            JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False =>
                $"{property.Name}={SecretRedactor.RedactAndTruncate(SummarizeScalar(property.Value), MaxActionSummaryValueLength)}",
            _ => property.Name,
        };
    }

    private static string SummarizeScalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => string.Empty,
    };

    /// <summary>
    /// 明确敏感词判定：避免把 <c>keyCount</c> / <c>keys</c> 等无害字段误判为凭据；
    /// 同时覆盖 <c>password</c> / <c>apiKey</c> / <c>token</c> / <c>authorization</c> 等常见命名。
    /// </summary>
    private static bool IsSensitivePropertyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var normalized = name.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
        if (normalized == "key")
        {
            return true;
        }

        return normalized.Contains("password", StringComparison.Ordinal) ||
               normalized.Contains("passwd", StringComparison.Ordinal) ||
               normalized.Contains("pwd", StringComparison.Ordinal) ||
               normalized.Contains("secret", StringComparison.Ordinal) ||
               normalized.Contains("token", StringComparison.Ordinal) ||
               normalized.Contains("apikey", StringComparison.Ordinal) ||
               normalized.Contains("credential", StringComparison.Ordinal) ||
               normalized.Contains("authorization", StringComparison.Ordinal) ||
               normalized.Contains("cookie", StringComparison.Ordinal) ||
               normalized.Contains("privatekey", StringComparison.Ordinal) ||
               normalized.Contains("accesskey", StringComparison.Ordinal);
    }

    private async Task<Outcome<Unit>> ExecuteSettingsMutateAsync(
        SduiActionSpec action,
        JsonElement? itemContext,
        JsonElement? form,
        CancellationToken ct)
    {
        var document = GetDocument();
        var settingsNamespace = !string.IsNullOrWhiteSpace(action.Endpoint)
            ? action.Endpoint!.Trim()
            : document?.SettingsNamespace?.Trim();
        if (string.IsNullOrWhiteSpace(settingsNamespace))
        {
            return FailInvalid(SettingsNamespaceMissingDiagnostic);
        }

        var context = CreateContext(itemContext, form, null);
        var payload = PluginSduiEvaluator.MaterializeTemplate(action.PayloadTemplate, context);
        if (payload is not { ValueKind: JsonValueKind.Object } payloadObject)
        {
            return FailInvalid(InvalidPayloadDiagnostic);
        }

        var ops = new List<SettingsPathOp>();
        foreach (var property in payloadObject.EnumerateObject())
        {
            ops.Add(SettingsPathOp.Set([property.Name], property.Value.Clone()));
        }
        if (ops.Count == 0)
        {
            return FailInvalid(InvalidPayloadDiagnostic);
        }

        Outcome<SettingsNamespaceView> outcome;
        try
        {
            outcome = await _gateway
                .MutateSettingsAsync(settingsNamespace, ops, GetSettingsRevision(settingsNamespace), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            outcome = Outcome<SettingsNamespaceView>.Fail(DshFailureCode.Unavailable, ActionFailedDiagnostic);
        }

        if (!outcome.IsOk || outcome.Value is null)
        {
            var failure = outcome.Error ?? new DshFailure(DshFailureCode.Unavailable, ActionFailedDiagnostic);
            PublishFailure(failure);
            return Outcome<Unit>.Fail(failure);
        }

        ApplySettingsView(outcome.Value);
        UpdateState(current => current with
        {
            StatusMessage = SettingsSavedStatus,
            FailureCode = null,
            DiagnosticKey = null,
        });
        return Outcome<Unit>.Ok(Unit.Value);
    }

    private Outcome<Unit> PublishFormRequest(SduiActionSpec action, JsonElement? itemContext)
    {
        if (string.IsNullOrWhiteSpace(action.SubmitAction) &&
            string.IsNullOrWhiteSpace(action.SubmitSource))
        {
            return FailInvalid(FormSubmitMissingDiagnostic);
        }

        var fields = (action.Fields ?? [])
            .Select(field => new PendingSduiFormFieldView(
                field.Key,
                field.Label,
                field.Type,
                field.Required,
                field.MaxLength,
                field.Options ?? [],
                field.DefaultValue,
                field.Placeholder,
                field.IsSecret))
            .ToArray();

        var request = new PendingSduiFormRequest(
            action.Id,
            action.Title,
            fields,
            action.SubmitAction?.Trim(),
            itemContext?.Clone(),
            action.SubmitSource?.Trim());

        UpdateState(current => current with
        {
            PendingFormRequest = request,
            PendingExternalUrl = null,
            FormFieldErrors = null,
            FailureCode = null,
            DiagnosticKey = null,
        });
        return Outcome<Unit>.Ok(Unit.Value);
    }

    private Outcome<Unit> PublishExternalUrl(SduiActionSpec action)
    {
        if (!PluginSduiValidator.IsAllowedHttpsUrl(action.Url))
        {
            return FailInvalid(InvalidUrlDiagnostic);
        }

        UpdateState(current => current with
        {
            PendingExternalUrl = new PendingSduiExternalUrl(action.Id, action.Url!.Trim()),
            PendingFormRequest = null,
            FailureCode = null,
            DiagnosticKey = null,
        });
        return Outcome<Unit>.Ok(Unit.Value);
    }

    private Outcome<Unit> ApplyUiStateAction(SduiActionSpec action)
    {
        if (string.IsNullOrWhiteSpace(action.StateKey))
        {
            return FailInvalid(InvalidPayloadDiagnostic);
        }

        SetUiStateValue(
            action.StateKey.Trim(),
            action.StateValue is { ValueKind: not JsonValueKind.Undefined } value ? value.Clone() : null);
        RebuildRenderItems();
        return Outcome<Unit>.Ok(Unit.Value);
    }

    private void SetUiStateValue(string stateKey, JsonElement? value)
    {
        lock (_stateLock)
        {
            if (value is { } element)
            {
                _uiState[stateKey] = element;
            }
            else
            {
                _uiState.Remove(stateKey);
            }
        }
    }

    private async Task EnsureSettingsBridgeViewsAsync(PluginSduiDocument document, CancellationToken ct)
    {
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in document.Tabs ?? [])
        {
            foreach (var block in tab.Blocks ?? [])
            {
                if (!string.Equals(block.Type, SduiBlockTypes.SettingsBridge, StringComparison.Ordinal))
                {
                    continue;
                }

                var bridgeNamespace = !string.IsNullOrWhiteSpace(block.Namespace)
                    ? block.Namespace!.Trim()
                    : document.SettingsNamespace?.Trim();
                if (!string.IsNullOrWhiteSpace(bridgeNamespace))
                {
                    namespaces.Add(bridgeNamespace!);
                }
            }
        }

        var pending = namespaces
            .Where(candidate => !IsSettingsViewLoaded(candidate))
            .ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        Outcome<SettingsDescribeSnapshotView> describe;
        try
        {
            describe = await _gateway.DescribeSettingsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            return;
        }

        if (!describe.IsOk || describe.Value is null)
        {
            return;
        }

        lock (_stateLock)
        {
            // 与详情页一致：字段可写性取 describe 快照的真实 Writable，绝不硬编码。
            _settingsWritable = describe.Value.Writable;
            foreach (var candidate in pending)
            {
                var view = describe.Value.Namespaces?.FirstOrDefault(item =>
                    string.Equals(item.Namespace, candidate, StringComparison.Ordinal));
                if (view is not null)
                {
                    _settingsViews[candidate] = view;
                }
            }
        }
    }

    private bool IsSettingsViewLoaded(string settingsNamespace)
    {
        lock (_stateLock)
        {
            return _settingsViews.ContainsKey(settingsNamespace);
        }
    }

    private async Task RefreshSourcesCoreAsync(IReadOnlyList<string> sourceIds, CancellationToken ct)
    {
        PluginSduiDocument? document;
        lock (_stateLock)
        {
            document = _document;
        }

        if (document is null || sourceIds.Count == 0)
        {
            return;
        }

        var selected = new List<SduiDataSource>();
        foreach (var id in sourceIds.Distinct(StringComparer.Ordinal))
        {
            var source = document.Sources?.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (source is not null)
            {
                selected.Add(source);
            }
        }

        if (selected.Count == 0)
        {
            return;
        }

        await Task.WhenAll(selected.Select(source => LoadSourceAsync(source, ct))).ConfigureAwait(false);
        RebuildRenderItems();
    }

    private async Task LoadSourceAsync(SduiDataSource source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(source.Kind, SduiDataSourceKinds.Inline, StringComparison.Ordinal))
        {
            // inline 数据随 Live 文档一次性到达：只写入内存，不发起任何 RPC 或 settings 调用。
            var inlineData = source.Data is { } data &&
                             data.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                ? data.Clone()
                : CreateEmptyObject();
            lock (_stateLock)
            {
                _sourceData[source.Id] = inlineData;
                _sourceErrors.Remove(source.Id);
            }
            return;
        }

        if (string.Equals(source.Kind, SduiDataSourceKinds.Settings, StringComparison.Ordinal))
        {
            await LoadSettingsSourceAsync(source, ct).ConfigureAwait(false);
            return;
        }

        if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(source.Endpoint))
        {
            RecordSourceError(source.Id, InvalidEndpointDiagnostic);
            return;
        }

        var context = CreateContext(null, null, null);
        var args = PluginSduiEvaluator.MaterializeTemplate(source.ArgsTemplate, context) ?? CreateEmptyObject();

        Outcome<JsonElement> outcome;
        try
        {
            outcome = await _gateway
                .InvokePluginRpcAsync(source.Endpoint!, args, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            RecordSourceError(source.Id, SourceFailedDiagnostic);
            return;
        }

        if (!outcome.IsOk)
        {
            RecordSourceError(source.Id, outcome.Error?.DiagnosticKey ?? SourceFailedDiagnostic);
            return;
        }

        lock (_stateLock)
        {
            _sourceData[source.Id] = outcome.Value.Clone();
            _sourceErrors.Remove(source.Id);
        }
    }

    private async Task LoadSettingsSourceAsync(SduiDataSource source, CancellationToken ct)
    {
        var settingsNamespace = source.Namespace?.Trim();
        if (string.IsNullOrWhiteSpace(settingsNamespace))
        {
            RecordSourceError(source.Id, SettingsNamespaceMissingDiagnostic);
            return;
        }

        Outcome<SettingsDescribeSnapshotView> describe;
        try
        {
            describe = await _gateway.DescribeSettingsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            RecordSourceError(source.Id, SourceFailedDiagnostic);
            return;
        }

        if (!describe.IsOk || describe.Value is null)
        {
            RecordSourceError(source.Id, describe.Error?.DiagnosticKey ?? SourceFailedDiagnostic);
            return;
        }

        var view = describe.Value.Namespaces?.FirstOrDefault(candidate =>
            string.Equals(candidate.Namespace, settingsNamespace, StringComparison.Ordinal));
        if (view is null)
        {
            RecordSourceError(source.Id, SettingsNamespaceMissingDiagnostic);
            return;
        }

        lock (_stateLock)
        {
            _settingsWritable = describe.Value.Writable;
            _settingsViews[settingsNamespace!] = view;
            _sourceData[source.Id] = BuildSettingsSourceData(view);
            _sourceErrors.Remove(source.Id);
        }
    }

    private void RecordSourceError(string sourceId, string diagnosticKey)
    {
        lock (_stateLock)
        {
            _sourceErrors[sourceId] = TrimDiagnostic(diagnosticKey) ?? SourceFailedDiagnostic;
            _sourceData.Remove(sourceId);
        }
    }

    /// <summary>
    /// 业务/空态诊断：&lt;namespace&gt;/&lt;reason&gt; 且 reason 表示未配置/无权限/暂无数据。
    /// 协议层（gateway/、typert/、transport）与面板自身诊断（plugin_sdui. / sdui.）不计入。
    /// </summary>
    private static bool IsBusinessStateDiagnostic(string diagnosticKey)
    {
        if (string.IsNullOrWhiteSpace(diagnosticKey))
        {
            return false;
        }

        var key = diagnosticKey.Trim();
        if (key.StartsWith("gateway/", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("typert/", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("transport", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("plugin_sdui.", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("sdui.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return MatchBusinessReason(BusinessReason(key)) is not null;
    }

    /// <summary>业务状态的中性文案：不展示技术错误码，也不建议“稍后重试”掩盖配置问题。</summary>
    private static string BusinessStateMessage(string diagnosticKey) =>
        MatchBusinessReason(BusinessReason(diagnosticKey)) switch
        {
            "unauthorized" or "forbidden" => "当前账号没有访问该数据的权限。请检查插件账号权限后重试。",
            "not-configured" or "not_configured" => "该数据源需要的凭据尚未配置。请先在插件配置中完成设置。",
            "empty" or "no-data" or "no_data" => "当前没有可显示的数据。",
            _ => "暂时没有可用数据。可能尚未配置账号，或服务当前不可用。",
        };

    /// <summary>把 <c>usage-unavailable</c> 这类带业务前缀的 reason 归一为稳定后缀。</summary>
    private static string? MatchBusinessReason(string reason)
    {
        foreach (var suffix in BusinessStateSuffixes)
        {
            if (string.Equals(reason, suffix, StringComparison.Ordinal) ||
                reason.EndsWith(string.Concat("-", suffix), StringComparison.Ordinal))
            {
                return suffix;
            }
        }

        return null;
    }

    private static string BusinessReason(string diagnosticKey)
    {
        var key = diagnosticKey.Trim();
        var slash = key.LastIndexOf('/');
        return (slash >= 0 ? key[(slash + 1)..] : key).ToLowerInvariant();
    }

    private void ApplySettingsView(SettingsNamespaceView view)
    {
        lock (_stateLock)
        {
            _settingsViews[view.Namespace] = view;
            var document = _document;
            if (document?.Sources is null)
            {
                return;
            }

            foreach (var source in document.Sources)
            {
                if (string.Equals(source.Kind, SduiDataSourceKinds.Settings, StringComparison.Ordinal) &&
                    string.Equals(source.Namespace?.Trim(), view.Namespace, StringComparison.Ordinal))
                {
                    _sourceData[source.Id] = BuildSettingsSourceData(view);
                    _sourceErrors.Remove(source.Id);
                }
            }
        }
    }

    private void RebuildRenderItems()
    {
        PluginSduiDocument? document;
        PluginSduiUiState state;
        Dictionary<string, JsonElement> sources;
        Dictionary<string, JsonElement> uiState;
        Dictionary<string, string> errors;
        Dictionary<string, SettingsNamespaceView> settingsViews;
        bool settingsWritable;
        SduiActionResultRenderItem? lastActionResult;
        lock (_stateLock)
        {
            document = _document;
            state = _state;
            sources = new Dictionary<string, JsonElement>(_sourceData, StringComparer.Ordinal);
            uiState = new Dictionary<string, JsonElement>(_uiState, StringComparer.Ordinal);
            errors = new Dictionary<string, string>(_sourceErrors, StringComparer.Ordinal);
            settingsViews = new Dictionary<string, SettingsNamespaceView>(_settingsViews, StringComparer.Ordinal);
            settingsWritable = _settingsWritable;
            lastActionResult = _lastActionResult;
        }

        if (document is null)
        {
            return;
        }

        var items = new List<SduiRenderItem>();
        if (lastActionResult is not null)
        {
            // 持久结果行置顶第 0 条：切页签/刷新后仍保留，直到下一次 RPC 动作覆盖。
            items.Add(lastActionResult);
        }

        // ADR-0042：后台探测全部失败时给出页级降级，而不是让用户对着一片空面板猜。
        if (string.Equals(state.ProbeState, ProbeStateAllFailed, StringComparison.Ordinal))
        {
            items.Add(new SduiStatusBannerRenderItem(
                "danger",
                "插件接口当前不可用",
                "只读试跑全部失败，面板数据可能不可用；可重试，或改用浏览器打开插件页面。"));
            items.Add(new SduiActionBarRenderItem(
            [
                new SduiButtonView(
                    "重试",
                    "text",
                    PluginProbeCoordinator.RetryActionId,
                    Confirm: false,
                    ConfirmTitle: null,
                    ConfirmMessage: null),
            ]));
        }

        // 业务状态卡可直接跳到同面板的配置页签；没有配置桥或已在该页时不显示入口。
        var settingsTabId = document.Tabs?
            .FirstOrDefault(tab => tab.Blocks?.Any(block =>
                string.Equals(block.Type, SduiBlockTypes.SettingsBridge, StringComparison.Ordinal)) == true)?.Id;
        foreach (var pair in errors.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var businessState = IsBusinessStateDiagnostic(pair.Value);
            items.Add(new SduiSourceErrorRenderItem(
                pair.Key,
                pair.Value,
                businessState
                    ? BusinessStateMessage(pair.Value)
                    : $"数据源 {pair.Key} 加载失败，请稍后重试（{pair.Value}）。")
            {
                IsBusinessState = businessState,
                SettingsTabId = businessState &&
                                !string.Equals(settingsTabId, state.ActiveTabId, StringComparison.Ordinal)
                    ? settingsTabId
                    : null,
            });
        }

        var context = new SduiEvalContext
        {
            Sources = BuildObjectRoot(sources),
            UiState = BuildObjectRoot(uiState),
        };

        var activeTab = document.Tabs?.FirstOrDefault(tab =>
            string.Equals(tab.Id, state.ActiveTabId, StringComparison.Ordinal));
        if (activeTab?.Blocks is { } blocks)
        {
            foreach (var block in blocks)
            {
                items.AddRange(BuildBlockItems(block, context, settingsViews, document, settingsWritable));
            }
        }

        UpdateState(current => current with { RenderItems = items });
    }

    private static IReadOnlyList<SduiRenderItem> BuildBlockItems(
        SduiBlockSpec block,
        SduiEvalContext context,
        IReadOnlyDictionary<string, SettingsNamespaceView> settingsViews,
        PluginSduiDocument document,
        bool settingsWritable)
    {
        if (!PluginSduiEvaluator.EvaluateCondition(block.VisibleWhen, context))
        {
            return [];
        }

        switch (block.Type)
        {
            case SduiBlockTypes.StatusBanner:
                return BuildStatusBanner(block, context);

            case SduiBlockTypes.QuotaBar:
                return [BuildQuotaBar(block, context)];

            case SduiBlockTypes.MetricGrid:
                return [new SduiMetricGridRenderItem(BuildMetricEntries(block, context))];

            case SduiBlockTypes.KeyValueList:
                return [new SduiKeyValueListRenderItem(BuildMetricEntries(block, context))];

            case SduiBlockTypes.SegmentedSwitch:
                return [BuildSegmentedSwitch(block, context)];

            case SduiBlockTypes.ListSection:
                return BuildListSection(block, context);

            case SduiBlockTypes.ActionBar:
                return [new SduiActionBarRenderItem(MapButtons(block.Actions))];

            case SduiBlockTypes.ExternalLink:
                return [new SduiExternalLinkRenderItem(
                    ResolveText(block.Label ?? block.Title, block.TitleBind, context),
                    block.Url ?? string.Empty)];

            case SduiBlockTypes.SettingsBridge:
                return BuildSettingsBridge(block, document, settingsViews, settingsWritable);

            default:
                return [];
        }
    }

    private static IReadOnlyList<SduiRenderItem> BuildStatusBanner(SduiBlockSpec block, SduiEvalContext context)
    {
        var title = ResolveText(block.Title, block.TitleBind, context);
        var subtitle = ResolveText(block.Subtitle, block.SubtitleBind, context);
        if (title.Length == 0 && subtitle.Length == 0)
        {
            return [];
        }

        var tone = string.IsNullOrWhiteSpace(block.Tone) ? "info" : block.Tone!.Trim();
        return [new SduiStatusBannerRenderItem(tone, title, subtitle)];
    }

    private static SduiQuotaBarRenderItem BuildQuotaBar(SduiBlockSpec block, SduiEvalContext context)
    {
        var percent = ResolveNumber(block.PercentBind, context) ?? 0d;
        percent = Math.Clamp(percent, 0d, 100d);
        var statusText = ResolveText(null, block.StatusBind, context);
        var resetAtText = PluginSduiEvaluator.FormatValue(
            PluginSduiEvaluator.ResolvePath(block.ResetAtBind, context),
            SduiValueFormats.RelativeTime);
        return new SduiQuotaBarRenderItem(block.Label ?? string.Empty, percent, statusText, resetAtText);
    }

    private static List<SduiMetricEntry> BuildMetricEntries(SduiBlockSpec block, SduiEvalContext context)
    {
        var items = new List<SduiMetricEntry>();
        foreach (var item in block.Items ?? [])
        {
            var value = PluginSduiEvaluator.ResolvePath(item.ValueBind, context);
            items.Add(new SduiMetricEntry(
                item.Label,
                PluginSduiEvaluator.FormatValue(value, item.Format, item.Unit),
                item.Unit,
                item.Monospace));
        }
        return items;
    }

    private static SduiSegmentedSwitchRenderItem BuildSegmentedSwitch(SduiBlockSpec block, SduiEvalContext context)
    {
        var selectedValue = string.Empty;
        if (!string.IsNullOrWhiteSpace(block.StateKey))
        {
            var resolved = PluginSduiEvaluator.ResolvePath("ui." + block.StateKey, context);
            if (resolved is { ValueKind: JsonValueKind.String } element)
            {
                selectedValue = element.GetString() ?? string.Empty;
            }
            else if (resolved is { } other && other.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                selectedValue = PluginSduiEvaluator.FormatValue(other);
            }
        }

        return new SduiSegmentedSwitchRenderItem(
            block.Label ?? string.Empty,
            block.StateKey ?? string.Empty,
            selectedValue,
            block.Options ?? [],
            block.OnChangeActionId);
    }

    private static List<SduiRenderItem> BuildListSection(SduiBlockSpec block, SduiEvalContext context)
    {
        var title = ResolveText(block.Title, block.TitleBind, context);
        var items = new List<SduiRenderItem>();
        if (title.Length > 0)
        {
            items.Add(new SduiListHeaderRenderItem(title));
        }

        var resolved = PluginSduiEvaluator.ResolvePath(block.ItemsBind, context);
        if (resolved is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            items.Add(new SduiListEmptyRenderItem(title, block.EmptyText ?? string.Empty));
            return items;
        }

        var actions = MapButtons(block.ItemActions);
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var rowContext = new SduiEvalContext
            {
                Sources = context.Sources,
                UiState = context.UiState,
                Item = element,
            };

            double? progress = null;
            if (ResolveNumber(block.ItemProgressBind, rowContext) is { } progressValue)
            {
                progress = Math.Clamp(progressValue, 0d, 100d);
            }

            items.Add(new SduiListRowRenderItem(
                index,
                element.Clone(),
                ResolveText(null, block.ItemTitleBind, rowContext),
                ResolveText(null, block.ItemSubtitleBind, rowContext),
                ResolveText(null, block.ItemBadgeBind, rowContext),
                progress,
                actions));
            index++;
        }

        return items;
    }

    private static List<SduiRenderItem> BuildSettingsBridge(
        SduiBlockSpec block,
        PluginSduiDocument document,
        IReadOnlyDictionary<string, SettingsNamespaceView> settingsViews,
        bool settingsWritable)
    {
        var settingsNamespace = !string.IsNullOrWhiteSpace(block.Namespace)
            ? block.Namespace!.Trim()
            : document.SettingsNamespace?.Trim();
        if (string.IsNullOrWhiteSpace(settingsNamespace))
        {
            return [];
        }

        var title = string.IsNullOrWhiteSpace(block.Title) ? settingsNamespace! : block.Title!.Trim();
        var items = new List<SduiRenderItem>
        {
            new SduiSettingsBridgeHeaderRenderItem(settingsNamespace!, title),
        };

        if (settingsViews.TryGetValue(settingsNamespace!, out var view))
        {
            var fields = PluginSettingsSchemaParser.ParseFields(
                view,
                profileWritable: settingsWritable,
                preferredLocale: "zh");
            foreach (var field in fields)
            {
                items.Add(new SduiSettingsBridgeFieldRenderItem(settingsNamespace!, field));
            }
        }

        return items;
    }

    private static SduiButtonView[] MapButtons(IReadOnlyList<SduiButtonItem>? buttons)
    {
        if (buttons is not { Count: > 0 })
        {
            return [];
        }

        return buttons
            .Select(button => new SduiButtonView(
                button.Label,
                button.Style,
                button.ActionId,
                button.Confirm,
                button.ConfirmTitle,
                button.ConfirmMessage))
            .ToArray();
    }

    private static string ResolveText(string? staticValue, string? bindPath, SduiEvalContext context)
    {
        if (!string.IsNullOrWhiteSpace(bindPath))
        {
            var value = PluginSduiEvaluator.ResolvePath(bindPath, context);
            var text = PluginSduiEvaluator.FormatValue(value);
            if (text.Length > 0)
            {
                return text;
            }
        }

        return staticValue?.Trim() ?? string.Empty;
    }

    private static double? ResolveNumber(string? bindPath, SduiEvalContext context)
    {
        var value = PluginSduiEvaluator.ResolvePath(bindPath, context);
        if (value is not { } element)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String &&
            double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private SduiEvalContext CreateContext(JsonElement? item, JsonElement? form, JsonElement? result)
    {
        Dictionary<string, JsonElement> sources;
        Dictionary<string, JsonElement> uiState;
        JsonElement? lastResult;
        lock (_stateLock)
        {
            sources = new Dictionary<string, JsonElement>(_sourceData, StringComparer.Ordinal);
            uiState = new Dictionary<string, JsonElement>(_uiState, StringComparer.Ordinal);
            lastResult = _lastResult;
        }

        return new SduiEvalContext
        {
            Sources = BuildObjectRoot(sources),
            UiState = BuildObjectRoot(uiState),
            Item = item,
            Form = form,
            Result = result ?? lastResult,
        };
    }

    private static JsonElement BuildObjectRoot(IReadOnlyDictionary<string, JsonElement> properties)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var pair in properties)
            {
                writer.WritePropertyName(pair.Key);
                if (pair.Value.ValueKind == JsonValueKind.Undefined)
                {
                    // JsonElement.WriteTo 对 Undefined 会抛异常；根对象里写 null 保持键存在。
                    writer.WriteNullValue();
                }
                else
                {
                    pair.Value.WriteTo(writer);
                }
            }
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static JsonElement BuildSettingsSourceData(SettingsNamespaceView view)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("namespace", view.Namespace);
            writer.WriteNumber("revision", view.Revision);
            writer.WritePropertyName("value");
            if (view.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                writer.WriteNullValue();
            }
            else
            {
                view.Value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static JsonElement? BuildFormElement(
        IReadOnlyList<PendingSduiFormFieldView> fields,
        IReadOnlyDictionary<string, string> fieldValues,
        out string? errorKey)
    {
        errorKey = null;
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                var provided = fieldValues.TryGetValue(field.Key, out var raw);
                var value = raw ?? string.Empty;

                if (!provided || (field.Required && string.IsNullOrWhiteSpace(value)))
                {
                    if (field.Required)
                    {
                        errorKey = FormFieldRequiredDiagnostic;
                        return null;
                    }
                    continue;
                }

                if (field.MaxLength is { } maxLength && value.Length > maxLength)
                {
                    errorKey = FormFieldTooLongDiagnostic;
                    return null;
                }

                switch (field.Type)
                {
                    case SduiFormFieldTypes.Bool:
                        if (!bool.TryParse(value.Trim(), out var boolean))
                        {
                            errorKey = FormInvalidValueDiagnostic;
                            return null;
                        }
                        writer.WriteBoolean(field.Key, boolean);
                        break;

                    case SduiFormFieldTypes.Number:
                        if (!decimal.TryParse(
                                value.Trim(),
                                NumberStyles.Float,
                                CultureInfo.InvariantCulture,
                                out var number))
                        {
                            errorKey = FormInvalidValueDiagnostic;
                            return null;
                        }
                        writer.WriteNumber(field.Key, number);
                        break;

                    case SduiFormFieldTypes.Select:
                        if (!field.Options.Any(option => string.Equals(option.Value, value, StringComparison.Ordinal)))
                        {
                            errorKey = FormInvalidValueDiagnostic;
                            return null;
                        }
                        writer.WriteString(field.Key, value);
                        break;

                    default:
                        writer.WriteString(field.Key, value);
                        break;
                }
            }
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static JsonElement CreateStringElement(string value)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(value);
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static JsonElement CreateEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    /// <summary>
    /// 应用一屏已校验的 Live 文档：重建文档、内存数据源与后台刷新，并同步 Live 路由状态。
    /// 只操作内存，不触碰静态缓存；切换页面时先取消旧刷新循环再重建计时器。
    /// </summary>
    private async Task ApplyLiveScreenAsync(LiveSduiScreenResponse screen, CancellationToken ct)
    {
        var document = screen.Document;
        var tabs = (document.Tabs ?? []).Select(tab => new SduiTabOption(tab.Id, tab.Label)).ToArray();
        var initialTabId = tabs.FirstOrDefault()?.Id;

        var initialUiState = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (document.InitialUiState is { ValueKind: JsonValueKind.Object } seed)
        {
            foreach (var property in seed.EnumerateObject())
            {
                initialUiState[property.Name] = property.Value.Clone();
            }
        }

        PluginSduiUiState snapshot;
        lock (_stateLock)
        {
            _document = document;
            _sourceData.Clear();
            _sourceErrors.Clear();
            _settingsViews.Clear();
            _settingsWritable = false;
            _uiState.Clear();
            foreach (var pair in initialUiState)
            {
                _uiState[pair.Key] = pair.Value;
            }

            _state = new PluginSduiUiState(
                IsLoading: _state.IsLoading,
                IsExecutingAction: _state.IsExecutingAction,
                Title: string.IsNullOrWhiteSpace(screen.Title)
                    ? document.Title ?? string.Empty
                    : screen.Title,
                Subtitle: document.Subtitle ?? string.Empty,
                PackageName: document.PluginPackage ?? _livePackage ?? string.Empty,
                PluginVersion: document.PluginVersion ?? string.Empty,
                DocumentSource: null)
            {
                Tabs = tabs,
                ActiveTabId = initialTabId,
                IsLiveMode = true,
                CanNavigateBack = _liveStack.Count > 1,
                LiveRoute = screen.Route,
                FormFieldErrors = null,
                FailureCode = null,
                DiagnosticKey = null,
                StatusMessage = null,
            };
            snapshot = _state;
        }
        StateChanged?.Invoke(snapshot);

        await ResetLiveTimersAsync().ConfigureAwait(false);

        try
        {
            await EnsureSettingsBridgeViewsAsync(document, ct).ConfigureAwait(false);
            var autoLoadIds = (document.Sources ?? [])
                .Where(source => source.AutoLoad)
                .Select(source => source.Id)
                .ToArray();
            await RefreshSourcesCoreAsync(autoLoadIds, ct).ConfigureAwait(false);
            StartTimers(document);
        }
        finally
        {
            RebuildRenderItems();
        }
    }

    /// <summary>取消旧文档的后台刷新循环并换用新的取消源，随后由调用方重新启动计时器。</summary>
    private async Task ResetLiveTimersAsync()
    {
        CancellationTokenSource previousTimerCts;
        Task[] pendingTasks;
        lock (_stateLock)
        {
            previousTimerCts = _timerCts;
            _timerCts = new CancellationTokenSource();
            pendingTasks = _timerTasks.ToArray();
            _timerTasks.Clear();
        }

        await previousTimerCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(pendingTasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 旧刷新循环以取消结束，属于正常切换路径。
        }
        previousTimerCts.Dispose();
    }

    /// <summary>按路由重新请求一屏；发现声明或包名缺失时 fail-closed。</summary>
    private async Task<Outcome<LiveSduiScreenResponse>> RenderLiveAsync(
        string route,
        IReadOnlyDictionary<string, JsonElement>? parameters,
        CancellationToken ct)
    {
        SduiLiveDiscoveryDescriptor? discovery;
        string? packageName;
        string? locale;
        lock (_stateLock)
        {
            discovery = _liveDiscovery;
            packageName = _livePackage;
            locale = _liveLocale;
        }

        if (discovery is null || string.IsNullOrWhiteSpace(packageName))
        {
            return Outcome<LiveSduiScreenResponse>.Fail(
                DshFailureCode.InvalidState,
                LiveSduiDiagnostics.LiveInvalidDocument);
        }

        return await _liveClient.RenderAsync(
            discovery,
            new LiveSduiRenderRequest(packageName, route, CloneLiveParameters(parameters), locale),
            ct).ConfigureAwait(false);
    }

    /// <summary>Live 模式下的“刷新全部”：只重新渲染当前栈顶并替换该帧，不重放动作。</summary>
    private async Task<Outcome<Unit>> RefreshLiveTopAsync(CancellationToken ct)
    {
        LiveRouteFrame? top;
        lock (_stateLock)
        {
            top = _liveStack.Count > 0 ? _liveStack[^1] : null;
        }

        UpdateState(current => current with
        {
            IsLoading = true,
            FailureCode = null,
            DiagnosticKey = null,
        });
        try
        {
            if (top is null)
            {
                var missing = new DshFailure(
                    DshFailureCode.InvalidState,
                    LiveSduiDiagnostics.LiveInvalidDocument);
                PublishFailure(missing);
                return Outcome<Unit>.Fail(missing);
            }

            var rendered = await RenderLiveAsync(top.Route, top.Params, ct).ConfigureAwait(false);
            if (!rendered.IsOk || rendered.Value is null)
            {
                var failure = rendered.Error ??
                              new DshFailure(DshFailureCode.Unavailable, LiveSduiDiagnostics.LiveRenderFailed);
                PublishFailure(failure);
                return Outcome<Unit>.Fail(failure);
            }

            var screen = rendered.Value;
            ReplaceLiveTopFrame(screen, top.Params);
            await ApplyLiveScreenAsync(screen, ct).ConfigureAwait(false);
            return Outcome<Unit>.Ok(Unit.Value);
        }
        finally
        {
            UpdateState(current => current with { IsLoading = false });
        }
    }

    private int GetLiveStackDepth()
    {
        lock (_stateLock)
        {
            return _liveStack.Count;
        }
    }

    private void ReplaceLiveTopFrame(
        LiveSduiScreenResponse screen,
        IReadOnlyDictionary<string, JsonElement>? parameters)
    {
        lock (_stateLock)
        {
            if (_liveStack.Count == 0)
            {
                return;
            }

            _liveStack[^1] = new LiveRouteFrame(
                screen.Route,
                CloneLiveParameters(parameters),
                screen.StateToken,
                screen);
        }
    }

    private bool TryPushLiveFrame(LiveRouteFrame frame)
    {
        lock (_stateLock)
        {
            if (_liveStack.Count >= LiveSduiDiagnostics.MaxRouteStackDepth)
            {
                return false;
            }

            _liveStack.Add(frame);
            return true;
        }
    }

    private bool TryPopLiveFrame(out LiveRouteFrame previous)
    {
        lock (_stateLock)
        {
            if (_liveStack.Count <= 1)
            {
                previous = null!;
                return false;
            }

            _liveStack.RemoveAt(_liveStack.Count - 1);
            previous = _liveStack[^1];
            return true;
        }
    }

    /// <summary>
    /// 执行一次 <c>live_dispatch</c>：单飞拒绝并发请求，按当前栈顶路由与令牌派发，
    /// 再按结果处理字段级校验、冲突刷新与导航效果。敏感载荷只留在本次调用栈。
    /// </summary>
    private async Task<Outcome<Unit>> ExecuteLiveDispatchAsync(
        SduiActionSpec action,
        JsonElement? itemContext,
        JsonElement? form,
        CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _liveDispatchInFlight, 1, 0) != 0)
        {
            // 并发请求直接拒绝：不重复发送、不覆盖进行中的动作状态。
            return Outcome<Unit>.Fail(DshFailureCode.Busy, LiveDispatchBusyDiagnostic);
        }

        try
        {
            LiveRouteFrame? currentFrame;
            SduiLiveDiscoveryDescriptor? discovery;
            string? packageName;
            lock (_stateLock)
            {
                discovery = _liveDiscovery;
                packageName = _livePackage;
                currentFrame = _liveStack.Count > 0 ? _liveStack[^1] : null;
            }

            if (discovery is null || string.IsNullOrWhiteSpace(packageName) || currentFrame is null)
            {
                return FailInvalid(LiveSduiDiagnostics.LiveInvalidDocument);
            }

            var current = currentFrame;

            JsonElement? payload = null;
            if (action.PayloadTemplate is { } template &&
                template.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                payload = PluginSduiEvaluator.MaterializeTemplate(
                    template,
                    CreateContext(itemContext, form, null));
            }
            else if (form is { } formValue)
            {
                payload = formValue;
            }
            else if (itemContext is { } contextValue)
            {
                payload = contextValue;
            }

            var request = new LiveSduiDispatchRequest(
                packageName,
                current.Route,
                action.Id,
                current.StateToken,
                payload?.Clone());
            var outcome = await _liveClient
                .DispatchAsync(discovery, request, ct)
                .ConfigureAwait(false);

            if (!outcome.IsOk || outcome.Value is null)
            {
                var failure = outcome.Error ??
                              new DshFailure(DshFailureCode.Unavailable, LiveSduiDiagnostics.LiveRenderFailed);
                if (string.Equals(
                        failure.DiagnosticKey,
                        LiveSduiDiagnostics.LiveDispatchConflict,
                        StringComparison.Ordinal))
                {
                    var refreshed = await RenderLiveAsync(current.Route, current.Params, ct).ConfigureAwait(false);
                    if (refreshed.IsOk && refreshed.Value is { } freshScreen)
                    {
                        ReplaceLiveTopFrame(freshScreen, current.Params);
                        await ApplyLiveScreenAsync(freshScreen, ct).ConfigureAwait(false);
                    }

                    // 冲突诊断必须保留：即使刷新成功，也告知上层本次写结果已被丢弃。
                    var conflict = new DshFailure(
                        failure.Code,
                        LiveSduiDiagnostics.LiveDispatchConflict,
                        failure.Retryable);
                    PublishFailure(conflict);
                    return Outcome<Unit>.Fail(conflict);
                }

                PublishFailure(failure);
                return Outcome<Unit>.Fail(failure);
            }

            var response = outcome.Value;
            switch (response.Outcome)
            {
                case LiveSduiOutcomes.ValidationError:
                {
                    var fieldErrors = SanitizeLiveFieldErrors(response.FieldErrors);
                    var message = RedactLiveMessage(response.Message);
                    UpdateState(state => state with
                    {
                        FormFieldErrors = fieldErrors,
                        FailureCode = DshFailureCode.InvalidState.ToString(),
                        DiagnosticKey = null,
                        StatusMessage = message,
                    });
                    return Outcome<Unit>.Fail(DshFailureCode.InvalidState);
                }

                case LiveSduiOutcomes.Error:
                {
                    var message = RedactLiveMessage(response.Message);
                    UpdateState(state => state with
                    {
                        FailureCode = DshFailureCode.InvalidState.ToString(),
                        DiagnosticKey = null,
                        StatusMessage = message,
                    });
                    return Outcome<Unit>.Fail(DshFailureCode.InvalidState);
                }

                case LiveSduiOutcomes.Ok:
                    break;

                default:
                {
                    var failure = new DshFailure(
                        DshFailureCode.InvalidState,
                        LiveSduiDiagnostics.LiveInvalidDocument);
                    PublishFailure(failure);
                    return Outcome<Unit>.Fail(failure);
                }
            }

            UpdateState(state => state with
            {
                PendingFormRequest = null,
                FormFieldErrors = null,
            });
            return await ApplyLiveEffectAsync(response, current, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _liveDispatchInFlight, 0);
        }
    }

    /// <summary>按成功响应的 effect 执行 replace / push / pop / pop_and_refresh / noop。</summary>
    private async Task<Outcome<Unit>> ApplyLiveEffectAsync(
        LiveSduiDispatchResponse response,
        LiveRouteFrame current,
        CancellationToken ct)
    {
        var effect = response.Effect;
        if (effect is null || string.Equals(effect.Kind, LiveSduiEffectKinds.Noop, StringComparison.Ordinal))
        {
            var message = RedactLiveMessage(response.Message);
            if (message is not null)
            {
                UpdateState(state => state with
                {
                    StatusMessage = message,
                    FailureCode = null,
                    DiagnosticKey = null,
                });
            }
            return Outcome<Unit>.Ok(Unit.Value);
        }

        switch (effect.Kind)
        {
            case LiveSduiEffectKinds.Replace:
            {
                var route = string.IsNullOrWhiteSpace(effect.Route) ? current.Route : effect.Route;
                var parameters = CloneLiveParameters(effect.Params ?? current.Params);
                var screen = effect.Screen;
                if (screen is null)
                {
                    var rendered = await RenderLiveAsync(route, parameters, ct).ConfigureAwait(false);
                    if (!rendered.IsOk || rendered.Value is null)
                    {
                        return FailLiveNavigation(rendered.Error);
                    }
                    screen = rendered.Value;
                }

                ReplaceLiveTopFrame(screen, parameters);
                await ApplyLiveScreenAsync(screen, ct).ConfigureAwait(false);
                return Outcome<Unit>.Ok(Unit.Value);
            }

            case LiveSduiEffectKinds.Push:
            {
                if (GetLiveStackDepth() >= LiveSduiDiagnostics.MaxRouteStackDepth)
                {
                    var limit = new DshFailure(
                        DshFailureCode.InvalidState,
                        LiveSduiDiagnostics.LiveStackLimit);
                    PublishFailure(limit);
                    return Outcome<Unit>.Fail(limit);
                }

                var parameters = CloneLiveParameters(effect.Params);
                var route = effect.Route;
                var screen = effect.Screen;
                if (screen is null)
                {
                    if (string.IsNullOrWhiteSpace(route))
                    {
                        return FailInvalid(LiveSduiDiagnostics.LiveInvalidDocument);
                    }
                    var rendered = await RenderLiveAsync(route, parameters, ct).ConfigureAwait(false);
                    if (!rendered.IsOk || rendered.Value is null)
                    {
                        return FailLiveNavigation(rendered.Error);
                    }
                    screen = rendered.Value;
                }

                if (!TryPushLiveFrame(new LiveRouteFrame(
                        string.IsNullOrWhiteSpace(route) ? screen.Route : route,
                        parameters,
                        screen.StateToken,
                        screen)))
                {
                    var limit = new DshFailure(
                        DshFailureCode.InvalidState,
                        LiveSduiDiagnostics.LiveStackLimit);
                    PublishFailure(limit);
                    return Outcome<Unit>.Fail(limit);
                }

                await ApplyLiveScreenAsync(screen, ct).ConfigureAwait(false);
                return Outcome<Unit>.Ok(Unit.Value);
            }

            case LiveSduiEffectKinds.Pop:
            {
                if (!TryPopLiveFrame(out var previous))
                {
                    return Outcome<Unit>.Ok(Unit.Value);
                }

                await ApplyLiveScreenAsync(previous.Screen, ct).ConfigureAwait(false);
                return Outcome<Unit>.Ok(Unit.Value);
            }

            case LiveSduiEffectKinds.PopAndRefresh:
            {
                if (!TryPopLiveFrame(out var previous))
                {
                    return Outcome<Unit>.Ok(Unit.Value);
                }

                var rendered = await RenderLiveAsync(previous.Route, previous.Params, ct).ConfigureAwait(false);
                if (!rendered.IsOk || rendered.Value is null)
                {
                    return FailLiveNavigation(rendered.Error);
                }

                var screen = rendered.Value;
                ReplaceLiveTopFrame(screen, previous.Params);
                await ApplyLiveScreenAsync(screen, ct).ConfigureAwait(false);
                return Outcome<Unit>.Ok(Unit.Value);
            }

            default:
                return Outcome<Unit>.Ok(Unit.Value);
        }
    }

    /// <summary>导航请求失败时发布稳定诊断并返回失败，避免页面停留在半更新状态。</summary>
    private Outcome<Unit> FailLiveNavigation(DshFailure? failure)
    {
        var resolved = failure ??
                       new DshFailure(DshFailureCode.Unavailable, LiveSduiDiagnostics.LiveRenderFailed);
        PublishFailure(resolved);
        return Outcome<Unit>.Fail(resolved);
    }

    /// <summary>复制路由参数，隔离调用方后续修改；空字典归一为 <see langword="null"/>。</summary>
    private static IReadOnlyDictionary<string, JsonElement>? CloneLiveParameters(
        IReadOnlyDictionary<string, JsonElement>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return null;
        }

        var copy = new Dictionary<string, JsonElement>(parameters.Count, StringComparer.Ordinal);
        foreach (var pair in parameters)
        {
            copy[pair.Key] = pair.Value.Clone();
        }
        return copy;
    }

    /// <summary>字段级错误只保留有界条数与脱敏截断后的文本，绝不回显原始敏感输入。</summary>
    private static IReadOnlyDictionary<string, string>? SanitizeLiveFieldErrors(
        IReadOnlyDictionary<string, string>? fieldErrors)
    {
        if (fieldErrors is null || fieldErrors.Count == 0)
        {
            return null;
        }

        var sanitized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in fieldErrors)
        {
            if (sanitized.Count >= 32)
            {
                break;
            }

            var key = SecretRedactor.RedactAndTruncate(
                pair.Key?.Trim() ?? string.Empty,
                MaxActionFeedbackLength);
            if (key.Length == 0)
            {
                continue;
            }

            sanitized[key] = SecretRedactor.RedactAndTruncate(
                pair.Value ?? string.Empty,
                MaxDiagnosticLength);
        }

        return sanitized.Count == 0 ? null : sanitized;
    }

    private static string? RedactLiveMessage(string? message) =>
        string.IsNullOrWhiteSpace(message)
            ? null
            : SecretRedactor.RedactAndTruncate(message.Trim(), MaxDiagnosticLength);

    private void StartTimers(PluginSduiDocument document)
    {
        var token = _timerCts.Token;
        foreach (var source in document.Sources ?? [])
        {
            if (source.RefreshIntervalSec is not { } seconds ||
                seconds < PluginSduiValidator.MinRefreshIntervalSec ||
                string.IsNullOrWhiteSpace(source.Id))
            {
                continue;
            }

            var sourceId = source.Id;
            var interval = TimeSpan.FromSeconds(seconds);
            var task = Task.Run(() => RunRefreshLoopAsync(sourceId, interval, token), token);
            lock (_stateLock)
            {
                _timerTasks.Add(task);
            }
        }
    }

    private async Task RunRefreshLoopAsync(string sourceId, TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                await RefreshSourcesCoreAsync([sourceId], ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 释放/取消时安静停止后台刷新循环。
        }
    }

    private long? GetSettingsRevision(string settingsNamespace)
    {
        lock (_stateLock)
        {
            return _settingsViews.TryGetValue(settingsNamespace, out var view) ? view.Revision : null;
        }
    }

    private PluginSduiDocument? GetDocument()
    {
        lock (_stateLock)
        {
            return _document;
        }
    }

    private Outcome<Unit> FailInvalid(string diagnosticKey)
    {
        var failure = new DshFailure(DshFailureCode.InvalidState, diagnosticKey);
        PublishFailure(failure);
        return Outcome<Unit>.Fail(failure);
    }

    private void PublishFailure(DshFailure failure)
    {
        UpdateState(current => current with
        {
            FailureCode = failure.Code.ToString(),
            DiagnosticKey = TrimDiagnostic(failure.DiagnosticKey),
            StatusMessage = null,
        });
    }

    private static string? TrimDiagnostic(string? diagnosticKey)
    {
        if (string.IsNullOrWhiteSpace(diagnosticKey))
        {
            return null;
        }

        return SecretRedactor.RedactAndTruncate(diagnosticKey.Trim(), MaxDiagnosticLength);
    }

    private void UpdateState(Func<PluginSduiUiState, PluginSduiUiState> transform)
    {
        PluginSduiUiState snapshot;
        lock (_stateLock)
        {
            snapshot = transform(_state);
            _state = snapshot;
        }
        StateChanged?.Invoke(snapshot);
    }

    /// <summary>停止后台刷新（取消即停）并释放同步原语。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _timerCts.CancelAsync().ConfigureAwait(false);

        if (_probeCoordinator is not null)
        {
            _probeCoordinator.StateChanged -= OnProbeStateChanged;
        }

        Task[] tasks;
        lock (_stateLock)
        {
            tasks = _timerTasks.ToArray();
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 后台刷新循环以取消结束，属于正常释放路径。
        }

        _timerCts.Dispose();
        _opGate.Dispose();
    }
}
