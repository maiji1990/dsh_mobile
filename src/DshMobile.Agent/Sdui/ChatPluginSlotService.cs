#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using System.Buffers;
using System.Globalization;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>对话顶栏的单个第三方插件状态胶囊快照（不可变）。</summary>
public sealed record ChatPluginPillItem
(
    string PackageName,
    string? PluginVersion,
    string? TabId,
    string Label,
    string ValueText,
    string Tone,
    bool IsStale
);

/// <summary>对话输入区快捷托盘中的单个第三方插件动作快照（不可变）。</summary>
public sealed record ChatPluginComposerActionItem
(
    string PackageName,
    string? PluginVersion,
    string ActionId,
    string Label,
    string Kind,
    string? Command,
    string? TabId
);

/// <summary>溢出胶囊弹窗中的单个插件面板入口快照（不可变）。</summary>
public sealed record ChatPluginPanelEntry
(
    string PackageName,
    string? PluginVersion,
    string Label,
    string? TabId
);

/// <summary>时间线工具富卡片的一行键值（不可变，文本已脱敏并限长）。</summary>
public sealed record ChatPluginToolCardRow(string Label, string Value, bool Monospace);

/// <summary>时间线工具结果富卡片快照（不可变）；由 <see cref="ChatPluginSlotService.TryRenderToolCard" /> 产出。</summary>
public sealed record ChatPluginToolCardData
(
    string PackageName,
    string Title,
    string? StatusText,
    int? Percent,
    IReadOnlyList<ChatPluginToolCardRow> Rows
);

/// <summary>
///     一次对话插件槽聚合快照（不可变）：<see cref="Revision" /> 单调递增，订阅方据此丢弃迟到结果。
///     未启用时固定为 <see cref="Disabled" />。
/// </summary>
public sealed record ChatPluginSlotsSnapshot
(
    bool Enabled,
    IReadOnlyList<ChatPluginPillItem> Pills,
    int OverflowPillCount,
    IReadOnlyList<ChatPluginComposerActionItem> ComposerActions,
    long Revision,
    IReadOnlyList<ChatPluginPanelEntry>? PanelEntries = null
)
{
    /// <summary>开关关闭或无可用文档时的共享空快照。</summary>
    public static ChatPluginSlotsSnapshot Disabled { get; } = new(false, [], 0, [], 0, []);
}

/// <summary>
///     对话界面第三方插件受控原生扩展槽协调器（ADR-0046）：只消费已启用插件**已落盘**的 SDUI 文档，
///     汇总状态胶囊、快捷托盘动作与工具富卡片索引；状态胶囊按单源冷却异步刷新，失败静默降级。
///     本服务绝不触发 describe/派生，也绝不把工具输出或敏感明文写入日志。
/// </summary>
public sealed class ChatPluginSlotService : IDisposable
{
    /// <summary>对话页全局最多展示的状态胶囊数量。</summary>
    public const int MaxDisplayedStatusPills = 3;

    /// <summary>对话页全局最多展示的快捷托盘动作数量。</summary>
    public const int MaxComposerActions = 4;

    /// <summary>状态胶囊缺省刷新间隔（秒）。</summary>
    public const int DefaultPillRefreshIntervalSec = 120;

    /// <summary>单个状态胶囊取值的最大展示长度，超出即截断。</summary>
    public const int MaxPillValueLength = 64;

    /// <summary>工具富卡片行标签最大长度。</summary>
    public const int MaxToolRowLabelLength = 24;

    /// <summary>工具富卡片行取值最大长度。</summary>
    public const int MaxToolRowValueLength = 120;

    /// <summary>工具富卡片标题最大长度。</summary>
    public const int MaxToolCardTitleLength = 40;

    /// <summary>工具富卡片状态文本最大长度。</summary>
    public const int MaxToolStatusLength = 40;

    /// <summary>允许解析为工具富卡片的原始输出最大字符数，避免超长文本进入 JSON 解析。</summary>
    public const int MaxToolOutputCharacters = 256 * 1024;

    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();
    private readonly Func<string, string?, PluginSduiDocument?>? _builtinFallback;
    private readonly SemaphoreSlim _descriptorRefreshGate = new(1, 1);
    private readonly IPluginExtensionGateway _gateway;
    private readonly Func<bool> _isFeatureEnabled;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, PillRuntimeState> _pillRuntime = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _rpcLimiter = new(2, 2);

    private readonly Lock _stateLock = new();

    private readonly PluginSduiStore _store;
    private readonly TimeProvider _timeProvider;
    private ChatPluginComposerActionItem[] _composerActions = [];
    private int _disposed;

    private PillCandidate[] _pillCandidates = [];
    private long _revision;

    private ChatPluginSlotsSnapshot _snapshot = ChatPluginSlotsSnapshot.Disabled;
    private ToolRendererEntry[] _toolRenderers = [];

    /// <summary>
    ///     创建协调器。<paramref name="isFeatureEnabled" /> 复用 <c>UiPrefs.ChatPluginSlotsEnabled</c> 的读取委托；
    ///     <paramref name="timeProvider" /> 用于冷却与相对时间格式化（测试可注入 <c>FakeTimeProvider</c>）；
    ///     <paramref name="builtinFallback" /> 为可选的宿主内置文档回退，缺省使用 <see cref="BuiltinPluginSduiCatalog.TryCreateDocument" />。
    /// </summary>
    public ChatPluginSlotService
    (
        PluginSduiStore store,
        IPluginExtensionGateway gateway,
        Func<bool> isFeatureEnabled,
        TimeProvider? timeProvider = null,
        Action<string>? log = null,
        Func<string, string?, PluginSduiDocument?>? builtinFallback = null
    )
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _isFeatureEnabled = isFeatureEnabled ?? throw new ArgumentNullException(nameof(isFeatureEnabled));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _log = log;
        _builtinFallback = builtinFallback ?? BuiltinPluginSduiCatalog.TryCreateDocument;
    }

    /// <summary>当前不可变快照；读取无锁，订阅方按引用比较即可判断是否变化。</summary>
    public ChatPluginSlotsSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>单源 RPC 超时；默认 4 秒。仅供测试覆盖，生产不修改。</summary>
    internal TimeSpan RpcTimeout { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>释放并发闸门并清空内存索引；释放后 <see cref="TryRenderToolCard" /> 一律返回空。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        lock (_stateLock)
        {
            _pillCandidates = [];
            _composerActions = [];
            Volatile.Write(ref _toolRenderers, []);
            _pillRuntime.Clear();
        }

        _descriptorRefreshGate.Dispose();
        _rpcLimiter.Dispose();
    }

    /// <summary>快照变化时触发；回调可能在后台线程执行，宿主自行切主线程，异常不影响本服务。</summary>
    public event Action? StateChanged;

    /// <summary>
    ///     聚合已启用插件的对话槽声明：只读取本地版本化缓存或包内置 <c>dshmobile.sdui.json</c>，
    ///     绝不触发 describe/派生；开关关闭时清空全部索引与运行时状态。
    /// </summary>
    public async Task RefreshDescriptorsAsync
    (
        IReadOnlyList<PluginEntryView> installedPlugins,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(installedPlugins);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!IsFeatureEnabled())
        {
            ClearAll(true);
            return;
        }

        await _descriptorRefreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsFeatureEnabled())
            {
                ClearAll(true);
                return;
            }

            // 确定性顺序：先按包名字典序，再保留文档内声明顺序。禁用/精简禁用插件一律不读取。
            var orderedPlugins = installedPlugins
                                .Where
                                     (plugin => plugin is { Enabled: true, IsTrimmedByNativeMode: false } &&
                                                PluginPackageValidator.IsValidPackageName(plugin.PackageName)
                                     )
                                .GroupBy(plugin => plugin.PackageName, StringComparer.Ordinal)
                                .Select(group => group.First())
                                .OrderBy(plugin => plugin.PackageName, StringComparer.Ordinal)
                                .ToArray();

            var pillCandidates = new List<PillCandidate>();
            var composerActions = new List<ChatPluginComposerActionItem>();
            var toolRenderers = new List<ToolRendererEntry>();

            foreach (var plugin in orderedPlugins)
            {
                ct.ThrowIfCancellationRequested();

                PluginSduiLoadResult loadResult;
                try
                {
                    loadResult = await _store
                                      .LoadAsync(plugin.PackageName, plugin.Version, ct)
                                      .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 本地缓存/清单读取失败只影响该插件，静默跳过，绝不影响消息流。
                    continue;
                }

                var document = ResolveDescriptorDocument(plugin, loadResult);
                if (document?.ChatSlots is not { } chatSlots) continue;

                AppendStatusPills(plugin, document, chatSlots, pillCandidates);
                AppendComposerActions(plugin, chatSlots, composerActions);
                AppendToolRenderers(plugin, document, chatSlots, toolRenderers);
            }

            toolRenderers.Sort
                (static (left, right) =>
                 {
                     var packageOrder = string.Compare(left.PackageName, right.PackageName, StringComparison.Ordinal);
                     return packageOrder != 0 ? packageOrder : left.Order.CompareTo(right.Order);
                 }
                );

            var liveKeys = pillCandidates.Select(candidate => candidate.Key).ToHashSet(StringComparer.Ordinal);
            lock (_stateLock)
            {
                foreach (var staleKey in _pillRuntime.Keys.Where(key => !liveKeys.Contains(key)).ToArray())
                    _pillRuntime.Remove(staleKey);

                _pillCandidates = pillCandidates.ToArray();
                _composerActions = composerActions.Take(MaxComposerActions).ToArray();
                Volatile.Write(ref _toolRenderers, toolRenderers.ToArray());
            }

            _log?.Invoke
                (
                 $"chat_plugin_slots.descriptors plugins={orderedPlugins.Length} " +
                 $"pills={pillCandidates.Count} actions={composerActions.Count} renderers={toolRenderers.Count}"
                );

            PublishFromCurrentState(true);
        }
        finally
        {
            _descriptorRefreshGate.Release();
        }
    }

    /// <summary>
    ///     按每个胶囊自身的冷却间隔刷新前若干个状态胶囊：并发 ≤2、单源超时 4 秒、失败保留旧值并标记陈旧，
    ///     无历史值时保持空值；任何异常都不向聊天主流程抛出（调用方取消除外）。
    /// </summary>
    public async Task RefreshStatusPillsAsync(bool force, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!IsFeatureEnabled())
        {
            ClearAll(true);
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var due = new List<PillCandidate>(MaxDisplayedStatusPills);
        lock (_stateLock)
        {
            foreach (var candidate in _pillCandidates)
            {
                if (due.Count >= MaxDisplayedStatusPills) break;

                if (!force &&
                    _pillRuntime.TryGetValue(candidate.Key, out var runtime) &&
                    runtime.LastFetchedAt is { } lastFetchedAt &&
                    now - lastFetchedAt < GetPillCooldown(candidate.Spec))
                    continue;

                due.Add(candidate);
            }
        }

        if (due.Count == 0) return;

        await Task.WhenAll(due.Select(candidate => RefreshOnePillAsync(candidate, ct))).ConfigureAwait(false);
        PublishFromCurrentState(true);
    }

    /// <summary>
    ///     纯内存、无锁、线程安全的时间线工具富卡片渲染：未启用、无匹配渲染器、原始输出不是 JSON 对象，
    ///     或没有任何有效行/百分比/状态文本时立即返回 <see langword="null" />，由宿主静默回退原工具行。
    /// </summary>
    public ChatPluginToolCardData? TryRenderToolCard(string toolName, string? rawOutput)
    {
        if (Volatile.Read(ref _disposed) != 0) return null;

        if (!IsFeatureEnabled() || string.IsNullOrWhiteSpace(toolName) || string.IsNullOrWhiteSpace(rawOutput))
            return null;

        if (rawOutput.Length > MaxToolOutputCharacters) return null;

        var renderers = Volatile.Read(ref _toolRenderers);
        var renderer = MatchToolRenderer(renderers, toolName);
        if (renderer is null) return null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawOutput);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var context = new SduiEvalContext { Result = root };
            var now = _timeProvider.GetUtcNow();
            var rows = (from item in renderer.Spec.Items
                        where !string.IsNullOrWhiteSpace(item.ValueBind)
                        let formatted = PluginSduiEvaluator.FormatValue
                            (PluginSduiEvaluator.ResolvePath(item.ValueBind, context), item.Format, item.Unit, now)
                        let value = SecretRedactor.RedactAndTruncate(formatted.Trim(), MaxToolRowValueLength)
                        where value.Length != 0
                        let label = SecretRedactor.RedactAndTruncate
                            (item.Label.Trim(), MaxToolRowLabelLength)
                        where label.Length != 0
                        select new ChatPluginToolCardRow(label, value, item.Monospace)).ToList();

            var percent = ResolvePercent(renderer.Spec.PercentBind, context);
            var statusText = ResolveStatusText(renderer.Spec.StatusBind, context, now);
            if (rows.Count == 0 && percent is null && string.IsNullOrWhiteSpace(statusText)) return null;

            var title = SecretRedactor.RedactAndTruncate
                (
                 renderer.Spec.Title.Trim(),
                 MaxToolCardTitleLength
                );

            return new ChatPluginToolCardData
                (
                 renderer.PackageName,
                 title,
                 statusText,
                 percent,
                 rows.ToArray()
                );
        }
    }

    /// <summary>
    ///     纯内存、无锁、线程安全的插件面板入口解析：仅当开关开启且工具名命中已注册渲染器时，
    ///     返回对应插件的面板入口；否则返回 <see langword="null" />，由宿主保持原工具组展示。
    /// </summary>
    public ChatPluginPanelEntry? TryResolvePluginForTool(string? toolName)
    {
        if (Volatile.Read(ref _disposed) != 0) return null;

        // 快照关闭与开关关闭必须同时满足才可解析；两者任一关闭都视为未启用。
        if (!Snapshot.Enabled || !IsFeatureEnabled() || string.IsNullOrWhiteSpace(toolName)) return null;

        var renderer = MatchToolRenderer(Volatile.Read(ref _toolRenderers), toolName);
        return renderer is null
                   ? null
                   : new ChatPluginPanelEntry
                       (
                        renderer.PackageName,
                        renderer.PluginVersion,
                        renderer.Label,
                        null
                       );
    }

    /// <summary>
    ///     解析单个插件可用于对话槽的文档：优先使用 Store 返回且通过校验的文档；
    ///     文档缺失或未声明 <c>chatSlots</c> 时，若失败原因不是包内清单格式/大小非法，
    ///     则回退宿主内置文档。清单格式/大小非法必须 fail-closed，绝不用内置文档掩盖作者错误。
    /// </summary>
    private PluginSduiDocument? ResolveDescriptorDocument(PluginEntryView plugin, PluginSduiLoadResult loadResult)
    {
        // 文档来自第三方，即使 Store 已校验，这里仍按不可信输入 fail-closed 再验一次。
        if (loadResult.Found && loadResult.Document is { } loaded &&
            PluginSduiValidator.Validate(loaded).IsValid &&
            loaded.ChatSlots is not null)
            return loaded;

        if (IsFailClosedManifestDiagnostic(loadResult.DiagnosticKey)) return null;

        // 回退来源同样按不可信输入再校验一次；不带 chatSlots 的内置文档对对话页没有意义。
        if (_builtinFallback?.Invoke(plugin.PackageName, plugin.Version) is not { } fallback) return null;

        return PluginSduiValidator.Validate(fallback).IsValid && fallback.ChatSlots is not null
                   ? fallback
                   : null;
    }

    /// <summary>包内清单格式或大小非法时保持 fail-closed，不允许内置回退掩盖真实错误。</summary>
    private static bool IsFailClosedManifestDiagnostic(string? diagnosticKey)
    {
        return diagnosticKey is
                   PluginSduiStore.InvalidDocumentDiagnostic or
                   PluginSduiStore.InvalidJsonDiagnostic or
                   PluginSduiStore.ManifestTooLargeDiagnostic;
    }

    private static void AppendStatusPills
    (
        PluginEntryView plugin,
        PluginSduiDocument document,
        SduiChatSlotsSpec chatSlots,
        List<PillCandidate> candidates
    )
    {
        var sources = document.Sources;
        for (var index = 0; index < (chatSlots.StatusPills.Count); index++)
        {
            var pill = chatSlots.StatusPills[index];
            if (string.IsNullOrWhiteSpace(pill.ValueBind)) continue;

            var sourceId = TryGetSourceId(pill.ValueBind);
            if (sourceId is null) continue;

            var source = sources.FirstOrDefault
                (candidate =>
                     string.Equals(candidate.Id, sourceId, StringComparison.Ordinal)
                );
            if (source?.Endpoint is null ||
                !string.Equals(source.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal) ||
                !source.AutoLoad)
                continue;

            var key = string.Concat
                (
                 plugin.PackageName,
                 "\u001f",
                 index.ToString(CultureInfo.InvariantCulture),
                 "\u001f",
                 pill.Label.Trim()
                );

            candidates.Add
                (
                 new PillCandidate
                     (
                      plugin.PackageName,
                      plugin.Version,
                      pill.TabId?.Trim(),
                      pill,
                      sourceId,
                      source.Endpoint,
                      source.ArgsTemplate,
                      key
                     )
                );
        }
    }

    private static void AppendComposerActions
    (
        PluginEntryView plugin,
        SduiChatSlotsSpec chatSlots,
        List<ChatPluginComposerActionItem> actions
    )
    {
        if (actions.Count >= MaxComposerActions) return;

        foreach (var action in chatSlots.ComposerActions)
        {
            if (actions.Count >= MaxComposerActions) return;
            if (string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Label))
                continue;

            actions.Add
                (
                 new ChatPluginComposerActionItem
                     (
                      plugin.PackageName,
                      plugin.Version,
                      action.Id.Trim(),
                      action.Label.Trim(),
                      action.Kind,
                      action.Command,
                      action.TabId?.Trim()
                     )
                );
        }
    }

    private static void AppendToolRenderers
    (
        PluginEntryView plugin,
        PluginSduiDocument document,
        SduiChatSlotsSpec chatSlots,
        List<ToolRendererEntry> renderers
    )
    {
        // 面板入口标签优先使用文档标题，缺失时回退包名，保证面板页标题可读。
        var label = !string.IsNullOrWhiteSpace(document.Title)
                        ? document.Title.Trim()
                        : plugin.PackageName;

        for (var index = 0; index < (chatSlots.ToolRenderers.Count); index++)
        {
            var renderer = chatSlots.ToolRenderers[index];
            if (string.IsNullOrWhiteSpace(renderer.ToolNamePattern)) continue;

            renderers.Add
                (
                 new ToolRendererEntry
                     (
                      plugin.PackageName,
                      plugin.Version,
                      label,
                      renderer,
                      index
                     )
                );
        }
    }

    private async Task RefreshOnePillAsync(PillCandidate candidate, CancellationToken ct)
    {
        await _rpcLimiter.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsFeatureEnabled()) return;

            ct.ThrowIfCancellationRequested();
            if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(candidate.Endpoint))
            {
                MarkPillFailure(candidate.Key);
                return;
            }

            var arguments = CreateRpcArguments(candidate.ArgsTemplate);
            Outcome<JsonElement> outcome;
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(RpcTimeout);
                try
                {
                    outcome = await _gateway
                                   .InvokePluginRpcAsync(candidate.Endpoint, arguments, timeoutCts.Token)
                                   .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    MarkPillFailure(candidate.Key);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MarkPillFailure(candidate.Key);
                    return;
                }
            }

            if (!outcome.IsOk || outcome.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                MarkPillFailure(candidate.Key);
                return;
            }

            var result = outcome.Value.Clone();
            using var sourcesDocument = CreateSourcesDocument(candidate.SourceId, result);
            var context = new SduiEvalContext { Sources = sourcesDocument.RootElement };

            if (!PluginSduiEvaluator.EvaluateCondition(candidate.Spec.VisibleWhen, context))
            {
                MarkPillHidden(candidate.Key);
                return;
            }

            var valueElement = PluginSduiEvaluator.ResolvePath(candidate.Spec.ValueBind, context);
            var formattedValue = PluginSduiEvaluator.FormatValue
                (
                 valueElement,
                 candidate.Spec.Format,
                 candidate.Spec.Unit,
                 _timeProvider.GetUtcNow()
                );
            var valueText = SecretRedactor.RedactAndTruncate(formattedValue.Trim(), MaxPillValueLength);

            var tone = candidate.Spec.Tone?.Trim();
            if (string.IsNullOrWhiteSpace(tone) || !IsAllowedPillTone(tone)) tone = SduiChatPillTones.Info;

            if (!string.IsNullOrWhiteSpace(candidate.Spec.ToneBind))
            {
                var toneElement = PluginSduiEvaluator.ResolvePath(candidate.Spec.ToneBind, context);
                var boundTone = PluginSduiEvaluator.FormatValue(toneElement).Trim();
                if (IsAllowedPillTone(boundTone)) tone = boundTone;
            }

            lock (_stateLock)
            {
                var runtime = GetOrCreateRuntime(candidate.Key);
                runtime.IsHidden = false;
                runtime.LastFetchedAt = _timeProvider.GetUtcNow();
                if (valueText.Length == 0)
                {
                    // 没有可展示值：有历史值时保留并标陈旧，无历史值时保持空字符串。
                    runtime.IsStale = true;
                    return;
                }

                runtime.ValueText = valueText;
                runtime.Tone = tone;
                runtime.HasValue = true;
                runtime.IsStale = false;
            }
        }
        finally
        {
            _rpcLimiter.Release();
        }
    }

    private void MarkPillFailure(string key)
    {
        lock (_stateLock)
        {
            var runtime = GetOrCreateRuntime(key);
            runtime.IsStale = true;
            runtime.LastFetchedAt = _timeProvider.GetUtcNow();
        }
    }

    private void MarkPillHidden(string key)
    {
        lock (_stateLock)
        {
            var runtime = GetOrCreateRuntime(key);
            runtime.IsHidden = true;
            runtime.IsStale = true;
            runtime.LastFetchedAt = _timeProvider.GetUtcNow();
        }
    }

    private PillRuntimeState GetOrCreateRuntime(string key)
    {
        if (!_pillRuntime.TryGetValue(key, out var runtime))
        {
            runtime = new PillRuntimeState();
            _pillRuntime[key] = runtime;
        }

        return runtime;
    }

    private void PublishFromCurrentState(bool forceNotify)
    {
        if (!IsFeatureEnabled())
        {
            ClearAll(true);
            return;
        }

        PillCandidate[] candidates;
        ChatPluginComposerActionItem[] actions;
        Dictionary<string, PillRuntimeState> runtimes;
        lock (_stateLock)
        {
            candidates = _pillCandidates;
            actions = _composerActions;
            runtimes = new Dictionary<string, PillRuntimeState>(_pillRuntime, StringComparer.Ordinal);
        }

        var pills = new List<ChatPluginPillItem>(MaxDisplayedStatusPills);
        var panelEntries = new List<ChatPluginPanelEntry>();
        var panelKeys = new HashSet<string>(StringComparer.Ordinal);

        void AddPanelEntry(string packageName, string? pluginVersion, string? label, string? tabId)
        {
            // 面板入口按 (包名, 版本) 去重；先到者优先，因此胶囊声明的标签与页签会覆盖托盘动作。
            var key = string.Concat(packageName, "\u001f", pluginVersion ?? string.Empty);
            if (!panelKeys.Add(key)) return;

            var displayLabel = label?.Trim();
            if (string.IsNullOrWhiteSpace(displayLabel)) displayLabel = packageName;

            panelEntries.Add(new ChatPluginPanelEntry(packageName, pluginVersion, displayLabel, tabId));
        }

        var visibleCandidateCount = 0;
        foreach (var candidate in candidates)
        {
            runtimes.TryGetValue(candidate.Key, out var runtime);
            if (runtime?.IsHidden == true)
                // 被 visibleWhen=false 隐藏的胶囊既不展示，也不计入溢出与面板入口；后续可见候选继续补位。
                continue;

            visibleCandidateCount++;
            if (pills.Count < MaxDisplayedStatusPills) pills.Add(BuildPillItem(candidate, runtime));

            // 面板入口覆盖全部可见胶囊（含超出 MaxDisplayedStatusPills 被截断的第 4+ 项）。
            var valueText = runtime is { HasValue: true } ? runtime.ValueText : string.Empty;
            var pillLabel = candidate.Spec.Label.Trim();
            var panelLabel = pillLabel.Length == 0
                                 ? valueText
                                 : valueText.Length == 0
                                     ? pillLabel
                                     : string.Concat(pillLabel, " · ", valueText);
            AddPanelEntry(candidate.PackageName, candidate.PluginVersion, panelLabel, candidate.TabId);
        }

        // 仅出现在快捷托盘动作中的插件同样要能直达面板；胶囊已提供入口时不重复添加。
        foreach (var action in actions)
            AddPanelEntry(action.PackageName, action.PluginVersion, action.Label, action.TabId);

        // 溢出只统计“未被隐藏但超出 MaxDisplayedStatusPills”的候选，隐藏项不占 “+N”。
        var overflow = Math.Max(0, visibleCandidateCount - MaxDisplayedStatusPills);
        var orderedPanelEntries = panelEntries
                                 .OrderBy(entry => entry.PackageName, StringComparer.Ordinal)
                                 .ThenBy(entry => entry.PluginVersion ?? string.Empty, StringComparer.Ordinal)
                                 .ToArray();
        Publish(IsFeatureEnabled(), pills.ToArray(), overflow, actions, orderedPanelEntries, forceNotify);
    }

    private static ChatPluginPillItem BuildPillItem(PillCandidate candidate, PillRuntimeState? runtime)
    {
        var valueText = runtime is { HasValue: true } ? runtime.ValueText : string.Empty;
        var tone = runtime is not null && !string.IsNullOrWhiteSpace(runtime.Tone)
                       ? runtime.Tone
                       : candidate.Spec.Tone?.Trim() ?? SduiChatPillTones.Info;
        var isStale = runtime is null || runtime.IsStale || !runtime.HasValue;

        return new ChatPluginPillItem
            (
             candidate.PackageName,
             candidate.PluginVersion,
             candidate.TabId,
             candidate.Spec.Label.Trim(),
             valueText,
             tone,
             isStale
            );
    }

    private void ClearAll(bool notify)
    {
        lock (_stateLock)
        {
            _pillCandidates = [];
            _composerActions = [];
            Volatile.Write(ref _toolRenderers, []);
            _pillRuntime.Clear();
        }

        if (notify)
            // 只有快照真正变化时才触发事件；已经是关闭空快照时不重复通知。
            Publish(false, [], 0, [], [], false);
    }

    private void Publish
    (
        bool enabled,
        IReadOnlyList<ChatPluginPillItem> pills,
        int overflowPillCount,
        IReadOnlyList<ChatPluginComposerActionItem> composerActions,
        IReadOnlyList<ChatPluginPanelEntry> panelEntries,
        bool forceNotify
    )
    {
        var previous = Volatile.Read(ref _snapshot);
        var next = new ChatPluginSlotsSnapshot
            (
             enabled,
             pills,
             overflowPillCount,
             composerActions,
             Interlocked.Increment(ref _revision),
             panelEntries
            );
        Volatile.Write(ref _snapshot, next);

        if (forceNotify || !SnapshotsEquivalent(previous, next)) RaiseStateChanged();
    }

    private static bool SnapshotsEquivalent(ChatPluginSlotsSnapshot previous, ChatPluginSlotsSnapshot next)
    {
        return previous.Enabled == next.Enabled &&
               previous.OverflowPillCount == next.OverflowPillCount &&
               previous.Pills.SequenceEqual(next.Pills) &&
               previous.ComposerActions.SequenceEqual(next.ComposerActions) &&
               (previous.PanelEntries ?? []).SequenceEqual(next.PanelEntries ?? []);
    }

    private void RaiseStateChanged()
    {
        var handler = StateChanged;
        if (handler is null) return;

        try
        {
            handler();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 订阅方异常不得影响聊天主流程。
        }
    }

    private bool IsFeatureEnabled()
    {
        try
        {
            return _isFeatureEnabled();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 开关读取失败按关闭处理（fail-closed）；调用方取消仍向上传播。
            return false;
        }
    }

    private static TimeSpan GetPillCooldown(SduiChatStatusPillSpec spec)
    {
        var seconds = Math.Max
            (
             PluginSduiValidator.MinChatPillRefreshIntervalSec,
             spec.RefreshIntervalSec ?? DefaultPillRefreshIntervalSec
            );
        return TimeSpan.FromSeconds(seconds);
    }

    private static bool IsAllowedPillTone(string tone)
    {
        return tone is
                   SduiChatPillTones.Info or
                   SduiChatPillTones.Success or
                   SduiChatPillTones.Warn or
                   SduiChatPillTones.Danger or
                   SduiChatPillTones.Neutral;
    }

    private static ToolRendererEntry? MatchToolRenderer
    (
        ToolRendererEntry[] renderers,
        string toolName
    )
    {
        ToolRendererEntry? exactMatch = null;
        ToolRendererEntry? prefixMatch = null;
        var longestPrefixLength = -1;

        foreach (var renderer in renderers)
        {
            var pattern = renderer.Spec.ToolNamePattern.Trim();
            if (string.IsNullOrWhiteSpace(pattern)) continue;

            if (!pattern.EndsWith('*'))
            {
                if (exactMatch is null && string.Equals(pattern, toolName, StringComparison.Ordinal))
                    exactMatch = renderer;

                continue;
            }

            var prefix = pattern[..^1];
            if (prefix.Length > longestPrefixLength &&
                toolName.StartsWith(prefix, StringComparison.Ordinal))
            {
                prefixMatch = renderer;
                longestPrefixLength = prefix.Length;
            }
        }

        return exactMatch ?? prefixMatch;
    }

    private static int? ResolvePercent(string? percentBind, SduiEvalContext context)
    {
        if (string.IsNullOrWhiteSpace(percentBind)) return null;

        if (PluginSduiEvaluator.ResolvePath(percentBind, context) is not { } value) return null;

        decimal numeric;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetDecimal(out var number):
                numeric = number;
                break;

            case JsonValueKind.String when decimal.TryParse
                (
                 value.GetString(),
                 NumberStyles.Float | NumberStyles.AllowThousands,
                 CultureInfo.InvariantCulture,
                 out var parsed
                ):
                numeric = parsed;
                break;

            default:
                return null;
        }

        if (numeric <= 0m) return 0;
        if (numeric >= 100m) return 100;

        return (int)Math.Round(numeric, MidpointRounding.AwayFromZero);
    }

    private static string? ResolveStatusText(string? statusBind, SduiEvalContext context, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(statusBind)) return null;

        var formatted = PluginSduiEvaluator.FormatValue
            (
             PluginSduiEvaluator.ResolvePath(statusBind, context),
             now: now
            ).Trim();
        if (formatted.Length == 0) return null;

        return SecretRedactor.RedactAndTruncate(formatted, MaxToolStatusLength);
    }

    private static string? TryGetSourceId(string bindPath)
    {
        var segments = bindPath.Split('.');
        return segments.Length >= 3 && string.Equals(segments[0], "sources", StringComparison.Ordinal)
                   ? segments[1]
                   : null;
    }

    private static JsonElement CreateRpcArguments(JsonElement? argsTemplate)
    {
        if (argsTemplate is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } template)
        {
            var materialized = PluginSduiEvaluator.MaterializeTemplate(template, new SduiEvalContext());
            if (materialized is { } value) return value;
        }

        return EmptyObjectElement;
    }

    private static JsonDocument CreateSourcesDocument(string sourceId, JsonElement result)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName(sourceId);
            result.WriteTo(writer);
            writer.WriteEndObject();
        }

        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    private static JsonElement CreateEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private sealed record PillCandidate
    (
        string PackageName,
        string? PluginVersion,
        string? TabId,
        SduiChatStatusPillSpec Spec,
        string SourceId,
        string Endpoint,
        JsonElement? ArgsTemplate,
        string Key
    );

    private sealed class PillRuntimeState
    {
        public string ValueText { get; set; } = string.Empty;

        public string Tone { get; set; } = SduiChatPillTones.Info;

        public bool HasValue { get; set; }

        public bool IsStale { get; set; } = true;

        public bool IsHidden { get; set; }

        public DateTimeOffset? LastFetchedAt { get; set; }
    }

    private sealed record ToolRendererEntry
    (
        string PackageName,
        string? PluginVersion,
        string Label,
        SduiChatToolRendererSpec Spec,
        int Order
    );
}
