#region

using Android.Content;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;
using DshMobile.Agent.Protocol;
using DshMobile.Agent.Sdui;
using DshMobile.Agent.Transport;
using DshMobile.App.Notifications;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Core.Diagnostics;
using DshMobile.Runtime;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Migration;
using DshMobile.Runtime.Remote;

#endregion

namespace DshMobile.App.Bridge;

/// <summary>
///     应用级原生 Agent 连接与引擎作用域（N-04-01 / N-06-03 / N-06-04 / N-08-02 / N-08-06）：
///     驻留 <see cref="DshMobileApplication" /> 生命周期，免疫 Activity/Fragment 重建；
///     管理本地 DSH 与远程 SSH 隧道（<see cref="RemoteSshSession" />）双隔离原生会话栈，并实时同步工作租约（<see cref="WorkLeaseManager" />）。
/// </summary>
public sealed class AgentConnectionScope : IDisposable
{
    private readonly PluginCatalogCache _catalogCache = new();
    private readonly Context _appContext;
    private readonly Func<bool> _chatPluginSlotsEnabled;
    private readonly SemaphoreSlim _chatSlotsRefreshGate = new(1, 1);
    private readonly DshRemoteConnection _connection;
    private readonly RemoteDshGatewayClient _gateway;
    private readonly HiddenSessionStore _hiddenStore;
    private readonly KeptTranscriptStore _keptStore;
    private readonly RuntimeLayout _layout;
    private readonly Func<bool> _webOwnsChat;
    private readonly Lock _leaseSyncGate = new();
    private readonly WorkLeaseManager? _leases;
    private readonly Action<string> _log;
    private readonly NpmRegistryPluginSearchService _pluginCatalogSearch;
    private readonly PluginInventoryService _pluginInventoryService;
    private readonly RuntimePluginOperations _pluginOperations;
    private readonly HistoryReconciler _reconciler;
    private readonly Lock _remoteGate = new();
    private readonly RequestsEngine _requests;
    private readonly SendStateMachine _sends;
    private readonly IDisposable _stoppingHook;
    private readonly Lock _tokenGate = new();
    private readonly TranscriptEngine _transcripts;
    private IDshTokenSource? _activeTokenSource;
    private IDisposable? _approvalLease;
    private IDisposable? _chatLease;
    private int _chatSlotsCliVersionsSynced;
    private int _chatSlotsManifestRefreshInFlight;
    private int _chatSlotsRefreshPending;
    private int _disposed;
    private IDisposable? _reconcileLease;
    private RemoteTargetBundle? _remoteBundle;
    private IDshTokenSource? _tokenSubscription;

    public AgentConnectionScope
    (
        Context context,
        RuntimeCoordinator runtime,
        RuntimeLayout layout,
        Action<string> log,
        Func<CancellationToken, Task<RuntimeStartResult>>? restartHostAsync = null,
        WorkLeaseManager? leases = null,
        Func<bool>? isBrowserMode = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(log);
        _layout = layout;
        // 宿主已停止或切回浏览器主模式的过渡期内 Host.WebPrimary 可能为 false，
        // 追加浏览器模式判定，避免误触发会话槽刷新或令牌源切换。
        _webOwnsChat = () => runtime.Host?.WebPrimary == true || isBrowserMode?.Invoke() == true;
        _log = log;
        _leases = leases;

        // 本作用域驻留应用生命周期：实验开关的读取委托只捕获应用上下文，绝不强引用传入的 Activity。
        _appContext = context.ApplicationContext ?? context;

        var connOptions = new RemoteConnectionOptions(new Uri(RuntimeConstants.DshBaseUrl));
        _connection = new DshRemoteConnection
            (
             connOptions,
             () => runtime.Host?.WebPrimary == true ? null : Volatile.Read(ref _activeTokenSource)?.Token ?? runtime.Host?.Token,
             log: log
            );
        _gateway = new RemoteDshGatewayClient(_connection);
        _transcripts = new TranscriptEngine();
        _requests = new RequestsEngine(_gateway, _gateway, _transcripts);
        _sends = new SendStateMachine(_gateway, _gateway);
        _reconciler = new HistoryReconciler(_gateway, _gateway);
        var cacheDir = Path.Combine(layout.HostStateDir, "agent-cache");
        _keptStore = new KeptTranscriptStore(cacheDir);
        _hiddenStore = new HiddenSessionStore(cacheDir);
        // 启动阶段即预加载本机隐藏会话表，确保首屏与离线缓存过滤一致。
        _ = _hiddenStore.LoadAsync();
        Chat = new ChatViewModel
            (_gateway, _transcripts, _requests, _sends, _reconciler, _keptStore, hiddenStore: _hiddenStore);
        Credentials = new CredentialsViewModel
            (_gateway, Path.Combine(layout.HostStateDir, "custom-credential-refs.txt"));
        Sessions = new SessionsViewModel(_gateway, _requests, _keptStore, _hiddenStore, _transcripts);
        _pluginOperations = new RuntimePluginOperations
            (
             runtime,
             restartHostAsync ?? (ct => runtime.RestartWebHostAsync(ct))
            );
        // 实验性 SDUI：缓存根目录固定为 user-data/.dsh/dshmobile，存储内部再追加 sdui-cache/。
        PluginSduiStore = new PluginSduiStore(Path.Combine(layout.UserDataDir, ".dsh", "dshmobile"), _pluginOperations);
        // ADR-0046 阶段 2：对话页插件槽协调器，只消费本地宿主已落盘的 SDUI 文档；
        // 远程 SSH 会话有自己的独立网关与清单栈，不在此处共享。
        _chatPluginSlotsEnabled = () => UiPrefs.ChatPluginSlotsEnabled(_appContext);
        ChatPluginSlots = new ChatPluginSlotService
            (
             PluginSduiStore,
             _gateway,
             _chatPluginSlotsEnabled,
             log: _log
            );
        // ADR-0038：原生面板改为契约派生（零模型依赖），不再有应用级生成协调器。
        // ADR-0042：应用级后台只读试跑；派生落盘后异步探测，页面销毁不取消。
        PluginProbeCoordinator = new PluginProbeCoordinator(_gateway, _log);
        PluginSduiDerivation = new PluginSduiDerivationService
            (
             _gateway, PluginSduiStore, _log, PluginProbeCoordinator
            );
        _pluginCatalogSearch = new NpmRegistryPluginSearchService();
        // 生产组合根启用 30 秒清单/配置快照：列表 → 详情不再重复跑 guest CLI 与 settings/describe。
        _pluginInventoryService = new PluginInventoryService
            (
             _gateway, _pluginOperations, _pluginCatalogSearch, log, true
            );
        Plugins = new PluginsViewModel(_gateway, _pluginInventoryService, _pluginCatalogSearch);
        Inbox = new InboxViewModel(_requests, ResolveSessionTitle);
        RequestNotifications = new BackgroundRequestNotificationCoordinator
            (
             _requests,
             new AgentRequestNotificationSurface(context),
             ResolveSessionTitle
            );

        Chat.StateChanged += OnChatStateChanged;
        Sessions.StateChanged += OnSessionsStateChanged;
        Plugins.StateChanged += OnPluginsStateChanged;
        _requests.RequestsChanged += OnRequestsChanged;
        _connection.GenerationChanged += OnGenerationChanged;
        _stoppingHook = runtime.AddHostStoppingHook(NotifyHostStoppingAsync);
    }

    public ChatViewModel Chat { get; }

    public CredentialsViewModel Credentials { get; }

    public SessionsViewModel Sessions { get; }

    public PluginsViewModel Plugins { get; }

    /// <summary>实验性插件 SDUI 文档存储（版本化缓存 + 包内置清单回退），供详情页与生成服务共享。</summary>
    public PluginSduiStore PluginSduiStore { get; }

    /// <summary>
    ///     对话页第三方插件受控槽位协调器（ADR-0046）：状态胶囊、快捷托盘动作与工具富卡片索引。
    ///     只消费本地宿主已落盘的文档；开关关闭时保持 <c>Disabled</c> 空快照。
    /// </summary>
    public ChatPluginSlotService ChatPluginSlots { get; }

    /// <summary>
    ///     插件原生面板的契约派生编排（ADR-0038 B4）：缓存 → 内置清单 → <c>sduiDescribe/describe</c> → 派生 →
    ///     只读试跑 → 版本化缓存。零模型依赖，页面销毁即取消当前派生。
    /// </summary>
    public PluginSduiDerivationService PluginSduiDerivation { get; }

    /// <summary>应用级后台只读试跑协调器（ADR-0042），供派生编排与面板共享。</summary>
    public PluginProbeCoordinator PluginProbeCoordinator { get; }

    public InboxViewModel Inbox { get; }

    public BackgroundRequestNotificationCoordinator RequestNotifications { get; }

    /// <summary>供 <see cref="IdleStopPolicy" /> 判定本地与远程 Agent 是否全部处于 Idle 且无挂起请求。</summary>
    public bool IsAgentIdleForIdleStop
    {
        get
        {
            var chatState = Chat.State;
            if (chatState.IsReconciling || chatState.IsSending || chatState.Transcript.Phase != RunPhase.Idle)
                return false;
            if (_requests.Snapshot().Count > 0) return false;
            if (Sessions.State.Sessions.Any(s => s.Running)) return false;
            lock (_remoteGate)
            {
                if (_remoteBundle is { } remote)
                {
                    var rs = remote.Chat.State;
                    if (rs.IsReconciling || rs.IsSending || rs.Transcript.Phase != RunPhase.Idle ||
                        remote.Requests.Snapshot().Count > 0)
                        return false;
                }
            }

            return true;
        }
    }

    /// <summary>当前绑定的远程 SSH 主机原生会话 ViewModel（未连接时为 null，N-08-06）。</summary>
    public ChatViewModel? RemoteChat
    {
        get
        {
            lock (_remoteGate)
            {
                return _remoteBundle?.Chat;
            }
        }
    }

    public string? RemoteHostLabel
    {
        get
        {
            lock (_remoteGate)
            {
                return _remoteBundle?.Label;
            }
        }
    }

    public bool IsRemoteEndpointReady
    {
        get
        {
            lock (_remoteGate)
            {
                return _remoteBundle is { Session: { IsConnected: true, LoopbackBaseUri: not null } s } &&
                       !string.IsNullOrEmpty(s.Token);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        UnbindTokenSource();
        Chat.StateChanged -= OnChatStateChanged;
        Sessions.StateChanged -= OnSessionsStateChanged;
        Plugins.StateChanged -= OnPluginsStateChanged;
        _requests.RequestsChanged -= OnRequestsChanged;
        _connection.GenerationChanged -= OnGenerationChanged;
        _stoppingHook.Dispose();
        PluginProbeCoordinator.Dispose();
        // 槽位协调器只持有内存快照与并发闸门；释放后所有刷新入口立即静默返回。
        ChatPluginSlots.Dispose();
        lock (_leaseSyncGate)
        {
            UpdateLeaseSlot(ref _chatLease, false, WorkLeaseKind.Chat, "chat.turn");
            UpdateLeaseSlot(ref _reconcileLease, false, WorkLeaseKind.Reconcile, "chat.reconcile");
            UpdateLeaseSlot(ref _approvalLease, false, WorkLeaseKind.Approval, "agent.approval");
        }

        _ = DisposeResourcesAsync();
    }

    /// <summary>按页面作用域创建插件详情与官方 <c>settings/*</c> 实时配置 ViewModel（ADR-0034）。</summary>
    public PluginDetailViewModel CreatePluginDetailViewModel()
    {
        return new PluginDetailViewModel
            (_gateway, _pluginInventoryService, _pluginOperations, _pluginCatalogSearch, _log, _catalogCache);
    }

    /// <summary>按页面作用域创建插件 SDUI 渲染 ViewModel；调用方负责释放。</summary>
    public PluginSduiViewModel CreatePluginSduiViewModel()
    {
        return new PluginSduiViewModel(_gateway, PluginProbeCoordinator);
    }

    /// <summary>
    ///     宿主 describe 通道：只查询插件公开契约（含可选 <c>LiveSdui</c> 发现声明），
    ///     供插件 SDUI 面板在落静态缓存前探测是否会话语义。
    /// </summary>
    public Task<Outcome<SduiDescribeResult>> DescribePluginContractAsync
    (
        string packageName,
        CancellationToken ct = default
    )
    {
        return _gateway.DescribePluginContractAsync(packageName, ct);
    }

    /// <summary>
    ///     按 ADR-0033 将已建立并启动远程 <c>dsh web</c> 的 <see cref="RemoteSshSession" /> 接入独立 <see cref="IDshGateway" /> 栈（N-08-06）。
    ///     不修改本地 <see cref="KeptTranscriptStore" />，并保持 Keystore 不可导出私钥与主机指纹固定策略。
    /// </summary>
    public ChatViewModel AttachRemoteHost(string label, RemoteSshSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(session);

        RemoteTargetBundle? oldToDispose = null;
        RemoteTargetBundle? targetToReturn;
        lock (_remoteGate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_remoteBundle is { } existing && string.Equals
                    (existing.ProfileId, session.Profile.Id, StringComparison.Ordinal))
            {
                existing.RebindSession(label, session);
                targetToReturn = existing;
            }
            else
            {
                oldToDispose = _remoteBundle;
                targetToReturn = new RemoteTargetBundle(label, session, _log);
                _remoteBundle = targetToReturn;
            }
        }

        if (oldToDispose is not null) _ = oldToDispose.DisposeAsync().AsTask();
        targetToReturn.PrepareForConnect();
        return targetToReturn.Chat;
    }

    /// <summary>断开并清理远程 SSH 原生会话栈（SSH 主动断开或删除主机时调用）。</summary>
    public void DetachRemoteHost()
    {
        RemoteTargetBundle? old;
        lock (_remoteGate)
        {
            old = _remoteBundle;
            _remoteBundle = null;
        }

        if (old is not null) _ = old.DisposeAsync().AsTask();
    }

    /// <summary>只读盘点升级前留存的 <c>user-data/.dsh</c> 会话与凭据存在态（绝不读取密钥或改动原目录，N-05-05）。</summary>
    public WebProfileInventoryReport InspectWebProfileReadOnly()
    {
        var remoteIds = Sessions.State.Sessions
                                .Select(s => s.SessionId)
                                .ToHashSet(StringComparer.Ordinal);
        return WebProfileInventory.InspectReadOnly(_layout.UserDataDir, remoteIds);
    }

    /// <summary>
    ///     在 <see cref="DshHost.StartAsync" /> 就绪后执行 Route B 协议握手，挂载 <see cref="StartupTrace" />
    ///     记录 <c>protocol.connected</c>/<c>protocol.initialized</c> 并在宿主重启后恢复重连状态（F4 / F14）。
    /// </summary>
    public async Task<DshHostResult> PerformStartupHandshakeAsync
    (
        IDshTokenSource tokenSource,
        Action<DshHostPhase> setPhase,
        StartupTrace? trace,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(tokenSource);
        ArgumentNullException.ThrowIfNull(setPhase);
        if (Volatile.Read(ref _disposed) != 0)
            return new DshHostResult(false, "PROTOCOL_DISPOSED", "agent connection scope is disposed");
        // Web 主模式下聊天与审批归官方 Web 页面：兜底禁止原生可写客户端发起握手或连接写通道。
        if (_webOwnsChat())
            return new DshHostResult(false, "PROTOCOL_WEB_PRIMARY", "native protocol handshake is disabled in web primary mode");

        Volatile.Write(ref _activeTokenSource, tokenSource);
        // 客户端双保险：订阅启动令牌更新。若握手时令牌尚未就绪（HTTP 先于 stdout 就绪），
        // token 到达即主动 RequestReconnect，立即打断连接退避，而不是睡满 BackoffBase。
        BindTokenSource(tokenSource);
        _connection.PrepareForHostStart(trace);
        setPhase(DshHostPhase.ProtocolConnecting);

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await _connection.ConnectAsync(handshakeCts.Token).ConfigureAwait(false);
            setPhase(DshHostPhase.Initializing);
            Volatile.Write(ref _chatSlotsCliVersionsSynced, 0);
            Plugins.NotifyHostStarted();
            // 宿主刚就绪即异步聚合一次对话插件槽，缩短聊天页首次进入的空窗；
            // 不跟随握手令牌（握手结束即取消），也不等待结果。
            _ = RefreshChatPluginSlotsAsync(true, CancellationToken.None);
            return new DshHostResult(true, RuntimeErrorCodes.Ok, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log($"agent: startup protocol handshake failed ({ex.GetType().Name})");
            return new DshHostResult
                (false, "PROTOCOL_HANDSHAKE_FAILED", $"route b handshake failed ({ex.GetType().Name})");
        }
        finally
        {
            _connection.SetTrace(null);
        }
    }

    /// <summary>
    ///     轻量异步刷新对话插件槽：聚合已启用插件的已落盘 SDUI 文档，再按开关与冷却刷新状态胶囊。
    ///     仅针对本地宿主（远程 SSH 会话有独立栈）；开关关闭、宿主未就绪或已有刷新在途时立即返回，
    ///     绝不在调用线程上等待网络或磁盘，任何失败都只记脱敏类型名、不向聊天主流程抛异常。
    /// </summary>
    public async Task RefreshChatPluginSlotsAsync(bool forcePills, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || _webOwnsChat()) return;

        try
        {
            // 已有刷新在途时只登记一次补跑，避免插件列表频繁变化叠成并发风暴。
            if (!await _chatSlotsRefreshGate.WaitAsync(0, ct).ConfigureAwait(false))
            {
                Interlocked.Exchange(ref _chatSlotsRefreshPending, 1);
                return;
            }

            try
            {
                // 同一次调用链只允许补拉一次插件清单，防止「零已安装插件」时反复自我触发。
                var allowInventoryRefresh = true;
                do
                {
                    Interlocked.Exchange(ref _chatSlotsRefreshPending, 0);
                    await RefreshChatPluginSlotsCoreAsync(forcePills, allowInventoryRefresh, ct)
                       .ConfigureAwait(false);
                    allowInventoryRefresh = false;
                }
                while (Volatile.Read(ref _chatSlotsRefreshPending) != 0 && !ct.IsCancellationRequested);
            }
            finally
            {
                _chatSlotsRefreshGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主停机或页面销毁：静默停止，不视为失败。
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 槽位刷新失败只影响聊天顶栏与快捷托盘，绝不阻塞或中断聊天主流程。
            _log($"chat_plugin_slots.refresh_failed ({ex.GetType().Name})");
        }
    }

    private async Task RefreshChatPluginSlotsCoreAsync
    (
        bool forcePills,
        bool allowInventoryRefresh,
        CancellationToken ct
    )
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        // 开关关闭：只把协调器收敛为 Disabled 快照，不读取任何插件文档、也不补拉清单。
        if (!ReadChatPluginSlotsEnabled())
        {
            await ChatPluginSlots.RefreshDescriptorsAsync([], ct).ConfigureAwait(false);
            return;
        }

        // 只读取未筛选的全量条目：插件目录页的搜索/筛选只影响 UI 列表，
        // 绝不能让 State.Entries 为 0 时把对话页插件槽一并清空。
        var entries = Plugins.AllEntries;
        if (allowInventoryRefresh &&
            CanRefreshLocalPluginInventory(Plugins.State) &&
            (entries.Count == 0 || HasVersionlessEnabledEntryWithCachedDocuments(entries)))
        {
            // 列表为空，或已有 SDUI 缓存但仍存在「已启用且版本为空」的条目时补拉一次清单：
            // 版本为空会导致缓存键匹配失败，必须先补出真实版本才能命中 sdui-cache/。
            await RefreshLocalPluginInventoryOnceAsync(ct).ConfigureAwait(false);
            entries = Plugins.AllEntries;
        }

        await ChatPluginSlots.RefreshDescriptorsAsync(entries, ct).ConfigureAwait(false);

        // 底栏紧凑胶囊会记录用户最近选中的插件：把该包名作为刷新首选，
        // 让排序靠后的常用插件也能在全局 3 个胶囊预算内优先拿到真实数据。
        var preferredPackage = UiPrefs.ChatPluginLastSelectedPackage(_appContext);
        await ChatPluginSlots.RefreshStatusPillsAsync(forcePills, preferredPackage, ct).ConfigureAwait(false);
    }

    /// <summary>读取实验开关；委托本身已 fail-closed，这里再兜一层，避免开关异常影响调用方。</summary>
    private bool ReadChatPluginSlotsEnabled()
    {
        try
        {
            return _chatPluginSlotsEnabled();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    ///     本地宿主就绪且没有其他插件操作在途时才补拉清单。
    ///     首帧尚未探测能力（CanListPlugins 未就绪）时也允许补拉，由 Plugins.RefreshAsync 内部的
    ///     ProbeCapabilitiesAsync 自动探测；仅当已确认 plugins.unsupported 时才停止补拉。
    /// </summary>
    private static bool CanRefreshLocalPluginInventory(PluginsUiState state)
    {
        return state.IsHostReady &&
               !state.IsLoading &&
               !state.IsMutating &&
               !state.IsRestarting &&
               !string.Equals(state.DiagnosticSummary, "plugins.unsupported", StringComparison.Ordinal);
    }

    /// <summary>
    ///     已存在版本化 SDUI 缓存，但当前生命周期内尚未完成含 CLI 版本号的清单补拉：
    ///     若全量条目里尚无任何版本号（例如启动初期以 <c>includeCliPackages: false</c> 拉取），
    ///     则允许补拉一次真实版本以命中 <c>sdui-cache/&lt;pkg&gt;@&lt;ver&gt;.json</c>；
    ///     完成后置位防重入，避免宿主内置的百余个无版本 Cordis 入口反复触发 3 秒级 CLI 扫描循环。
    /// </summary>
    private bool HasVersionlessEnabledEntryWithCachedDocuments(IReadOnlyList<PluginEntryView> entries)
    {
        if (Volatile.Read(ref _chatSlotsCliVersionsSynced) != 0) return false;
        if (!PluginSduiStore.HasCachedDocuments()) return false;

        var hasVersionlessEnabled = false;
        foreach (var entry in entries)
        {
            if (entry is not { Enabled: true, IsTrimmedByNativeMode: false }) continue;

            if (!string.IsNullOrWhiteSpace(entry.Version))
            {
                // 已有任意带版本号条目说明 CLI 清单已合并过，直接标记已同步。
                Volatile.Write(ref _chatSlotsCliVersionsSynced, 1);
                return false;
            }

            hasVersionlessEnabled = true;
        }

        return hasVersionlessEnabled;
    }

    /// <summary>轻量补拉一次插件清单：同一时刻只允许一个补拉，失败静默（由既有诊断展示）。</summary>
    private async Task RefreshLocalPluginInventoryOnceAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _chatSlotsManifestRefreshInFlight, 1, 0) != 0) return;

        try
        {
            // 已有任何版本化 SDUI 缓存时补扫 guest CLI 包以拿到真实版本，命中 sdui-cache/<pkg>@<ver>.json；
            // 零缓存用户保持 false，避免冷启动直接进对话页时额外拉起 CLI。
            var includeCliPackages = PluginSduiStore.HasCachedDocuments();
            await Plugins.RefreshAsync(includeCliPackages, ct).ConfigureAwait(false);
            if (includeCliPackages) Volatile.Write(ref _chatSlotsCliVersionsSynced, 1);
        }
        finally
        {
            Interlocked.Exchange(ref _chatSlotsManifestRefreshInFlight, 0);
        }
    }

    /// <summary>插件列表或宿主就绪状态变化时触发；事件可能在任意线程发布，只做一次异步调度。</summary>
    private void OnPluginsStateChanged(PluginsUiState state)
    {
        if (Volatile.Read(ref _disposed) != 0 || _webOwnsChat()) return;

        // 宿主未就绪且没有可用列表时，等就绪通知到达后再刷新，避免启动阶段空转。
        if (!state.IsHostReady && state.Entries.Count == 0) return;

        _ = RefreshChatPluginSlotsAsync(false);
    }

    /// <summary>绑定当前启动令牌源；切换宿主时先解绑旧源，避免同一作用域重复订阅或泄漏事件处理器。</summary>
    private void BindTokenSource(IDshTokenSource tokenSource)
    {
        lock (_tokenGate)
        {
            if (ReferenceEquals(_tokenSubscription, tokenSource)) return;
            if (_tokenSubscription is not null) _tokenSubscription.TokenChanged -= OnTokenSourceChanged;
            _tokenSubscription = tokenSource;
            tokenSource.TokenChanged += OnTokenSourceChanged;
        }
    }

    /// <summary>解绑启动令牌源（停机 / 释放时调用）。可重复调用。</summary>
    private void UnbindTokenSource()
    {
        lock (_tokenGate)
        {
            if (_tokenSubscription is not null)
            {
                _tokenSubscription.TokenChanged -= OnTokenSourceChanged;
                _tokenSubscription = null;
            }
        }
    }

    private void OnTokenSourceChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // Web 主模式下不再由令牌变更触发原生连接/重连循环。
        if (_webOwnsChat()) return;
        if (string.IsNullOrEmpty((sender as IDshTokenSource)?.Token))
            // 令牌被清空属于停机 / 排空路径，由 NotifyHostStoppingAsync 处理，不触发重连。
            return;
        if (_connection.State is RemoteConnectionState.Connected or RemoteConnectionState.Draining
                                                                 or RemoteConnectionState.Disposed)
            return;
        _connection.RequestReconnect();
    }

    private string? ResolveSessionTitle(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var chatState = Chat.State;
        if (string.Equals(chatState.ActiveSession.SessionId, sessionId, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(chatState.SessionTitle))
            return chatState.SessionTitle;
        foreach (var item in Sessions.State.Sessions)
            if (string.Equals(item.SessionId, sessionId, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(item.DisplayTitle))
                return item.DisplayTitle;

        return null;
    }

    private void OnChatStateChanged(ChatUiState state)
    {
        if (state.ActiveSession.SessionId is { } sid and not "pending") Sessions.SetActiveSessionId(sid);
        Inbox.RefreshTitles();
        SyncLeases(state, _requests.Snapshot().Count);
    }

    private void OnRequestsChanged(IReadOnlyList<PendingInteractionCard> cards)
    {
        SyncLeases(Chat.State, cards.Count);
    }

    private void OnSessionsStateChanged(SessionsUiState _)
    {
        Inbox.RefreshTitles();
    }

    private void OnGenerationChanged(ConnectionGeneration? generation)
    {
        if (generation is not null) Chat.UpdateConnectionIdentity(generation.ClientId);

        // DSH 重启/重连后插件状态可能变化：丢弃后台探测快照，并允许重新同步一次 CLI 版本号。
        Volatile.Write(ref _chatSlotsCliVersionsSynced, 0);
        PluginProbeCoordinator.Clear();
    }

    private void SyncLeases(ChatUiState chatState, int pendingRequestCount)
    {
        if (_leases is null) return;
        var chatActive = chatState.IsSending || chatState.Transcript.Phase != RunPhase.Idle;
        var reconcileActive = chatState.IsReconciling;
        var approvalActive = pendingRequestCount > 0;
        lock (_leaseSyncGate)
        {
            UpdateLeaseSlot(ref _chatLease, chatActive, WorkLeaseKind.Chat, "chat.turn");
            UpdateLeaseSlot(ref _reconcileLease, reconcileActive, WorkLeaseKind.Reconcile, "chat.reconcile");
            UpdateLeaseSlot(ref _approvalLease, approvalActive, WorkLeaseKind.Approval, "agent.approval");
        }
    }

    private void UpdateLeaseSlot(ref IDisposable? slot, bool shouldHold, WorkLeaseKind kind, string label)
    {
        if (shouldHold)
        {
            slot ??= _leases!.Acquire(kind, label);
        }
        else if (slot is not null)
        {
            slot.Dispose();
            slot = null;
        }
    }

    private async Task NotifyHostStoppingAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        UnbindTokenSource();
        Sessions.NotifyHostStopping();
        Plugins.NotifyHostStopping();
        await Chat.NotifyHostStoppingAsync(ct).ConfigureAwait(false);
        await _connection.BeginDrainAsync(ct).ConfigureAwait(false);
        Volatile.Write(ref _activeTokenSource, null);
        lock (_leaseSyncGate)
        {
            UpdateLeaseSlot(ref _chatLease, false, WorkLeaseKind.Chat, "chat.turn");
            UpdateLeaseSlot(ref _reconcileLease, false, WorkLeaseKind.Reconcile, "chat.reconcile");
            UpdateLeaseSlot(ref _approvalLease, false, WorkLeaseKind.Approval, "agent.approval");
        }
    }

    private async Task DisposeResourcesAsync()
    {
        RemoteTargetBundle? remote;
        lock (_remoteGate)
        {
            remote = _remoteBundle;
            _remoteBundle = null;
        }

        if (remote is not null) await remote.DisposeAsync().ConfigureAwait(false);
        await Plugins.DisposeAsync().ConfigureAwait(false);
        _pluginCatalogSearch.Dispose();
        await RequestNotifications.DisposeAsync().ConfigureAwait(false);
        await Inbox.DisposeAsync().ConfigureAwait(false);
        await Sessions.DisposeAsync().ConfigureAwait(false);
        await Credentials.DisposeAsync().ConfigureAwait(false);
        await Chat.DisposeAsync().ConfigureAwait(false);
        await _requests.DisposeAsync().ConfigureAwait(false);
        await _transcripts.DisposeAsync().ConfigureAwait(false);
        _gateway.Dispose();
        await _connection.DisposeAsync().ConfigureAwait(false);
        // 最后再释放槽位刷新闸门：即使有在途刷新，也只会被静默收敛（异常已在刷新入口捕获）。
        _chatSlotsRefreshGate.Dispose();
    }

    private sealed class RemoteTargetBundle : IAsyncDisposable
    {
        private readonly DshRemoteConnection _connection;
        private readonly RemoteDshGatewayClient _gateway;
        private readonly Action<string> _log;
        private readonly HistoryReconciler _reconciler;
        private readonly SendStateMachine _sends;
        private readonly Lock _sessionGate = new();
        private readonly TranscriptEngine _transcripts;
        private string _label;
        private RemoteSshSession _session;

        public RemoteTargetBundle(string label, RemoteSshSession session, Action<string> log)
        {
            _label = label;
            _session = session;
            _log = log;
            ProfileId = session.Profile.Id;

            var options = new RemoteConnectionOptions(new Uri(RuntimeConstants.DshBaseUrl));
            _connection = new DshRemoteConnection
                (
                 options,
                 ReadToken,
                 log: msg => _log($"remote-agent: {msg}"),
                 baseUriProvider: ReadLoopbackUri
                );
            _gateway = new RemoteDshGatewayClient(_connection);
            _transcripts = new TranscriptEngine();
            Requests = new RequestsEngine(_gateway, _gateway, _transcripts);
            _sends = new SendStateMachine(_gateway, _gateway);
            _reconciler = new HistoryReconciler(_gateway, _gateway);
            Chat = new ChatViewModel(_gateway, _transcripts, Requests, _sends, _reconciler);

            _connection.GenerationChanged += OnGenerationChanged;
            _session.TokenChanged += OnSessionTokenChanged;
        }

        public string ProfileId { get; }
        public RequestsEngine Requests { get; }
        public ChatViewModel Chat { get; }

        public string Label
        {
            get
            {
                lock (_sessionGate)
                {
                    return _label;
                }
            }
        }

        public RemoteSshSession Session
        {
            get
            {
                lock (_sessionGate)
                {
                    return _session;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            lock (_sessionGate)
            {
                _session.TokenChanged -= OnSessionTokenChanged;
            }

            _connection.GenerationChanged -= OnGenerationChanged;
            await Chat.DisposeAsync().ConfigureAwait(false);
            await Requests.DisposeAsync().ConfigureAwait(false);
            await _transcripts.DisposeAsync().ConfigureAwait(false);
            _gateway.Dispose();
            await _connection.DisposeAsync().ConfigureAwait(false);
        }

        public void RebindSession(string label, RemoteSshSession nextSession)
        {
            lock (_sessionGate)
            {
                if (!ReferenceEquals(_session, nextSession))
                {
                    _session.TokenChanged -= OnSessionTokenChanged;
                    _session = nextSession;
                    _session.TokenChanged += OnSessionTokenChanged;
                }

                _label = label;
            }
        }

        public void PrepareForConnect()
        {
            _connection.PrepareForHostStart();
            _connection.RequestReconnect();
        }

        private string? ReadToken()
        {
            lock (_sessionGate)
            {
                return _session.Token;
            }
        }

        private Uri? ReadLoopbackUri()
        {
            lock (_sessionGate)
            {
                return _session.LoopbackBaseUri;
            }
        }

        private void OnSessionTokenChanged(object? sender, EventArgs e)
        {
            if (ReadToken() is null)
            {
                _ = _connection.BeginDrainAsync(CancellationToken.None);
            }
            else
            {
                _connection.PrepareForHostStart();
                _connection.RequestReconnect();
            }
        }

        private void OnGenerationChanged(ConnectionGeneration? generation)
        {
            if (generation is not null) Chat.UpdateConnectionIdentity(generation.ClientId);
        }
    }
}
