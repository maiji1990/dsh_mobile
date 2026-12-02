#region

using DshMobile.Agent.Diagnostics;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Presentation;

/// <summary>原生插件详情与官方 <c>settings/*</c> 实时配置不可变状态快照（ADR-0034）。</summary>
public sealed record PluginDetailUiState
(
    bool IsLoading,
    bool IsSavingConfig,
    bool IsMutating,
    bool IsRestarting,
    bool IsInstalled,
    bool IsFullWebUiCompatEnabled,
    bool RequiresDshRestart,
    string Title,
    string PackageName,
    string? EntryId = null,
    string? ModuleName = null,
    string? Version = null,
    string? LatestCatalogVersion = null,
    string? Description = null,
    string? MarkdownDocument = null,
    string? DocumentOrigin = null,
    string? DocumentPath = null,
    bool Enabled = false,
    string? FiberPhase = null,
    string? DiagnosticSummary = null,
    bool HasCustomWebUi = false,
    bool HasBundleManifest = true,
    bool IsTrimmedByNativeMode = false,
    bool IsProtected = false,
    bool CanToggle = false,
    bool CanUninstall = false,
    bool CanInstall = false,
    string? RecommendedInstallSpec = null,
    string? Author = null,
    string? License = null,
    string? HomepageUrl = null,
    string? RepositoryUrl = null,
    string? NpmUrl = null,
    bool HasSettings = false,
    bool SettingsWritable = false,
    string? SettingsNamespace = null,
    long? SettingsRevision = null,
    string? FailureCode = null,
    string? StatusKey = null,
    string? FeedbackDiagnostic = null,
    bool HasUpdate = false,
    bool CanUpgrade = false,
    string? Availability = null,
    bool IsPartial = false
)
{
    public static readonly PluginDetailUiState Empty = new
        (
         false,
         false,
         false,
         false,
         false,
         false,
         false,
         string.Empty,
         string.Empty
        );

    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<string> AvailableVersions { get; init; } = [];
    public IReadOnlyList<PluginConfigFieldView> ConfigFields { get; init; } = [];
    public IReadOnlyList<SettingsSecretSlotView> SecretSlots { get; init; } = [];
}

/// <summary>
///     纯托管插件详情与官方 <c>settings/*</c> 实时配置 ViewModel（ADR-0034，零 Android 依赖）：
///     <list type="bullet">
///         <item>统一驱动「已安装插件详情」与「远端发现插件详情」两种入口；</item>
///         <item>文档回退链：<c>pluginManager/readBundleDetail</c> → 本地安全读取 → 远端 npm README；</item>
///         <item>配置实时写入携带 <c>expectedRevision</c> 乐观锁，冲突自动刷新；全量重置遇密钥槽位绝不误删用户密钥。</item>
///     </list>
/// </summary>
public sealed class PluginDetailViewModel : IAsyncDisposable
{
    private readonly IPluginCatalogCache _catalogCache;
    private readonly IPluginCatalogSearch _catalogSearch;

    private readonly IDshGateway _gateway;
    private readonly PluginInventoryService _inventoryService;
    private readonly Action<string>? _note;
    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly IPluginOperations _operations;
    private readonly Lock _stateLock = new();
    private int _disposed;
    private string _loadedLanguage = "zh-CN";
    private string _loadedTarget = string.Empty;
    private DetailSourceMode _sourceMode = DetailSourceMode.None;

    private PluginDetailUiState _state;

    public PluginDetailViewModel
    (
        IDshGateway gateway,
        PluginInventoryService inventoryService,
        IPluginOperations? operations = null,
        IPluginCatalogSearch? catalogSearch = null,
        Action<string>? note = null,
        IPluginCatalogCache? catalogCache = null
    )
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _operations = operations ?? NoopPluginOperations.Instance;
        _catalogSearch = catalogSearch ?? NoopPluginCatalogSearch.Instance;
        _catalogCache = catalogCache ?? NullPluginCatalogCache.Instance;
        _note = note;
        _state = PluginDetailUiState.Empty with
        {
            IsFullWebUiCompatEnabled = _inventoryService.IsFullWebUiCompatEnabled,
            RequiresDshRestart = _inventoryService.RequiresDshRestart
        };
    }

    public PluginDetailUiState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        _opGate.Dispose();
        return ValueTask.CompletedTask;
    }

    public event Action<PluginDetailUiState>? StateChanged;

    public void ClearFeedback()
    {
        PublishState
            (s => s with
             {
                 FailureCode = null,
                 StatusKey = null,
                 FeedbackDiagnostic = null
             }
            );
    }

    /// <summary>加载已安装插件的完整详情文档、运行态与官方实时配置区块。</summary>
    public async Task LoadInstalledAsync
    (
        string entryIdOrPackageName,
        string language = "zh-CN",
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var target = entryIdOrPackageName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(target))
        {
            PublishState
                (s => s with
                 {
                     IsLoading = false,
                     FailureCode = DshFailureCode.InvalidState.ToString(),
                     FeedbackDiagnostic = "plugin_detail.missing_target"
                 }
                );
            return;
        }

        var normalizedLanguage = string.IsNullOrWhiteSpace(language) ? "zh-CN" : language.Trim();
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _sourceMode = DetailSourceMode.Installed;
            _loadedTarget = target;
            _loadedLanguage = normalizedLanguage;

            PublishState
                (s => s with
                 {
                     IsLoading = true,
                     FailureCode = null,
                     StatusKey = null,
                     FeedbackDiagnostic = null
                 }
                );

            await LoadInstalledCoreAsync(target, normalizedLanguage, null, ct).ConfigureAwait(false);
        }
        finally
        {
            PublishState(s => s.IsLoading ? s with { IsLoading = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>加载远端发现插件详情、README 与版本列表；若本机已装则自动融合启停与实时配置区块。</summary>
    public async Task LoadCatalogAsync
    (
        string packageName,
        string language = "zh-CN",
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var trimmedPackage = packageName?.Trim() ?? string.Empty;
        if (!PluginPackageValidator.IsValidPackageName(trimmedPackage))
        {
            PublishState
                (s => s with
                 {
                     IsLoading = false,
                     FailureCode = DshFailureCode.InvalidState.ToString(),
                     FeedbackDiagnostic = "plugins.invalid_package_name"
                 }
                );
            return;
        }

        var normalizedLanguage = string.IsNullOrWhiteSpace(language) ? "zh-CN" : language.Trim();
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _sourceMode = DetailSourceMode.Catalog;
            _loadedTarget = trimmedPackage;
            _loadedLanguage = normalizedLanguage;

            PublishState
                (s => s with
                 {
                     IsLoading = true,
                     FailureCode = null,
                     StatusKey = null,
                     FeedbackDiagnostic = null
                 }
                );

            await LoadCatalogCoreAsync(trimmedPackage, normalizedLanguage, null, ct).ConfigureAwait(false);
        }
        finally
        {
            PublishState(s => s.IsLoading ? s with { IsLoading = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>按原始表单输入保存单个配置字段（前置强类型校验，实时热生效）。</summary>
    public async Task<Outcome<Unit>> SaveFieldInputAsync
    (
        PluginConfigFieldView field,
        string? rawInput,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!PluginSettingsSchemaParser.TryEncodeFieldValue(field, rawInput, out var encoded, out var errorKey))
        {
            PublishState
                (s => s with
                 {
                     FailureCode = DshFailureCode.InvalidState.ToString(),
                     StatusKey = null,
                     FeedbackDiagnostic = errorKey ?? "settings.invalid_value"
                 }
                );
            return Outcome<Unit>.Fail(DshFailureCode.InvalidState, errorKey ?? "settings.invalid_value");
        }

        return await SaveFieldAsync(field.Path, encoded, ct).ConfigureAwait(false);
    }

    /// <summary>保存单个配置字段并实时热生效（携带乐观锁 <c>expectedRevision</c>，冲突自动刷新）。</summary>
    public async Task<Outcome<Unit>> SaveFieldAsync
    (
        IReadOnlyList<string> path,
        JsonElement newValue,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        if (path.Count == 0) return Outcome<Unit>.Fail(DshFailureCode.InvalidState, "settings.empty_path");

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.HasSettings || !current.SettingsWritable || string.IsNullOrWhiteSpace
                    (current.SettingsNamespace))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.Unsupported.ToString(),
                         StatusKey = null,
                         FeedbackDiagnostic = "settings.not_writable"
                     }
                    );
                return Outcome<Unit>.Fail(DshFailureCode.Unsupported, "settings.not_writable");
            }

            PublishState
                (s => s with
                 {
                     IsSavingConfig = true,
                     FailureCode = null,
                     StatusKey = null,
                     FeedbackDiagnostic = null
                 }
                );

            var mutateOutcome = await _gateway.MutateSettingsAsync
                                    (
                                     current.SettingsNamespace!,
                                     [SettingsPathOp.Set(path, newValue)],
                                     current.SettingsRevision,
                                     ct
                                    ).ConfigureAwait(false);

            return await HandleSettingsWriteOutcomeAsync
                       (
                        mutateOutcome,
                        current.SettingsNamespace!,
                        "plugin_detail.status.config_saved_live",
                        ct
                       ).ConfigureAwait(false);
        }
        finally
        {
            PublishState(s => s.IsSavingConfig ? s with { IsSavingConfig = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>重置单个配置字段为默认值（发 <c>settings/mutate</c> <c>unset</c>）。</summary>
    public async Task<Outcome<Unit>> ResetFieldAsync
    (
        IReadOnlyList<string> path,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        if (path.Count == 0) return Outcome<Unit>.Fail(DshFailureCode.InvalidState, "settings.empty_path");

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.HasSettings || !current.SettingsWritable || string.IsNullOrWhiteSpace
                    (current.SettingsNamespace))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.Unsupported.ToString(),
                         StatusKey = null,
                         FeedbackDiagnostic = "settings.not_writable"
                     }
                    );
                return Outcome<Unit>.Fail(DshFailureCode.Unsupported, "settings.not_writable");
            }

            PublishState
                (s => s with
                 {
                     IsSavingConfig = true,
                     FailureCode = null,
                     StatusKey = null,
                     FeedbackDiagnostic = null
                 }
                );

            var mutateOutcome = await _gateway.MutateSettingsAsync
                                    (
                                     current.SettingsNamespace!,
                                     [SettingsPathOp.Unset(path)],
                                     current.SettingsRevision,
                                     ct
                                    ).ConfigureAwait(false);

            return await HandleSettingsWriteOutcomeAsync
                       (
                        mutateOutcome,
                        current.SettingsNamespace!,
                        "plugin_detail.status.config_field_reset",
                        ct
                       ).ConfigureAwait(false);
        }
        finally
        {
            PublishState(s => s.IsSavingConfig ? s with { IsSavingConfig = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>
    ///     全量重置当前插件配置为默认值：
    ///     无密钥槽位时调用 <c>settings/replace(ns, {})</c>；存在任何密钥槽位时仅对非密钥覆盖项发批量 <c>unset</c>，绝不误删用户密钥。
    /// </summary>
    public async Task<Outcome<Unit>> ResetAllFieldsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.HasSettings || !current.SettingsWritable || string.IsNullOrWhiteSpace
                    (current.SettingsNamespace))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.Unsupported.ToString(),
                         StatusKey = null,
                         FeedbackDiagnostic = "settings.not_writable"
                     }
                    );
                return Outcome<Unit>.Fail(DshFailureCode.Unsupported, "settings.not_writable");
            }

            var hasSecretSlots = current.SecretSlots.Count > 0 ||
                                 current.ConfigFields.Any(static f => f.Kind == PluginConfigFieldKind.Secret);

            if (hasSecretSlots)
            {
                var nonSecretOps = PluginSettingsSchemaParser.BuildResetNonSecretOps(current.ConfigFields);
                if (nonSecretOps.Count == 0)
                {
                    PublishState
                        (s => s with
                         {
                             IsSavingConfig = false,
                             FailureCode = null,
                             StatusKey = "plugin_detail.status.config_no_non_secret_overrides",
                             FeedbackDiagnostic = null
                         }
                        );
                    return Outcome<Unit>.Ok(Unit.Value);
                }

                PublishState
                    (s => s with
                     {
                         IsSavingConfig = true,
                         FailureCode = null,
                         StatusKey = null,
                         FeedbackDiagnostic = null
                     }
                    );

                var mutateOutcome = await _gateway.MutateSettingsAsync
                                        (
                                         current.SettingsNamespace!,
                                         nonSecretOps,
                                         current.SettingsRevision,
                                         ct
                                        ).ConfigureAwait(false);

                return await HandleSettingsWriteOutcomeAsync
                           (
                            mutateOutcome,
                            current.SettingsNamespace!,
                            "plugin_detail.status.config_reset_preserving_secrets",
                            ct
                           ).ConfigureAwait(false);
            }

            PublishState
                (s => s with
                 {
                     IsSavingConfig = true,
                     FailureCode = null,
                     StatusKey = null,
                     FeedbackDiagnostic = null
                 }
                );

            var replaceOutcome = await _gateway.ReplaceSettingsAsync
                                     (
                                      current.SettingsNamespace!,
                                      PluginSettingsSchemaParser.CreateEmptyObjectElement(),
                                      current.SettingsRevision,
                                      ct
                                     ).ConfigureAwait(false);

            return await HandleSettingsWriteOutcomeAsync
                       (
                        replaceOutcome,
                        current.SettingsNamespace!,
                        "plugin_detail.status.config_reset_all",
                        ct
                       ).ConfigureAwait(false);
        }
        finally
        {
            PublishState(s => s.IsSavingConfig ? s with { IsSavingConfig = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>启停当前已安装插件并刷新详情状态。</summary>
    public async Task<Outcome<PluginMutationResult>> SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.CanToggle || string.IsNullOrWhiteSpace(current.EntryId))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.InvalidState.ToString(),
                         FeedbackDiagnostic = current.IsTrimmedByNativeMode
                                                  ? "plugin.trimmed_by_native_mode"
                                                  : "plugin.toggle_unavailable"
                     }
                    );
                return Outcome<PluginMutationResult>.Fail(DshFailureCode.InvalidState, "plugin.toggle_unavailable");
            }

            PublishState
                (s => s with { IsMutating = true, FailureCode = null, StatusKey = null, FeedbackDiagnostic = null });
            var res = await _inventoryService
                           .SetPluginEnabledAsync
                                (current.EntryId, current.ModuleName ?? current.PackageName, enabled, ct)
                           .ConfigureAwait(false);

            if (!res.IsOk)
            {
                PublishMutationFailure(res.Error!);
                return res;
            }

            PublishState
                (s => s with
                 {
                     IsMutating = false,
                     Enabled = enabled,
                     RequiresDshRestart = _inventoryService.RequiresDshRestart,
                     StatusKey = enabled ? "plugins.status.enabled" : "plugins.status.disabled"
                 }
                );
            return res;
        }
        finally
        {
            PublishState(s => s.IsMutating ? s with { IsMutating = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>安装指定规格（缺省采用推荐规格）并刷新详情状态。</summary>
    public async Task<Outcome<PluginMutationResult>> InstallAsync(string? spec = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            var effectiveSpec = !string.IsNullOrWhiteSpace(spec)
                                    ? spec.Trim()
                                    : current.RecommendedInstallSpec ?? current.PackageName;

            PublishState
                (s => s with { IsMutating = true, FailureCode = null, StatusKey = null, FeedbackDiagnostic = null });
            var res = await _inventoryService.InstallPluginAsync(effectiveSpec, ct).ConfigureAwait(false);
            if (!res.IsOk)
            {
                PublishMutationFailure(res.Error!);
                return res;
            }

            await ReloadCurrentCoreAsync("plugins.status.installed", ct).ConfigureAwait(false);
            return res;
        }
        finally
        {
            PublishState(s => s.IsMutating ? s with { IsMutating = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>卸载当前插件并刷新详情状态。</summary>
    public async Task<Outcome<PluginMutationResult>> UninstallAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.CanUninstall || string.IsNullOrWhiteSpace(current.PackageName))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.InvalidState.ToString(),
                         FeedbackDiagnostic = "plugin.uninstall_unavailable"
                     }
                    );
                return Outcome<PluginMutationResult>.Fail(DshFailureCode.InvalidState, "plugin.uninstall_unavailable");
            }

            PublishState
                (s => s with { IsMutating = true, FailureCode = null, StatusKey = null, FeedbackDiagnostic = null });
            var res = await _inventoryService.UninstallPluginAsync(current.PackageName, ct).ConfigureAwait(false);
            if (!res.IsOk)
            {
                PublishMutationFailure(res.Error!);
                return res;
            }

            await ReloadCurrentCoreAsync("plugins.status.uninstalled", ct).ConfigureAwait(false);
            return res;
        }
        finally
        {
            PublishState(s => s.IsMutating ? s with { IsMutating = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>
    ///     将当前详情页插件升级到已确认的最新版本：前置校验 <see cref="PluginDetailUiState.CanUpgrade" /> 与精确安装规格，
    ///     调用受控升级；成功后刷新详情并保留“需要重启 DSH 生效”提示。
    /// </summary>
    public async Task<Outcome<PluginMutationResult>> UpgradeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = State;
            if (!current.CanUpgrade ||
                string.IsNullOrWhiteSpace(current.PackageName) ||
                string.IsNullOrWhiteSpace(current.LatestCatalogVersion) ||
                !PluginPackageValidator.IsValidInstallSpec($"{current.PackageName}@{current.LatestCatalogVersion}"))
            {
                PublishState
                    (s => s with
                     {
                         FailureCode = DshFailureCode.InvalidState.ToString(),
                         FeedbackDiagnostic = "plugin.upgrade_unavailable"
                     }
                    );
                return Outcome<PluginMutationResult>.Fail(DshFailureCode.InvalidState, "plugin.upgrade_unavailable");
            }

            PublishState
                (s => s with { IsMutating = true, FailureCode = null, StatusKey = null, FeedbackDiagnostic = null });
            var res = await _inventoryService
                           .UpgradePluginAsync(current.PackageName, current.LatestCatalogVersion, ct)
                           .ConfigureAwait(false);
            if (!res.IsOk)
            {
                PublishMutationFailure(res.Error!);
                return res;
            }

            await ReloadCurrentCoreAsync("plugins.status.upgraded", ct).ConfigureAwait(false);
            return res;
        }
        finally
        {
            PublishState(s => s.IsMutating ? s with { IsMutating = false } : s);
            _opGate.Release();
        }
    }

    /// <summary>重启 DSH 宿主使已保存的装卸/启停变更生效并刷新详情状态。</summary>
    public async Task<Outcome<Unit>> RestartDshAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            PublishState
                (s => s with { IsRestarting = true, FailureCode = null, StatusKey = null, FeedbackDiagnostic = null });
            var res = await _inventoryService.RestartDshHostAsync(ct).ConfigureAwait(false);
            if (!res.IsOk)
            {
                var failure = res.Error!;
                PublishState
                    (s => s with
                     {
                         IsRestarting = false,
                         RequiresDshRestart = _inventoryService.RequiresDshRestart,
                         FailureCode = failure.Code.ToString(),
                         FeedbackDiagnostic = failure.DiagnosticKey
                     }
                    );
                return res;
            }

            await ReloadCurrentCoreAsync("plugins.status.restarted", ct).ConfigureAwait(false);
            return Outcome<Unit>.Ok(Unit.Value);
        }
        finally
        {
            PublishState(s => s.IsRestarting ? s with { IsRestarting = false } : s);
            _opGate.Release();
        }
    }

    private async Task ReloadCurrentCoreAsync(string? statusKeyOnSuccess, CancellationToken ct)
    {
        if (_sourceMode == DetailSourceMode.Installed && !string.IsNullOrEmpty(_loadedTarget))
            await LoadInstalledCoreAsync(_loadedTarget, _loadedLanguage, statusKeyOnSuccess, ct).ConfigureAwait(false);
        else if (_sourceMode == DetailSourceMode.Catalog && !string.IsNullOrEmpty(_loadedTarget))
            await LoadCatalogCoreAsync(_loadedTarget, _loadedLanguage, statusKeyOnSuccess, ct).ConfigureAwait(false);
        else
            PublishState
                (s => s with
                 {
                     IsMutating = false,
                     IsRestarting = false,
                     RequiresDshRestart = _inventoryService.RequiresDshRestart,
                     IsFullWebUiCompatEnabled = _inventoryService.IsFullWebUiCompatEnabled,
                     StatusKey = statusKeyOnSuccess
                 }
                );
    }

    private async Task LoadInstalledCoreAsync
    (
        string target,
        string language,
        string? statusKeyOnSuccess,
        CancellationToken ct
    )
    {
        PluginEntryView? matchedEntry = null;
        // A0：把“进页面到首屏”的每一段等待写成一行 perf 日志，供真机定位瓶颈。
        var timing = new StageTimer("plugin_detail", _note);
        var invOutcome = await _inventoryService.LoadInventoryAsync(true, ct).ConfigureAwait(false);
        if (invOutcome.IsOk && invOutcome.Value is not null)
            matchedEntry = FindMatchingEntry(invOutcome.Value.Entries, target);
        timing.Mark("inventory");

        if (matchedEntry is null)
        {
            timing.Mark("inventory_miss");
            // 若在当前运行清单未找到（例如刚被卸载），尝试按远端包详情降级展示
            if (PluginPackageValidator.IsValidPackageName(target) && _catalogSearch is not NoopPluginCatalogSearch)
            {
                await LoadCatalogCoreAsync(target, language, statusKeyOnSuccess, ct).ConfigureAwait(false);
                return;
            }

            PublishState
                (s => s with
                 {
                     IsLoading = false,
                     IsMutating = false,
                     IsRestarting = false,
                     IsInstalled = false,
                     RequiresDshRestart = _inventoryService.RequiresDshRestart,
                     IsFullWebUiCompatEnabled = _inventoryService.IsFullWebUiCompatEnabled,
                     FailureCode = invOutcome.IsOk
                                       ? DshFailureCode.InvalidState.ToString()
                                       : invOutcome.Error!.Code.ToString(),
                     FeedbackDiagnostic = invOutcome.IsOk
                                              ? "plugin_detail.not_found"
                                              : invOutcome.Error!.DiagnosticKey,
                     StatusKey = statusKeyOnSuccess
                 }
                );
            return;
        }

        var packageName = !string.IsNullOrWhiteSpace(matchedEntry.PackageName)
                              ? matchedEntry.PackageName
                              : PluginPackageValidator.ExtractPackageName(matchedEntry.ModuleName);
        var formatted = PluginDisplayFormatter.Format(matchedEntry);
        var title = !string.IsNullOrWhiteSpace(matchedEntry.DisplayName) &&
                    !string.Equals(matchedEntry.DisplayName, matchedEntry.ModuleName, StringComparison.Ordinal)
                        ? matchedEntry.DisplayName
                        : formatted.ShortTitle;
        var description = matchedEntry.Description ?? formatted.Description;
        var author = matchedEntry.Author;
        var license = matchedEntry.License;
        var homepageUrl = matchedEntry.HomepageUrl;
        var repositoryUrl = matchedEntry.RepositoryUrl;
        var hasBundleManifest = matchedEntry.HasBundleManifest;
        var hasCustomWebUi = matchedEntry.HasCustomWebUi;
        var version = matchedEntry.Version;
        string? latestCatalogVersion = null;
        var npmUrl = PluginPackageValidator.IsValidPackageName(packageName)
                         ? $"https://www.npmjs.com/package/{packageName}"
                         : null;
        IReadOnlyList<string> keywords = [];
        IReadOnlyList<string> availableVersions = [];

        string? markdown = null;
        string? docOrigin = null;
        string? docPath = null;

        // A1：本地包详情是纯宿主文件读取（毫秒级），先用它填满首屏，
        // 再补 bundle 文档与 npm 元数据；用户不再盯着整页 spinner 等网络。
        if (PluginPackageValidator.IsValidPackageName(packageName))
        {
            var localOutcome = await _operations.ReadLocalPackageDetailAsync(packageName, language, ct).ConfigureAwait
                                   (false);
            if (localOutcome.IsOk && localOutcome.Value is { } localDetail)
            {
                if (!string.IsNullOrWhiteSpace(localDetail.Markdown))
                {
                    markdown = localDetail.Markdown;
                    docOrigin = string.IsNullOrWhiteSpace
                                    (localDetail.DocumentOrigin)
                                    ? "local-readme"
                                    : $"local-{localDetail.DocumentOrigin}";
                    docPath = localDetail.DocumentPath;
                }

                if (string.IsNullOrWhiteSpace(description) && !string.IsNullOrWhiteSpace(localDetail.Description))
                    description = SecretRedactor.RedactAndTruncate(localDetail.Description!, 240);
                version ??= localDetail.Version;
                author ??= localDetail.Author;
                license ??= localDetail.License;
                homepageUrl ??= localDetail.HomepageUrl;
                repositoryUrl ??= localDetail.RepositoryUrl;
                hasBundleManifest = hasBundleManifest || localDetail.HasBundleManifest;
                hasCustomWebUi = hasCustomWebUi || localDetail.HasCustomWebUi;
            }
        }

        timing.Mark("local");

        // 首屏：标题/版本/描述/文档已可用即发布，后续阶段只增量补齐。
        PublishState
            (s => s with
             {
                 IsLoading = false,
                 IsPartial = true,
                 IsInstalled = true,
                 Title = title,
                 PackageName = packageName,
                 EntryId = matchedEntry.EntryId,
                 ModuleName = matchedEntry.ModuleName,
                 Version = version,
                 Description = description,
                 MarkdownDocument = markdown,
                 DocumentOrigin = docOrigin,
                 DocumentPath = docPath,
                 Enabled = matchedEntry.Enabled,
                 FiberPhase = matchedEntry.FiberPhase,
                 DiagnosticSummary = matchedEntry.DiagnosticSummary,
                 HasCustomWebUi = hasCustomWebUi,
                 HasBundleManifest = hasBundleManifest,
                 IsTrimmedByNativeMode = matchedEntry.IsTrimmedByNativeMode,
                 IsProtected = matchedEntry.IsProtected,
                 CanToggle = matchedEntry.CanToggle,
                 CanUninstall = matchedEntry.CanUninstall,
                 Availability = matchedEntry.Availability,
                 Author = author,
                 License = license,
                 HomepageUrl = homepageUrl,
                 RepositoryUrl = repositoryUrl,
                 NpmUrl = npmUrl,
                 IsFullWebUiCompatEnabled = _inventoryService.IsFullWebUiCompatEnabled,
                 RequiresDshRestart = _inventoryService.RequiresDshRestart,
                 FailureCode = null,
                 FeedbackDiagnostic = null
             }
            );
        timing.Mark("partial");

        // A3：bundle 名称优先复用清单结果，避免第二次 pluginManager/listBundles。
        var bundleName = !string.IsNullOrWhiteSpace(matchedEntry.BundleName)
                             ? matchedEntry.BundleName
                             : await ResolveMatchingBundleNameAsync(matchedEntry, packageName, ct).ConfigureAwait
                                   (false);
        if (!string.IsNullOrWhiteSpace(bundleName))
        {
            var detailOutcome = await _gateway.ReadBundleDetailAsync(bundleName!, language, ct).ConfigureAwait(false);
            if (detailOutcome.IsOk && detailOutcome.Value is { Found: true } bundleDetail &&
                !string.IsNullOrWhiteSpace(bundleDetail.Markdown))
            {
                markdown = bundleDetail.Markdown;
                docOrigin = string.Equals(bundleDetail.Origin, "locale", StringComparison.OrdinalIgnoreCase)
                                ? "bundle-locale"
                                : "bundle-readme";
                docPath = bundleDetail.Path;
            }
        }

        timing.Mark("bundle");

        // 3. 无论本地是否已有文档，都查询 npm Registry 获取最新版本与补充元数据：
        //    仅当本地仍无文档时才把远端 README 作为兜底，绝不覆盖已命中的本地文档；网络失败静默降级。
        if (_catalogSearch is not NoopPluginCatalogSearch &&
            PluginPackageValidator.IsValidPackageName(packageName))
        {
            // A4：成功详情 15 分钟 TTL，超时短 TTL 负缓存；远端元数据只是增强信息，
            // 网络/解析失败时保持本地文档与既有字段不变（但调用方取消必须原样抛出）。
            var catalogOutcome = await GetCatalogDetailAsync(packageName, ct).ConfigureAwait(false);
            if (catalogOutcome is { IsOk: true, Value: { } catalogDetail })
            {
                if (string.IsNullOrWhiteSpace(markdown) && !string.IsNullOrWhiteSpace(catalogDetail.ReadmeMarkdown))
                {
                    markdown = catalogDetail.ReadmeMarkdown;
                    docOrigin = "npm-readme";
                    docPath = "README.md";
                }

                if (string.IsNullOrWhiteSpace(description) && !string.IsNullOrWhiteSpace(catalogDetail.Description))
                    description = catalogDetail.Description;
                latestCatalogVersion = catalogDetail.LatestVersion;
                author ??= catalogDetail.Author;
                license ??= catalogDetail.License;
                homepageUrl ??= catalogDetail.HomepageUrl;
                repositoryUrl ??= catalogDetail.RepositoryUrl;
                npmUrl ??= catalogDetail.NpmUrl;
                keywords = catalogDetail.Keywords;
                availableVersions = catalogDetail.AvailableVersions;
            }
        }

        timing.Mark("catalog");

        // 4. 加载官方 settings/describe 实时配置视图
        var settingsInfo = await TryLoadSettingsForEntryAsync(matchedEntry, language, ct).ConfigureAwait(false);
        timing.Mark("settings");

        var availability = matchedEntry.Availability;
        var hasUpdate = PluginVersionComparer.IsUpdateAvailable(version, latestCatalogVersion);
        var upgradeTargetSpec = string.IsNullOrWhiteSpace(latestCatalogVersion)
                                    ? null
                                    : $"{packageName}@{latestCatalogVersion}";
        var canUpgrade = hasUpdate
                      && matchedEntry.IsInstalledInProfile
                      && !matchedEntry.IsProtected
                      && !string.Equals(availability, "installation", StringComparison.OrdinalIgnoreCase)
                      && upgradeTargetSpec is not null
                      && PluginPackageValidator.IsValidInstallSpec(upgradeTargetSpec);

        PublishState
            (_ => new PluginDetailUiState
                 (
                  false,
                  false,
                  false,
                  false,
                  true,
                  _inventoryService.IsFullWebUiCompatEnabled,
                  _inventoryService.RequiresDshRestart,
                  title,
                  packageName,
                  matchedEntry.EntryId,
                  matchedEntry.ModuleName,
                  version,
                  latestCatalogVersion,
                  description,
                  markdown,
                  docOrigin,
                  docPath,
                  matchedEntry.Enabled,
                  matchedEntry.FiberPhase,
                  matchedEntry.DiagnosticSummary,
                  hasCustomWebUi,
                  hasBundleManifest,
                  matchedEntry.IsTrimmedByNativeMode,
                  matchedEntry.IsProtected,
                  matchedEntry.CanToggle,
                  matchedEntry.CanUninstall,
                  HasUpdate: hasUpdate,
                  CanUpgrade: canUpgrade,
                  Availability: availability,
                  RecommendedInstallSpec: PluginPackageValidator.BuildRecommendedInstallSpec
                      (packageName, latestCatalogVersion ?? version),
                  Author: author,
                  License: license,
                  HomepageUrl: homepageUrl,
                  RepositoryUrl: repositoryUrl,
                  NpmUrl: npmUrl,
                  HasSettings: settingsInfo.HasSettings,
                  SettingsWritable: settingsInfo.Writable,
                  SettingsNamespace: settingsInfo.Namespace,
                  SettingsRevision: settingsInfo.Revision,
                  FailureCode: null,
                  StatusKey: statusKeyOnSuccess,
                  FeedbackDiagnostic: null
                 )
                 {
                     Keywords = keywords,
                     AvailableVersions = availableVersions,
                     ConfigFields = settingsInfo.Fields,
                     SecretSlots = settingsInfo.Secrets
                 }
            );
    }

    /// <summary>
    ///     npm 元数据的统一读取路径：成功详情与超时负缓存都先查本地；
    ///     只有真正超时才写短 TTL 负缓存，用户/调用方取消不写，其它失败如实返回且不缓存。
    /// </summary>
    private async Task<Outcome<PluginCatalogDetailView>> GetCatalogDetailAsync
    (
        string packageName,
        CancellationToken ct
    )
    {
        var cached = _catalogCache.TryGet(packageName);
        if (cached is not null) return Outcome<PluginCatalogDetailView>.Ok(cached);

        var cachedFailure = _catalogCache.TryGetFailure(packageName);
        if (cachedFailure is not null) return Outcome<PluginCatalogDetailView>.Fail(cachedFailure);

        Outcome<PluginCatalogDetailView> outcome;
        try
        {
            outcome = await _catalogSearch.GetPackageDetailAsync(packageName, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 调用方取消：必须原样抛出，绝不被降级吞掉，也绝不写负缓存。
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 远端元数据只是增强信息：未预期异常收敛为稳定失败，不阻断本地详情；取消原样抛出。
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.Unavailable,
                 "plugins.catalog_detail_unavailable"
                );
        }

        if (outcome is { IsOk: true, Value: { } freshCatalog })
            _catalogCache.Set(packageName, freshCatalog);
        else if (outcome.Error is { Code: DshFailureCode.Timeout } timeout && !ct.IsCancellationRequested)
            _catalogCache.SetFailure(packageName, timeout);

        return outcome;
    }

    private async Task LoadCatalogCoreAsync
    (
        string packageName,
        string language,
        string? statusKeyOnSuccess,
        CancellationToken ct
    )
    {
        var timing = new StageTimer("plugin_detail.catalog", _note);
        var detailOutcome = await GetCatalogDetailAsync(packageName, ct).ConfigureAwait(false);
        timing.Mark("npm");
        if (!detailOutcome.IsOk)
        {
            var failure = detailOutcome.Error!;
            var redactedDiag = string.IsNullOrWhiteSpace(failure.DiagnosticKey)
                                   ? null
                                   : SecretRedactor.RedactAndTruncate(failure.DiagnosticKey!, 240);
            PublishState
                (s => s with
                 {
                     IsLoading = false,
                     IsMutating = false,
                     IsRestarting = false,
                     RequiresDshRestart = _inventoryService.RequiresDshRestart,
                     IsFullWebUiCompatEnabled = _inventoryService.IsFullWebUiCompatEnabled,
                     FailureCode = failure.Code.ToString(),
                     FeedbackDiagnostic = redactedDiag,
                     StatusKey = null
                 }
                );
            return;
        }

        var detail = detailOutcome.Value!;

        // 融合本机已安装状态与官方配置区块（清单不可用时安静跳过，不阻断远端详情展示）
        PluginEntryView? localEntry = null;
        var invOutcome = await _inventoryService.LoadInventoryAsync(true, ct).ConfigureAwait(false);
        if (invOutcome.IsOk && invOutcome.Value is not null)
            localEntry = FindMatchingEntry(invOutcome.Value.Entries, detail.PackageName);
        timing.Mark("inventory");

        var settingsInfo = localEntry is not null
                               ? await TryLoadSettingsForEntryAsync(localEntry, language, ct).ConfigureAwait(false)
                               : LoadedSettingsInfo.Empty;
        timing.Mark("settings");

        var shortTitle = PluginDisplayFormatter.FormatCatalog
            (
             new PluginCatalogEntryView
                 (
                  detail.PackageName,
                  detail.LatestVersion,
                  detail.Description,
                  detail.Keywords,
                  detail.Author,
                  null,
                  detail.NpmUrl,
                  detail.IsOfficialScope,
                  localEntry is not null,
                  localEntry?.Version,
                  detail.RecommendedInstallSpec
                 )
            ).ShortTitle;

        var isInstalled = localEntry is not null;
        var canInstall = !isInstalled && PluginPackageValidator.IsValidInstallSpec(detail.RecommendedInstallSpec);
        var availability = localEntry?.Availability ?? (isInstalled ? "profile" : null);
        var hasUpdate = isInstalled &&
                        PluginVersionComparer.IsUpdateAvailable(localEntry?.Version, detail.LatestVersion);
        var canUpgrade = hasUpdate
                      && localEntry is not null
                      && localEntry.IsInstalledInProfile
                      && !localEntry.IsProtected
                      && !string.Equals(availability, "installation", StringComparison.OrdinalIgnoreCase)
                      && PluginPackageValidator.IsValidInstallSpec($"{detail.PackageName}@{detail.LatestVersion}");

        PublishState
            (_ => new PluginDetailUiState
                 (
                  false,
                  false,
                  false,
                  false,
                  isInstalled,
                  _inventoryService.IsFullWebUiCompatEnabled,
                  _inventoryService.RequiresDshRestart,
                  shortTitle,
                  detail.PackageName,
                  localEntry?.EntryId,
                  localEntry?.ModuleName ?? detail.PackageName,
                  localEntry?.Version ?? detail.LatestVersion,
                  detail.LatestVersion,
                  !string.IsNullOrWhiteSpace(detail.Description) ? detail.Description : localEntry?.Description,
                  detail.ReadmeMarkdown,
                  string.IsNullOrWhiteSpace(detail.ReadmeMarkdown) ? null : "npm-readme",
                  string.IsNullOrWhiteSpace(detail.ReadmeMarkdown) ? null : "README.md",
                  localEntry?.Enabled ?? false,
                  localEntry?.FiberPhase,
                  localEntry?.DiagnosticSummary,
                  detail.HasCustomWebUi || (localEntry?.HasCustomWebUi ?? false),
                  detail.HasBundleManifest || (localEntry?.HasBundleManifest ?? false),
                  localEntry?.IsTrimmedByNativeMode ?? false,
                  localEntry?.IsProtected ?? PluginPackageValidator.IsProtectedPackage(detail.PackageName),
                  localEntry?.CanToggle ?? false,
                  localEntry?.CanUninstall ?? false,
                  canInstall,
                  HasUpdate: hasUpdate,
                  CanUpgrade: canUpgrade,
                  Availability: availability,
                  RecommendedInstallSpec: detail.RecommendedInstallSpec,
                  Author: detail.Author ?? localEntry?.Author,
                  License: detail.License ?? localEntry?.License,
                  HomepageUrl: detail.HomepageUrl ?? localEntry?.HomepageUrl,
                  RepositoryUrl: detail.RepositoryUrl ?? localEntry?.RepositoryUrl,
                  NpmUrl: detail.NpmUrl,
                  HasSettings: settingsInfo.HasSettings,
                  SettingsWritable: settingsInfo.Writable,
                  SettingsNamespace: settingsInfo.Namespace,
                  SettingsRevision: settingsInfo.Revision,
                  FailureCode: null,
                  StatusKey: statusKeyOnSuccess,
                  FeedbackDiagnostic: null
                 )
                 {
                     Keywords = detail.Keywords,
                     AvailableVersions = detail.AvailableVersions,
                     ConfigFields = settingsInfo.Fields,
                     SecretSlots = settingsInfo.Secrets
                 }
            );
    }

    private async Task<Outcome<Unit>> HandleSettingsWriteOutcomeAsync
    (
        Outcome<SettingsNamespaceView> writeOutcome,
        string ns,
        string statusKeyOnSuccess,
        CancellationToken ct
    )
    {
        if (writeOutcome.IsOk && writeOutcome.Value is { } updatedView)
        {
            var currentWritable = State.SettingsWritable;
            var locale = ResolveLocalePrefix(_loadedLanguage);
            var parsedFields = PluginSettingsSchemaParser.ParseFields(updatedView, currentWritable, locale);
            PublishState
                (s => s with
                 {
                     IsSavingConfig = false,
                     HasSettings = parsedFields.Count > 0 || updatedView.Secrets.Count > 0,
                     SettingsNamespace = updatedView.Namespace,
                     SettingsRevision = updatedView.Revision,
                     ConfigFields = parsedFields,
                     SecretSlots = updatedView.Secrets,
                     FailureCode = null,
                     StatusKey = statusKeyOnSuccess,
                     FeedbackDiagnostic = null
                 }
                );
            return Outcome<Unit>.Ok(Unit.Value);
        }

        var failure = writeOutcome.Error!;
        if (failure.Code == DshFailureCode.SettingsConflict)
        {
            // 乐观锁冲突：自动重新拉取最新 describe，把最新 revision 与字段视图同步给用户后提示重试。
            var refreshed = await TryLoadSettingsByNamespaceAsync(ns, _loadedLanguage, ct).ConfigureAwait(false);
            PublishState
                (s => s with
                 {
                     IsSavingConfig = false,
                     HasSettings = refreshed.HasSettings || s.HasSettings,
                     SettingsWritable = refreshed.HasSettings ? refreshed.Writable : s.SettingsWritable,
                     SettingsNamespace = refreshed.Namespace ?? s.SettingsNamespace,
                     SettingsRevision = refreshed.Revision ?? s.SettingsRevision,
                     ConfigFields = refreshed.HasSettings ? refreshed.Fields : s.ConfigFields,
                     SecretSlots = refreshed.HasSettings ? refreshed.Secrets : s.SecretSlots,
                     FailureCode = DshFailureCode.SettingsConflict.ToString(),
                     StatusKey = "plugin_detail.status.config_conflict_refreshed",
                     FeedbackDiagnostic = failure.DiagnosticKey
                 }
                );
            return Outcome<Unit>.Fail(failure);
        }

        var redacted = string.IsNullOrWhiteSpace(failure.DiagnosticKey)
                           ? null
                           : SecretRedactor.RedactAndTruncate(failure.DiagnosticKey!, 240);
        PublishState
            (s => s with
             {
                 IsSavingConfig = false,
                 FailureCode = failure.Code.ToString(),
                 StatusKey = null,
                 FeedbackDiagnostic = redacted
             }
            );
        return Outcome<Unit>.Fail(failure);
    }

    private async Task<string?> ResolveMatchingBundleNameAsync
    (
        PluginEntryView entry,
        string packageName,
        CancellationToken ct
    )
    {
        var bundlesOutcome = await _gateway.ListPluginBundlesAsync(ct).ConfigureAwait(false);
        if (!bundlesOutcome.IsOk || bundlesOutcome.Value is null) return null;

        foreach (var bundle in bundlesOutcome.Value)
        {
            if (string.Equals(bundle.Name, packageName, StringComparison.Ordinal)) return bundle.Name;
            foreach (var row in bundle.Rows)
            {
                if (!string.IsNullOrWhiteSpace(row.EntryId) &&
                    string.Equals(row.EntryId, entry.EntryId, StringComparison.Ordinal))
                    return bundle.Name;
                if (string.Equals(row.ModuleName, entry.ModuleName, StringComparison.Ordinal)) return bundle.Name;
            }
        }

        return null;
    }

    private async Task<LoadedSettingsInfo> TryLoadSettingsForEntryAsync
    (
        PluginEntryView entry,
        string language,
        CancellationToken ct
    )
    {
        var describeOutcome = await _inventoryService.GetSettingsSnapshotAsync(ct).ConfigureAwait(false);
        if (!describeOutcome.IsOk || describeOutcome.Value is null) return LoadedSettingsInfo.Empty;

        var snapshot = describeOutcome.Value;
        var candidateIds = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(entry.SettingsNamespace)) candidateIds.Add(entry.SettingsNamespace!);
        if (!string.IsNullOrWhiteSpace(entry.EntryId))
        {
            candidateIds.Add(entry.EntryId);
            if (entry.EntryId.StartsWith
                    ("include:", StringComparison.Ordinal))
                candidateIds.Add(entry.EntryId["include:".Length..]);
            var lastColon = entry.EntryId.LastIndexOf(':');
            if (lastColon >= 0 && lastColon + 1 < entry.EntryId.Length)
                candidateIds.Add(entry.EntryId[(lastColon + 1)..]);
        }

        SettingsNamespaceView? matched = null;
        foreach (var candidate in candidateIds)
        {
            matched = snapshot.Namespaces.FirstOrDefault
                (n =>
                     string.Equals(n.Namespace, candidate, StringComparison.Ordinal)
                );
            if (matched is not null) break;
        }

        if (matched is null) return LoadedSettingsInfo.Empty;

        var locale = ResolveLocalePrefix(language);
        var fields = PluginSettingsSchemaParser.ParseFields(matched, snapshot.Writable, locale);
        if (fields.Count == 0 && matched.Secrets.Count == 0) return LoadedSettingsInfo.Empty;

        return new LoadedSettingsInfo
            (
             true,
             snapshot.Writable,
             matched.Namespace,
             matched.Revision,
             fields,
             matched.Secrets
            );
    }

    private async Task<LoadedSettingsInfo> TryLoadSettingsByNamespaceAsync
    (
        string ns,
        string language,
        CancellationToken ct
    )
    {
        var describeOutcome = await _inventoryService.GetSettingsSnapshotAsync(ct).ConfigureAwait(false);
        if (!describeOutcome.IsOk || describeOutcome.Value is null) return LoadedSettingsInfo.Empty;

        var snapshot = describeOutcome.Value;
        var matched = snapshot.Namespaces.FirstOrDefault
            (n =>
                 string.Equals(n.Namespace, ns, StringComparison.Ordinal)
            );
        if (matched is null) return LoadedSettingsInfo.Empty;

        var locale = ResolveLocalePrefix(language);
        var fields = PluginSettingsSchemaParser.ParseFields(matched, snapshot.Writable, locale);
        return new LoadedSettingsInfo
            (
             fields.Count > 0 || matched.Secrets.Count > 0,
             snapshot.Writable,
             matched.Namespace,
             matched.Revision,
             fields,
             matched.Secrets
            );
    }

    private static PluginEntryView? FindMatchingEntry(IReadOnlyList<PluginEntryView> entries, string target)
    {
        foreach (var entry in entries)
            if (string.Equals(entry.EntryId, target, StringComparison.Ordinal))
                return entry;

        foreach (var entry in entries)
            if (string.Equals(entry.PackageName, target, StringComparison.Ordinal) ||
                string.Equals(entry.ModuleName, target, StringComparison.Ordinal))
                return entry;

        return null;
    }

    private static string ResolveLocalePrefix(string language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "zh";
        var dash = language.IndexOf('-');
        return (dash > 0 ? language[..dash] : language).ToLowerInvariant();
    }

    private void PublishMutationFailure(DshFailure failure)
    {
        PublishState
            (s => s with
             {
                 IsMutating = false,
                 RequiresDshRestart = _inventoryService.RequiresDshRestart,
                 FailureCode = failure.Code.ToString(),
                 StatusKey = null,
                 FeedbackDiagnostic = string.IsNullOrWhiteSpace(failure.DiagnosticKey)
                                          ? null
                                          : SecretRedactor.RedactAndTruncate(failure.DiagnosticKey!, 240)
             }
            );
    }

    private void PublishState(Func<PluginDetailUiState, PluginDetailUiState> transform)
    {
        PluginDetailUiState snapshot;
        lock (_stateLock)
        {
            snapshot = transform(_state);
            _state = snapshot;
        }

        StateChanged?.Invoke(snapshot);
    }

    private enum DetailSourceMode
    {
        None,
        Installed,
        Catalog
    }

    private sealed record LoadedSettingsInfo
    (
        bool HasSettings,
        bool Writable,
        string? Namespace,
        long? Revision,
        IReadOnlyList<PluginConfigFieldView> Fields,
        IReadOnlyList<SettingsSecretSlotView> Secrets
    )
    {
        public static readonly LoadedSettingsInfo Empty = new(false, false, null, null, [], []);
    }
}
