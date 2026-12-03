#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Android.Views;
using AndroidX.Activity;
using AndroidX.Core.View;
using AndroidX.RecyclerView.Widget;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;
using DshMobile.Agent.Rendering;
using DshMobile.Agent.Sdui;
using DshMobile.App.Bridge;
using DshMobile.App.Credentials;
using DshMobile.App.Files;
using DshMobile.App.Inbox;
using DshMobile.App.Plugins.Sdui;
using DshMobile.App.Ui;
using DshMobile.Runtime.Hosting;
using Google.Android.Material.AppBar;
using Google.Android.Material.Button;
using Google.Android.Material.Chip;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.Snackbar;
using Fragment = AndroidX.Fragment.App.Fragment;
using Log = Android.Util.Log;
using OperationCanceledException = System.OperationCanceledException;
using Orientation = Android.Content.Res.Orientation;
using Uri = Android.Net.Uri;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     纯原生 Material 3 聊天页（N-04-03 / N-04-04）：全部视图由 XML 布局加载，
///     通过 <see cref="ChatViewModel" /> 驻留应用级 ConnectionScope，免疫旋转与深色切换。
/// </summary>
public sealed class ChatFragment : Fragment
{
    private const int RequestImagePick = 81;
    private const string DraftInputKey = "chat.composer.draft";
    private const string SlashExpandedKey = "chat.slash.expanded";
    private readonly List<PromptAttachmentImage> _attachments = [];
    private readonly ChatPluginPillItem?[] _boundPluginPills = new ChatPluginPillItem?[3];
    private readonly ChatPluginComposerActionItem?[] _boundTrayPluginActions = new ChatPluginComposerActionItem?[4];
    private readonly MarkdownRenderCache _mdCache = new();
    private ChatTimelineAdapter _adapter = null!;
    private IMenuItem? _archiveMenuItem;
    private View _archivedBanner = null!;
    private MaterialButton _archivedUnarchiveBtn = null!;
    private View _attachmentsBar = null!;
    private LinearLayout _attachmentsList = null!;

    private BridgeHost _bridge = null!;
    private bool _cacheLoadInitiated;
    private IMenuItem? _cancelMenuItem;
    private View _composerControls = null!;
    private View _composerTray = null!;
    private bool _connectInitiated;
    private bool _embeddedInPane;
    private View _empty = null!;

    private bool _followBottom = true;
    private IMenuItem? _inboxMenuItem;
    private EditText _input = null!;
    private View _jumpBottomBar = null!;
    private bool _lastImeVisible;
    private PromptSendRequest? _lastSubmittedRequest;
    private LinearLayoutManager _layoutManager = null!;
    private RecyclerView _list = null!;
    private MaterialButton _loadOlderBtn = null!;
    private MaterialButton _modelPill = null!;
    private bool _onboardingPrompted;
    private bool _openedCredentials;
    private OnBackPressedCallback? _panelBackCallback;
    private string? _pendingFocusEventId;
    private Chip _pluginPillMore = null!;
    private Chip[] _pluginPillViews = [];
    private View _pluginPillsBar = null!;
    private bool _pluginSlotsRenderedEnabled;
    private long _pluginSlotsRenderedRevision = -1;
    private MaterialButton _plusBtn = null!;
    private IMenuItem? _removeMenuItem;
    private int _renderPosted;
    private ChatRequestSlotController _requestSlot = null!;
    private string? _requestedSessionId;
    private MaterialButton _sendBtn = null!;
    private long _sendGuardUntilMs;
    private SlashCommandAdapter _slashAdapter = null!;
    private bool _slashAutoFromInput;
    private View _slashEmpty = null!;
    private bool _slashExpanded;
    private string _slashFilterQuery = string.Empty;
    private RecyclerView _slashList = null!;
    private View _slashPanel = null!;
    private MaterialButton _statusAction = null!;
    private View _statusBanner = null!;
    private LinearProgressIndicator _statusProgress = null!;
    private TextView _statusText = null!;

    private MaterialToolbar _toolbar = null!;
    private bool _trayExpanded;
    private MaterialButton _trayImagesBtn = null!;
    private MaterialButton[] _trayPluginActionButtons = [];
    private View _trayPluginRow = null!;
    private MaterialButton _traySlashBtn = null!;
    private IMenuItem? _unarchiveMenuItem;
    private View _unknownBanner = null!;
    private MaterialButton _unknownCheckBtn = null!;
    private MaterialButton _unknownResendBtn = null!;
    private ChatViewModel _vm = null!;

    /// <summary>UI-S6：是否以远程主机会话运行（MainActivity 右栏据此判断能否复用现有实例）。</summary>
    public bool IsRemote { get; private set; }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.fragment_chat, container, false)!;
        _bridge = DshMobileApplication.Current.Bridge;
        IsRemote = Arguments?.GetBoolean(ChatActivity.ExtraIsRemote, false) ?? false;
        _embeddedInPane = Arguments?.GetBoolean(ChatActivity.ExtraEmbeddedInPane, false) ?? false;
        _vm = IsRemote ? _bridge.Agent.RemoteChat ?? _bridge.Agent.Chat : _bridge.Agent.Chat;
        _requestedSessionId = Arguments?.GetString(ChatActivity.ExtraSessionId);
        _pendingFocusEventId = Arguments?.GetString(ChatActivity.ExtraFocusEventId);

        _toolbar = view.FindViewById<MaterialToolbar>(ResourceConstant.Id.chat_toolbar)!;
        _toolbar.NavigationClick += (_, _) =>
        {
            // 嵌入宽屏右栏时绝不调用 Activity.Finish()，否则会把整个 MainActivity 关掉。
            if (!_embeddedInPane) Activity?.Finish();
        };
        if (_embeddedInPane) _toolbar.NavigationIcon = null;
        _cancelMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.chat_menu_cancel);
        _cancelMenuItem?.SetVisible(false);
        _inboxMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.chat_menu_inbox);
        _inboxMenuItem?.SetVisible(false);
        _archiveMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.chat_menu_archive);
        _archiveMenuItem?.SetVisible(false);
        _unarchiveMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.chat_menu_unarchive);
        _unarchiveMenuItem?.SetVisible(false);
        _removeMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.chat_menu_remove);
        _removeMenuItem?.SetVisible(false);
        _toolbar.MenuItemClick += (_, e) => OnMenuClicked(e.Item?.ItemId ?? 0);
        _toolbar.Click += (_, _) => OnSessionHeaderClicked();

        _archivedBanner = view.FindViewById(ResourceConstant.Id.chat_archived_banner)!;
        _archivedUnarchiveBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_archived_unarchive_btn)!;
        _archivedUnarchiveBtn.Click += (_, _) => _ = UnarchiveCurrentSessionFlowAsync();

        _statusBanner = view.FindViewById(ResourceConstant.Id.chat_status_banner)!;
        _statusProgress = view.FindViewById<LinearProgressIndicator>(ResourceConstant.Id.chat_status_progress)!;
        _statusText = view.FindViewById<TextView>(ResourceConstant.Id.chat_status_text)!;
        _statusAction = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_status_action)!;
        _statusAction.Click += (_, _) => OnStatusActionClicked();

        _unknownBanner = view.FindViewById(ResourceConstant.Id.chat_unknown_send_banner)!;
        _unknownCheckBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_unknown_check_btn)!;
        _unknownResendBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_unknown_resend_btn)!;
        _unknownCheckBtn.Click += (_, _) => _ = RecoverLastSendAsync(false);
        _unknownResendBtn.Click += (_, _) => _ = RecoverLastSendAsync(true);

        _loadOlderBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_load_older_btn)!;
        _loadOlderBtn.Click += (_, _) => _ = LoadOlderHistoryAsync();

        _list = view.FindViewById<RecyclerView>(ResourceConstant.Id.chat_list)!;
        _layoutManager = new LinearLayoutManager(RequireContext()) { StackFromEnd = false };
        _list.SetLayoutManager(_layoutManager);
        _list.SetItemAnimator(null);
        // 审批 / 问答卡已迁入固定 RequestSlot，时间线适配器只负责会话行。
        _adapter = new ChatTimelineAdapter
            (
             _mdCache,
             action => Activity?.RunOnUiThread(action),
             OpenWorkspaceFile,
             OpenPluginPanelFromEntry
            );
        _list.SetAdapter(_adapter);
        _list.AddOnScrollListener(new ChatScrollListener(this));

        _requestSlot = new ChatRequestSlotController
            (
             view.FindViewById(ResourceConstant.Id.chat_request_slot)!,
             (eventId, decision) => _ = _vm.AnswerApprovalAsync(eventId, decision),
             eventId => _ = _vm.UndoApprovalAsync(eventId),
             (eventId, batch) => _ = _vm.AnswerQuestionAsync(eventId, batch),
             eventId => _ = _vm.CancelQuestionAsync(eventId)
            );

        _empty = view.FindViewById(ResourceConstant.Id.chat_empty)!;
        _empty.FindViewById<ImageView>(ResourceConstant.Id.empty_icon)!.SetImageResource
            (ResourceConstant.Drawable.ic_chat);
        _empty.FindViewById<TextView>(ResourceConstant.Id.empty_text)!.SetText
            (
             _embeddedInPane
                 ? ResourceConstant.String.chat_pane_empty_hint
                 : ResourceConstant.String.chat_empty_subtitle
            );

        _jumpBottomBar = view.FindViewById(ResourceConstant.Id.chat_jump_bottom_bar)!;
        _jumpBottomBar.Click += (_, _) => ScrollToBottomAndFollow();

        _slashPanel = view.FindViewById(ResourceConstant.Id.chat_slash_panel)!;
        _slashList = _slashPanel.FindViewById<RecyclerView>(ResourceConstant.Id.chat_slash_list)!;
        _slashEmpty = _slashPanel.FindViewById(ResourceConstant.Id.chat_slash_empty)!;
        _slashList.SetLayoutManager(new LinearLayoutManager(RequireContext()));
        _slashAdapter = new SlashCommandAdapter(OnSlashChipClicked);
        _slashList.SetAdapter(_slashAdapter);
        _slashPanel.FindViewById(ResourceConstant.Id.chat_slash_close_btn)!.Click += (_, _) =>
        {
            _slashExpanded = false;
            _slashAutoFromInput = false;
            RenderSlashBar(_vm.State);
        };

        _attachmentsBar = view.FindViewById(ResourceConstant.Id.chat_attachments_bar)!;
        _attachmentsList = view.FindViewById<LinearLayout>(ResourceConstant.Id.chat_attachments_list)!;

        _input = view.FindViewById<EditText>(ResourceConstant.Id.chat_input)!;
        if (savedInstanceState?.GetString(DraftInputKey) is { } restoredDraft) _input.Text = restoredDraft;
        _slashExpanded = savedInstanceState?.GetBoolean(SlashExpandedKey, false) ?? false;
        _input.TextChanged += (_, e) => OnInputTextChanged(e.Text?.ToString());
        // 软键盘 Enter 由 multiLine + flagNoEnterAction 保持换行；物理键盘 Enter 在 KeyPress 中发送。
        _input.KeyPress += OnInputKeyPress;

        _modelPill = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_model_pill)!;
        _sendBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_send_btn)!;
        _plusBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_plus_btn)!;
        _trayImagesBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_composer_tray_images)!;
        _traySlashBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_composer_tray_slash)!;
        _composerControls = view.FindViewById(ResourceConstant.Id.chat_composer_controls)!;
        _composerTray = view.FindViewById(ResourceConstant.Id.chat_composer_tray)!;

        _modelPill.Click += (_, _) => OpenModelPicker();
        _plusBtn.Click += (_, _) => ToggleComposerTray();
        _trayImagesBtn.Click += (_, _) =>
        {
            CollapseComposerTray();
            OpenImagePicker();
        };
        _traySlashBtn.Click += (_, _) =>
        {
            CollapseComposerTray();
            ShowSlashBar();
        };
        _sendBtn.Click += (_, _) => _ = SendOrCancelAsync();

        // 横屏弹出软键盘时收起内嵌控制行与 Tray、压缩输入区为单行，配合 flagNoExtractUi 保住输入框完整可见。
        var composerInner = view.FindViewById(ResourceConstant.Id.chat_composer_inner)!;
        var dp = Resources.DisplayMetrics!.Density;
        var normalComposerPadH = composerInner.PaddingLeft;
        var normalComposerPadT = composerInner.PaddingTop;
        var normalComposerPadB = composerInner.PaddingBottom;
        var normalInputPadH = _input.PaddingLeft;
        var normalInputPadT = _input.PaddingTop;
        var normalInputPadB = _input.PaddingBottom;
        var normalInputMinH = _input.MinimumHeight;
        ViewCompat.SetOnApplyWindowInsetsListener
            (
             view, new Edges.Listener
                 ((_, insets) =>
                  {
                      var isLandscape = Resources.Configuration?.Orientation == Orientation.Landscape;
                      var imeVisible = insets.IsVisible(WindowInsetsCompat.Type.Ime());
                      var compact = isLandscape && imeVisible;
                      _composerControls.Visibility = compact ? ViewStates.Gone : ViewStates.Visible;
                      _composerTray.Visibility = compact || !_trayExpanded ? ViewStates.Gone : ViewStates.Visible;
                      _input.SetMaxLines(compact ? 1 : 5);
                      _input.SetMinHeight(compact ? 0 : normalInputMinH);
                      if (compact)
                      {
                          var p2 = (int)Math.Round(2f * dp);
                          var p4 = (int)Math.Round(4f * dp);
                          composerInner.SetPadding(normalComposerPadH, p2, normalComposerPadH, p2);
                          _input.SetPadding(normalInputPadH, p4, normalInputPadH, p4);
                      }
                      else
                      {
                          composerInner.SetPadding
                              (normalComposerPadH, normalComposerPadT, normalComposerPadH, normalComposerPadB);
                          _input.SetPadding(normalInputPadH, normalInputPadT, normalInputPadH, normalInputPadB);
                      }

                      // IME 收起后部分 ROM 会残留底部白边：400ms 后再兜底刷新一次 inset。
                      if (_lastImeVisible != imeVisible)
                      {
                          _lastImeVisible = imeVisible;
                          view.PostDelayed(() => ViewCompat.RequestApplyInsets(view), 400);
                      }

                      return insets;
                  }
                 )
            );

        var requestSlotRoot = view.FindViewById(ResourceConstant.Id.chat_request_slot)!;
        // 宽屏保持阅读流与停靠输入区居中限宽，同时保留全宽贴顶顶栏与全宽底栏顶线。
        Edges.ClampMaxWidthByMarginTo
            (
             ResourceConstant.Dimension.dshm_chat_max_width,
             _list,
             _attachmentsBar,
             requestSlotRoot,
             composerInner,
             _unknownBanner,
             _slashPanel
            );

        RenderAttachments();
        return view;
    }

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);

        // ADR-0046：静态插件槽只做索引绑定；所有胶囊 / 动作按钮均来自 fragment_chat.xml，绝不动态创建。
        _pluginPillsBar = view.FindViewById(ResourceConstant.Id.chat_plugin_pills_bar)!;
        _pluginPillViews =
        [
            view.FindViewById<Chip>(ResourceConstant.Id.chat_plugin_pill_0)!,
            view.FindViewById<Chip>(ResourceConstant.Id.chat_plugin_pill_1)!,
            view.FindViewById<Chip>(ResourceConstant.Id.chat_plugin_pill_2)!
        ];
        _pluginPillMore = view.FindViewById<Chip>(ResourceConstant.Id.chat_plugin_pill_more)!;
        _trayPluginRow = view.FindViewById(ResourceConstant.Id.chat_tray_plugin_row)!;
        _trayPluginActionButtons =
        [
            view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_tray_plugin_action_0)!,
            view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_tray_plugin_action_1)!,
            view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_tray_plugin_action_2)!,
            view.FindViewById<MaterialButton>(ResourceConstant.Id.chat_tray_plugin_action_3)!
        ];
        for (var pillIndex = 0; pillIndex < _pluginPillViews.Length; pillIndex++)
        {
            var capturedPillIndex = pillIndex;
            _pluginPillViews[pillIndex].Click += (_, _) => OpenPluginPanelFromPill
                (_boundPluginPills[capturedPillIndex]);
        }

        _pluginPillMore.Click += (_, _) => ShowPluginPanelPicker(_bridge.Agent.ChatPluginSlots.Snapshot);
        for (var actionIndex = 0; actionIndex < _trayPluginActionButtons.Length; actionIndex++)
        {
            var capturedActionIndex = actionIndex;
            _trayPluginActionButtons[actionIndex].Click += (_, _) => OnTrayPluginActionClicked(capturedActionIndex);
        }

        // 首帧即按当前快照收敛插件槽；开关关闭或远程会话时保持 XML 默认隐藏，不改变既有可见性。
        RenderChatPluginSlots(_bridge.Agent.ChatPluginSlots.Snapshot);

        // 系统返回键优先收起斜杠面板 / 快捷 Tray，而不是直接退出对话页；
        // 注册在 ViewLifecycleOwner 上，视图销毁时自动移除，避免持有已释放的视图。
        _panelBackCallback = new PanelBackCallback(this);
        RequireActivity().OnBackPressedDispatcher.AddCallback(ViewLifecycleOwner, _panelBackCallback);
        SyncPanelBackCallback();
    }

    /// <summary>
    ///     仅在斜杠面板实际可见或快捷 Tray 展开时启用返回键拦截；收起后立即禁用，
    ///     同时排除已隐藏的 Fragment，避免吞掉其他标签页的系统返回与预测性返回手势。
    /// </summary>
    private void SyncPanelBackCallback()
    {
        if (_panelBackCallback is not null)
        {
            var slashVisible = _slashExpanded && _slashPanel is { Visibility: ViewStates.Visible };
            _panelBackCallback.Enabled = !IsHidden && (slashVisible || _trayExpanded);
        }
    }

    public override void OnHiddenChanged(bool hidden)
    {
        base.OnHiddenChanged(hidden);
        SyncPanelBackCallback();
    }

    public override void OnStart()
    {
        base.OnStart();
        if (_openedCredentials)
        {
            _openedCredentials = false;
            _onboardingPrompted = false;
            _ = _vm.RefreshCredentialReadinessAsync();
        }

        _vm.StateChanged += OnVmStateChanged;
        _bridge.Changed += OnBridgeChanged;
        _bridge.Agent.Inbox.StateChanged += OnInboxStateChanged;
        if (!IsRemote)
        {
            _bridge.Agent.ChatPluginSlots.StateChanged += OnChatPluginSlotsStateChanged;
            RenderChatPluginSlots(_bridge.Agent.ChatPluginSlots.Snapshot);
        }

        _vm.SetUiVisible(true);
        RenderState(_vm.State);

        var sessionMismatch = !string.IsNullOrWhiteSpace(_requestedSessionId) &&
                              !string.Equals
                                  (_vm.State.ActiveSession.SessionId, _requestedSessionId, StringComparison.Ordinal);
        var shouldLoadCache = !IsRemote && !_cacheLoadInitiated;
        var shouldConnect = !_connectInitiated || sessionMismatch ||
                            (!_vm.State.IsConnected && !_vm.State.IsReconciling && IsEndpointReady());
        if (shouldLoadCache) _cacheLoadInitiated = true;
        if (shouldConnect) _connectInitiated = true;
        if (shouldLoadCache || shouldConnect) _ = StartupAttachSequenceAsync(shouldLoadCache, shouldConnect);
    }

    private bool IsEndpointReady()
    {
        return IsRemote ? _bridge.Agent.IsRemoteEndpointReady : _bridge.Runtime.Host?.State == DshHostState.Ready;
    }

    public override void OnResume()
    {
        base.OnResume();
        if (!IsRemote)
            // 仅本地宿主：远程 SSH 会话有独立栈，不展示本地插件槽。刷新受服务内开关与冷却约束。
            _ = _bridge.Agent.RefreshChatPluginSlotsAsync(false);
    }

    public override void OnStop()
    {
        _vm.SetUiVisible(false);
        _vm.StateChanged -= OnVmStateChanged;
        _bridge.Changed -= OnBridgeChanged;
        _bridge.Agent.Inbox.StateChanged -= OnInboxStateChanged;
        if (!IsRemote) _bridge.Agent.ChatPluginSlots.StateChanged -= OnChatPluginSlotsStateChanged;
        _ = _vm.FlushPendingHoldsAsync();
        base.OnStop();
    }

    public override void OnDestroyView()
    {
        // 防止后台 StateChanged 回写已销毁视图：置空插件槽引用，并释放对快照对象的引用。
        _pluginPillsBar = null!;
        _pluginPillViews = [];
        _pluginPillMore = null!;
        _trayPluginRow = null!;
        _trayPluginActionButtons = [];
        Array.Clear(_boundPluginPills);
        Array.Clear(_boundTrayPluginActions);
        base.OnDestroyView();
    }

    public override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        if (!string.IsNullOrEmpty(_input.Text)) outState.PutString(DraftInputKey, _input.Text);
        outState.PutBoolean(SlashExpandedKey, _slashExpanded);
    }

    [Obsolete("Uses Fragment activity result for image picker parity")]
    public override void OnActivityResult(int requestCode, int resultCode, Intent? data)
    {
#pragma warning disable CS0618
        base.OnActivityResult(requestCode, resultCode, data);
#pragma warning restore CS0618
        if (requestCode != RequestImagePick || resultCode != (int)Result.Ok || data is null) return;
        var uris = new List<Uri>();
        if (data.ClipData is { ItemCount: > 0 } clip)
        {
            for (var i = 0; i < clip.ItemCount; i++)
                if (clip.GetItemAt(i)?.Uri is { } u)
                    uris.Add(u);
        }
        else if (data.Data is { } single)
        {
            uris.Add(single);
        }

        if (uris.Count > 0) _ = LoadPickedImagesAsync(uris);
    }

    /// <summary>从跨会话收件箱或系统通知切入指定会话并定位交互卡片（N-06-03 / N-06-04）。</summary>
    public void NavigateToSession(string? sessionId, string? focusEventId)
    {
        _pendingFocusEventId = string.IsNullOrWhiteSpace(focusEventId) ? null : focusEventId;
        if (!string.IsNullOrWhiteSpace(sessionId) &&
            !string.Equals(sessionId, _vm.State.ActiveSession.SessionId, StringComparison.Ordinal))
        {
            _requestedSessionId = sessionId;
            _connectInitiated = true;
            _ = StartupAttachSequenceAsync(!IsRemote, IsEndpointReady());
            return;
        }

        if (View is not null) RenderState(_vm.State);
    }

    /// <summary>
    ///     UI-S5：聊天工具卡的文件胶囊不再通过 <c>ClearTop</c> 跳回 <see cref="MainActivity" />（那会摧毁
    ///     <see cref="ChatActivity" /> 返回栈与对话滚动位置）。Diff 直接打开独立全屏审查页，普通文件直接打开
    ///     全屏编辑器；两者都在目标页内复用工作区安全路径校验（含 .dsh/ 保护）。系统返回即回到对话原位。
    /// </summary>
    private void OpenWorkspaceFile(string relativePath, bool openGitDiff)
    {
        StartActivity
            (
             openGitDiff
                 ? DiffReviewActivity.CreateWorkspaceIntent(RequireContext(), relativePath)
                 : WorkspaceEditorActivity.CreateIntent(RequireContext(), relativePath, false)
            );
    }

    private void OnVmStateChanged(ChatUiState state)
    {
        ScheduleRender();
    }

    private void OnInboxStateChanged(InboxUiState state)
    {
        // 跨会话收件箱状态可能来自后台线程，统一切回 UI 线程更新顶栏入口。
        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is not null) RenderInboxEntry(state);
             }
            );
    }

    private void RenderInboxEntry()
    {
        RenderInboxEntry(_bridge.Agent.Inbox.State);
    }

    private void RenderInboxEntry(InboxUiState inbox)
    {
        if (_inboxMenuItem is null) return;

        var total = inbox.TotalCount;
        _inboxMenuItem.SetVisible(total > 0);
        _inboxMenuItem.SetTitle
            (
             total > 0
                 ? Rows.Fmt(RequireContext(), ResourceConstant.String.chat_menu_inbox_fmt, total)
                 : GetString(ResourceConstant.String.chat_menu_inbox)
            );
    }

    /// <summary>
    ///     后台快照变化回调：先切回主线程并确认视图存活，再收敛插件槽；
    ///     仅当打开 / 关闭状态或快照内容可能改变富卡片时重绘时间线，避免纯计数刷新反复投影。
    /// </summary>
    private void OnChatPluginSlotsStateChanged()
    {
        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is null) return;

                 var snapshot = _bridge.Agent.ChatPluginSlots.Snapshot;
                 var revisionChanged = snapshot.Revision != _pluginSlotsRenderedRevision;
                 var wasEnabled = _pluginSlotsRenderedEnabled;
                 RenderChatPluginSlots(snapshot);

                 // 从开切到关时必须重绘一次，把已渲染的富卡片回退为原工具行；开启态内更新同理。
                 if (revisionChanged && (snapshot.Enabled || wasEnabled)) ScheduleRender();
             }
            );
    }

    /// <summary>
    ///     按不可变快照绑定顶栏状态胶囊与输入区快捷动作；开关关闭、远程会话或快照禁用时保持整条隐藏，
    ///     与改动前默认可见性完全一致。所有控件均来自 <c>fragment_chat.xml</c> 的静态槽位。
    /// </summary>
    private void RenderChatPluginSlots(ChatPluginSlotsSnapshot snapshot)
    {
        var context = Context;
        if (context is null) return;

        var enabled = !IsRemote
                   && snapshot.Enabled
                   && UiPrefs.ChatPluginSlotsEnabled(context);
        _pluginSlotsRenderedRevision = snapshot.Revision;
        _pluginSlotsRenderedEnabled = enabled;

        if (!enabled)
        {
            _pluginPillsBar.Visibility = ViewStates.Gone;
            _trayPluginRow.Visibility = ViewStates.Gone;
            ClearPluginSlotContents();
            UpdateComposerPlusVisibility(_vm.State);
            return;
        }

        RenderPluginPills(snapshot, context);
        RenderPluginTrayActions(snapshot);
        UpdateComposerPlusVisibility(_vm.State);
    }

    /// <summary>隐藏并清空全部静态槽位，同时释放对旧快照项的引用，防止复用残留。</summary>
    private void ClearPluginSlotContents()
    {
        for (var index = 0; index < _pluginPillViews.Length; index++)
        {
            _pluginPillViews[index].Visibility = ViewStates.Gone;
            _pluginPillViews[index].Text = string.Empty;
            _pluginPillViews[index].Alpha = 1f;
            _boundPluginPills[index] = null;
        }

        _pluginPillMore.Visibility = ViewStates.Gone;
        _pluginPillMore.Text = string.Empty;
        _pluginPillMore.ContentDescription = string.Empty;

        for (var index = 0; index < _trayPluginActionButtons.Length; index++)
        {
            _trayPluginActionButtons[index].Visibility = ViewStates.Gone;
            _trayPluginActionButtons[index].Text = string.Empty;
            _boundTrayPluginActions[index] = null;
        }
    }

    private void RenderPluginPills(ChatPluginSlotsSnapshot snapshot, Context context)
    {
        var pillCount = Math.Min(snapshot.Pills.Count, _pluginPillViews.Length);
        for (var index = 0; index < _pluginPillViews.Length; index++)
        {
            var pillView = _pluginPillViews[index];
            if (index < pillCount)
            {
                var pill = snapshot.Pills[index];
                _boundPluginPills[index] = pill;
                pillView.Visibility = ViewStates.Visible;
                pillView.Text = string.IsNullOrWhiteSpace(pill.ValueText)
                                    ? pill.Label
                                    : $"{pill.Label} · {pill.ValueText}";
                // 陈旧值用同色而非红色强调，避免把“未刷新”误读成错误；透明度只做轻微降噪。
                pillView.Alpha = pill.IsStale ? 0.68f : 1.0f;
                ApplyPluginPillTone(pillView, pill.Tone);
            }
            else
            {
                _boundPluginPills[index] = null;
                pillView.Visibility = ViewStates.Gone;
                pillView.Text = string.Empty;
                pillView.Alpha = 1f;
            }
        }

        _pluginPillsBar.Visibility = snapshot.Pills.Count > 0 ? ViewStates.Visible : ViewStates.Gone;

        if (snapshot.OverflowPillCount > 0)
        {
            _pluginPillMore.Visibility = ViewStates.Visible;
            _pluginPillMore.Text = context.GetString
                (
                 ResourceConstant.String.chat_plugin_pills_overflow_fmt,
                 snapshot.OverflowPillCount
                );
            _pluginPillMore.ContentDescription = context.GetString
                (
                 ResourceConstant.String.chat_plugin_pills_overflow_desc_fmt,
                 snapshot.OverflowPillCount
                );
        }
        else
        {
            _pluginPillMore.Visibility = ViewStates.Gone;
            _pluginPillMore.Text = string.Empty;
            _pluginPillMore.ContentDescription = string.Empty;
        }
    }

    /// <summary>按受控 tone 白名单映射到 Material 3 语义容器色，未知值一律回落中性色。</summary>
    private static void ApplyPluginPillTone(Chip pillView, string? tone)
    {
        var (backgroundAttr, foregroundAttr) = tone?.Trim().ToLowerInvariant() switch
                                               {
                                                   "warn" => (ResourceConstant.Attribute.colorTertiaryContainer,
                                                              ResourceConstant.Attribute.colorOnTertiaryContainer),
                                                   "danger" => (ResourceConstant.Attribute.colorErrorContainer,
                                                                ResourceConstant.Attribute.colorOnErrorContainer),
                                                   "success" => (ResourceConstant.Attribute.colorSecondaryContainer,
                                                                 ResourceConstant.Attribute.colorOnSecondaryContainer),
                                                   "info" => (ResourceConstant.Attribute.colorPrimaryContainer,
                                                              ResourceConstant.Attribute.colorOnPrimaryContainer),
                                                   _ => (ResourceConstant.Attribute.colorSurfaceContainerHigh,
                                                         ResourceConstant.Attribute.colorOnSurfaceVariant)
                                               };

        pillView.ChipBackgroundColor = ColorStateList.ValueOf(new Color(Rows.Color(pillView, backgroundAttr)));
        pillView.SetTextColor(new Color(Rows.Color(pillView, foregroundAttr)));
    }

    private void RenderPluginTrayActions(ChatPluginSlotsSnapshot snapshot)
    {
        var actionCount = Math.Min(snapshot.ComposerActions.Count, _trayPluginActionButtons.Length);
        for (var index = 0; index < _trayPluginActionButtons.Length; index++)
        {
            var actionButton = _trayPluginActionButtons[index];
            if (index < actionCount)
            {
                var action = snapshot.ComposerActions[index];
                _boundTrayPluginActions[index] = action;
                actionButton.Text = action.Label;
                actionButton.Visibility = ViewStates.Visible;
            }
            else
            {
                _boundTrayPluginActions[index] = null;
                actionButton.Text = string.Empty;
                actionButton.Visibility = ViewStates.Gone;
            }
        }

        _trayPluginRow.Visibility = snapshot.ComposerActions.Count > 0
                                        ? ViewStates.Visible
                                        : ViewStates.Gone;
    }

    /// <summary>当前是否存在可展示的第三方插件托盘动作（远程会话与开关关闭时一律视为没有）。</summary>
    private bool HasVisiblePluginTrayActions()
    {
        if (IsRemote || View is null) return false;

        var context = Context;
        if (context is null || !UiPrefs.ChatPluginSlotsEnabled(context)) return false;

        var snapshot = _bridge.Agent.ChatPluginSlots.Snapshot;
        return snapshot.Enabled && snapshot.ComposerActions.Count > 0;
    }

    /// <summary>
    ///     同步输入区「+」按钮的可见性：原生能力（图片 / 斜杠）或第三方插件托盘动作任一可用时显示；
    ///     全部不可用时收起已展开的托盘，避免留下一个打不开任何内容的入口。
    /// </summary>
    private void UpdateComposerPlusVisibility(ChatUiState state)
    {
        var hasNativeCapabilities = state.Capabilities.PromptImages || state.Capabilities.SlashCommands;
        var hasPluginActions = HasVisiblePluginTrayActions();

        _trayImagesBtn.Visibility = state.Capabilities.PromptImages ? ViewStates.Visible : ViewStates.Gone;
        _traySlashBtn.Visibility = state.Capabilities.SlashCommands ? ViewStates.Visible : ViewStates.Gone;
        _plusBtn.Visibility = hasNativeCapabilities || hasPluginActions
                                  ? ViewStates.Visible
                                  : ViewStates.Gone;

        if (!hasNativeCapabilities && !hasPluginActions && _trayExpanded) CollapseComposerTray();
    }

    private void OpenPluginPanelFromPill(ChatPluginPillItem? pill)
    {
        if (pill is null || string.IsNullOrWhiteSpace(pill.PackageName)) return;

        StartActivity
            (
             PluginSduiActivity.CreateIntent
                 (
                  RequireContext(),
                  pill.PackageName,
                  pill.PluginVersion,
                  pill.TabId
                 )
            );
    }

    /// <summary>从工具组插件面板入口直接打开对应插件的原生面板。</summary>
    private void OpenPluginPanelFromEntry(ChatPluginPanelEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.PackageName)) return;

        StartActivity
            (
             PluginSduiActivity.CreateIntent
                 (
                  RequireContext(),
                  entry.PackageName,
                  entry.PluginVersion,
                  entry.TabId
                 )
            );
    }

    private void OnTrayPluginActionClicked(int index)
    {
        if (index < 0 || index >= _boundTrayPluginActions.Length
                      || _boundTrayPluginActions[index] is not { } action)
            return;

        if (string.Equals(action.Kind, SduiChatComposerActionKinds.OpenPanel, StringComparison.Ordinal))
        {
            CollapseComposerTray();
            if (string.IsNullOrWhiteSpace(action.PackageName)) return;

            StartActivity
                (
                 PluginSduiActivity.CreateIntent
                     (
                      RequireContext(),
                      action.PackageName,
                      action.PluginVersion,
                      action.TabId
                     )
                );
            return;
        }

        if (string.Equals(action.Kind, SduiChatComposerActionKinds.SlashCommand, StringComparison.Ordinal))
        {
            CollapseComposerTray();
            var commandText = action.Command?.Trim();
            if (string.IsNullOrWhiteSpace(commandText)) return;

            // 只填入输入框并聚焦，绝不自动发送：第三方清单不得借快捷动作直接触发指令。
            _input.Text = commandText;
            _input.RequestFocus();
            _input.SetSelection(_input.Text?.Length ?? 0);
        }
    }

    /// <summary>
    ///     溢出胶囊入口：优先消费快照中的 <see cref="ChatPluginSlotsSnapshot.PanelEntries" />（含被截断的第 4+ 个插件），
    ///     为空时回退到可见胶囊与快捷托盘动作；仅按 (包名, 版本) 去重，使用系统列表直达对应面板，
    ///     不读取额外插件字段、不动态创建控件。
    /// </summary>
    private void ShowPluginPanelPicker(ChatPluginSlotsSnapshot snapshot)
    {
        var seenEntries = new HashSet<string>(StringComparer.Ordinal);
        var panelEntries = new List<(string Label, string PackageName, string? PluginVersion, string? TabId)>();

        void Collect(string? label, string packageName, string? pluginVersion, string? tabId)
        {
            if (string.IsNullOrWhiteSpace(packageName)) return;

            var dedupeKey = packageName + "\u001f" + (pluginVersion ?? string.Empty);
            if (!seenEntries.Add(dedupeKey)) return;

            var displayLabel = string.IsNullOrWhiteSpace(label) ? packageName : label.Trim();
            panelEntries.Add((displayLabel, packageName, pluginVersion, tabId));
        }

        if (snapshot.PanelEntries is { Count: > 0 } snapshotEntries)
        {
            foreach (var entry in snapshotEntries)
                Collect(entry.Label, entry.PackageName, entry.PluginVersion, entry.TabId);
        }
        else
        {
            // 兼容旧快照（PanelEntries 为 null 或空）：从可见胶囊与快捷托盘动作临时聚合。
            foreach (var pill in snapshot.Pills)
            {
                var label = string.IsNullOrWhiteSpace(pill.ValueText)
                                ? pill.Label
                                : $"{pill.Label} · {pill.ValueText}";
                Collect(label, pill.PackageName, pill.PluginVersion, pill.TabId);
            }

            foreach (var action in snapshot.ComposerActions)
                Collect(action.Label, action.PackageName, action.PluginVersion, action.TabId);
        }

        if (panelEntries.Count == 0) return;

        var labels = new string[panelEntries.Count];
        for (var index = 0; index < panelEntries.Count; index++) labels[index] = panelEntries[index].Label;

        var context = RequireContext();
        new MaterialAlertDialogBuilder(context)
           .SetTitle(ResourceConstant.String.chat_plugin_more_title)!
           .SetItems
                (
                 labels, (_, args) =>
                 {
                     if (args.Which < 0 || args.Which >= panelEntries.Count) return;

                     var entry = panelEntries[args.Which];
                     StartActivity
                         (
                          PluginSduiActivity.CreateIntent
                              (
                               context,
                               entry.PackageName,
                               entry.PluginVersion,
                               entry.TabId
                              )
                         );
                 }
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private void ShowInbox()
    {
        var manager = ParentFragmentManager;
        if (manager.FindFragmentByTag(InboxBottomSheet.SheetTag) is null)
            new InboxBottomSheet().Show(manager, InboxBottomSheet.SheetTag);
    }

    private void OnBridgeChanged(object? sender, EventArgs e)
    {
        if (IsEndpointReady() && !_vm.State.IsConnected && !_vm.State.IsReconciling) _ = EnsureConnectedAsync();
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) == 0)
            Activity?.RunOnUiThread
                (() =>
                 {
                     Volatile.Write(ref _renderPosted, 0);
                     if (View is not null) RenderState(_vm.State);
                 }
                );
    }

    private void RenderState(ChatUiState s)
    {
        var ctx = RequireContext();
        var untitledPrefix = GetString(ResourceConstant.String.chats_untitled_prefix);
        _toolbar.Title = string.IsNullOrWhiteSpace(s.SessionTitle)
                             ? GetString(ResourceConstant.String.chat_session_default_title)
                             : ChatDisplayFormatter.FormatShortSessionTitle
                                 (s.ActiveSession.SessionId, s.SessionTitle, untitledPrefix);

        var workspaceName = ResolveWorkspaceName(ctx);
        _toolbar.Subtitle = IsRemote && _bridge.Agent.RemoteHostLabel is { Length: > 0 } remoteLabel
                                ? Rows.Fmt(ctx, ResourceConstant.String.remote_chat_title_fmt, remoteLabel)
                                : Rows.Fmt(ctx, ResourceConstant.String.chat_session_subtitle_local_fmt, workspaceName);

        _modelPill.Text = ChatDisplayFormatter.FormatCompactModelBadge
            (
             s.ModelLabel,
             s.CurrentModel,
             GetString(ResourceConstant.String.chat_model_pill_fallback)
            );
        _modelPill.Enabled = s.IsConnected;

        RenderStatusBanner(ctx, s);
        RenderUnknownSendBanner(s);

        var canLoadOlder = s.IsConnected && s.Capabilities.HistoryReplay && s.Transcript.IsPartialHistory &&
                           s.Transcript.EarliestSeq is > 0;
        _loadOlderBtn.Visibility = canLoadOlder ? ViewStates.Visible : ViewStates.Gone;
        _loadOlderBtn.Enabled = !s.IsLoadingOlderHistory;
        _loadOlderBtn.SetText
            (
             s.IsLoadingOlderHistory
                 ? ResourceConstant.String.chat_loading_older
                 : ResourceConstant.String.chat_load_older
            );

        if (s.IsConnected && s.NeedsCredentialOnboarding && s.Capabilities.ManageCredentials && !_onboardingPrompted)
        {
            _onboardingPrompted = true;
            ShowCredentialOnboardingDialog();
        }

        // 工具分组、Turn Footer 与流式 Live 行由投影器生成；审批 / 问答卡固定在 RequestSlot，不进入列表。
        // 第三方插件工具富卡片只在本地会话且对话页插件槽开关开启时参与投影；关闭时传 null，投影结果与改动前完全一致。
        Func<string, string?, ChatPluginToolCardData?>? tryRenderToolCard = null;
        Func<string, ChatPluginPanelEntry?>? tryResolveToolPlugin = null;
        if (!IsRemote && UiPrefs.ChatPluginSlotsEnabled(ctx))
        {
            tryRenderToolCard = _bridge.Agent.ChatPluginSlots.TryRenderToolCard;
            tryResolveToolPlugin = _bridge.Agent.ChatPluginSlots.TryResolvePluginForTool;
        }

        var items = ChatTimelineProjector.Project(s.Transcript, tryRenderToolCard, tryResolveToolPlugin);
        _adapter.Submit(items);
        // 内容高度变化后重新评估回底按钮，避免用户停留在上方时新消息到达却看不到入口。
        _list.Post(() => UpdateScrollToBottomVisibility(_list));
        _empty.Visibility = items.Count == 0 && s.PendingRequests.Count == 0 ? ViewStates.Visible : ViewStates.Gone;

        _requestSlot.Bind(s.PendingRequests, _pendingFocusEventId);
        if (_pendingFocusEventId is { } focusId && s.PendingRequests.Any(c => c.EventId == focusId))
            _pendingFocusEventId = null;
        RenderInboxEntry();

        if (_followBottom && items.Count > 0)
        {
            ScrollToLatestItem();
            _jumpBottomBar.Visibility = ViewStates.Gone;
        }

        var hasRealSession = !string.IsNullOrWhiteSpace(s.ActiveSession.SessionId)
                          && !string.Equals(s.ActiveSession.SessionId, "pending", StringComparison.Ordinal);
        var canArchive = !IsRemote && hasRealSession && s.IsConnected && s.Capabilities.ArchiveSessions;
        _archivedBanner.Visibility = hasRealSession && s.IsArchived ? ViewStates.Visible : ViewStates.Gone;
        _archivedUnarchiveBtn.Enabled = canArchive;
        _archiveMenuItem?.SetVisible(canArchive && !s.IsArchived);
        _unarchiveMenuItem?.SetVisible(canArchive && s.IsArchived);
        _removeMenuItem?.SetVisible(!IsRemote && hasRealSession);

        var isRunningTurn = s.Transcript.Phase is RunPhase.Starting or RunPhase.Streaming;
        _cancelMenuItem?.SetVisible(isRunningTurn && s.Capabilities.CancelSession);
        if (isRunningTurn && s.Capabilities.CancelSession)
        {
            _sendBtn.SetIconResource(ResourceConstant.Drawable.ic_stop);
            _sendBtn.ContentDescription = GetString(ResourceConstant.String.chat_stop_desc);
            _sendBtn.Enabled = true;
        }
        else
        {
            _sendBtn.SetIconResource(ResourceConstant.Drawable.ic_arrow_upward);
            _sendBtn.ContentDescription = GetString(ResourceConstant.String.chat_send_desc);
            _sendBtn.Enabled = s.CanSend;
        }

        // 「+」入口由原生能力与第三方插件托盘动作共同决定；全部不可用时自动收起托盘。
        UpdateComposerPlusVisibility(s);
        RenderSlashBar(s);
    }

    /// <summary>本地副标题使用真实工作区名（/root/projects → projects），不再固定写死“工作区”。</summary>
    private static string ResolveWorkspaceName(Context ctx)
    {
        var raw = ctx.GetString(ResourceConstant.String.chat_session_subtitle_default).Trim();
        var normalized = raw.TrimEnd('/');
        var slash = normalized.LastIndexOf('/');
        var name = slash >= 0 && slash + 1 < normalized.Length ? normalized[(slash + 1)..] : normalized;
        return string.IsNullOrWhiteSpace(name)
                   ? ctx.GetString(ResourceConstant.String.chat_session_subtitle_workspace_fallback)
                   : name;
    }

    private void RenderStatusBanner(Context ctx, ChatUiState s)
    {
        var hostPhase = IsRemote ? null : _bridge.HostPhase;
        var hostReady = IsEndpointReady();
        if (s.IsConnected && !s.IsReconciling && !s.Transcript.IsDetachedCache && !s.Transcript.IsPartialHistory &&
            s.FailureCode is null)
        {
            _statusBanner.Visibility = ViewStates.Gone;
            return;
        }

        _statusBanner.Visibility = ViewStates.Visible;
        _statusProgress.Visibility = s.IsReconciling ||
                                     hostPhase is not null and not DshHostPhase.Idle and not DshHostPhase.Ready
                                              and not DshHostPhase.Failed
                                         ? ViewStates.Visible
                                         : ViewStates.Gone;

        if (!hostReady && !s.IsConnected)
        {
            if (IsRemote)
            {
                _statusText.SetText(ResourceConstant.String.remote_chat_disconnected);
                _statusAction.Visibility = ViewStates.Gone;
                return;
            }

            _statusText.Text = hostPhase switch
                               {
                                   DshHostPhase.SandboxStarting => GetString
                                       (ResourceConstant.String.home_detail_phase_sandbox),
                                   DshHostPhase.DshStarting => GetString
                                       (ResourceConstant.String.home_detail_phase_dsh_spawned),
                                   DshHostPhase.DshTokenAvailable => GetString
                                       (ResourceConstant.String.home_detail_phase_token),
                                   DshHostPhase.ProtocolConnecting => GetString
                                       (ResourceConstant.String.home_detail_phase_protocol),
                                   DshHostPhase.Initializing => GetString
                                       (ResourceConstant.String.home_detail_phase_initializing),
                                   _ => s.Transcript.IsDetachedCache
                                            ? GetString(ResourceConstant.String.chat_status_cache_only)
                                            : Rows.Fmt
                                                (
                                                 ctx, ResourceConstant.String.chat_status_disconnected,
                                                 s.FailureCode ?? "STOPPED"
                                                )
                               };
            _statusAction.Visibility = _bridge.IsBusy ? ViewStates.Gone : ViewStates.Visible;
            _statusAction.SetText(ResourceConstant.String.chat_status_start_dsh);
            return;
        }

        if (s.IsReconciling)
        {
            _statusText.SetText(ResourceConstant.String.chat_status_reconciling);
            _statusAction.Visibility = ViewStates.Gone;
            return;
        }

        if (s.Transcript.IsPartialHistory || s.FailureCode is not null)
        {
            if (IsCredentialFailure(s.FailureCode))
            {
                _statusText.SetText(ResourceConstant.String.credentials_onboarding_title);
                _statusAction.Visibility = ViewStates.Visible;
                _statusAction.SetText(ResourceConstant.String.credentials_onboarding_action);
                return;
            }

            _statusText.Text = s.IsConnected
                                   ? Rows.Fmt
                                       (
                                        ctx, ResourceConstant.String.chat_status_partial_history,
                                        s.FailureCode ?? s.Transcript.FailureCode ?? "PARTIAL"
                                       )
                                   : Rows.Fmt
                                       (
                                        ctx, ResourceConstant.String.chat_status_disconnected,
                                        s.FailureCode ?? "DISCONNECTED"
                                       );
            _statusAction.Visibility = ViewStates.Visible;
            _statusAction.SetText(ResourceConstant.String.chat_status_retry_connect);
            return;
        }

        _statusBanner.Visibility = ViewStates.Gone;
    }

    private void RenderUnknownSendBanner(ChatUiState s)
    {
        if (s.LastSend is
            { Phase: OutboundSendPhase.UnknownOutcome or OutboundSendPhase.RequiresUserConfirmation } last)
        {
            _unknownBanner.Visibility = ViewStates.Visible;
            _unknownResendBtn.Visibility = last.Phase == OutboundSendPhase.RequiresUserConfirmation
                                               ? ViewStates.Visible
                                               : ViewStates.Gone;
        }
        else
        {
            _unknownBanner.Visibility = ViewStates.Gone;
        }
    }

    private void OnInputTextChanged(string? text)
    {
        var raw = text ?? string.Empty;
        var state = _vm.State;
        if (state.Capabilities.SlashCommands
         && state.SlashCommands.Count > 0
         && raw.StartsWith('/')
         && !raw.Contains('\n')
         && raw.Length <= 32
         && !raw.Contains(' '))
        {
            _slashFilterQuery = raw;
            _slashExpanded = true;
            _slashAutoFromInput = true;
            RenderSlashBar(state);
            return;
        }

        if (_slashAutoFromInput)
        {
            _slashAutoFromInput = false;
            _slashExpanded = false;
            _slashFilterQuery = string.Empty;
            RenderSlashBar(state);
        }
    }

    private void RenderSlashBar(ChatUiState s)
    {
        if (!s.Capabilities.SlashCommands || !_slashExpanded || s.SlashCommands.Count == 0)
        {
            _slashPanel.Visibility = ViewStates.Gone;
            SyncPanelBackCallback();
            return;
        }

        _slashPanel.Visibility = ViewStates.Visible;
        _slashAdapter.Submit(s.SlashCommands, _slashAutoFromInput ? _slashFilterQuery : string.Empty);

        var count = _slashAdapter.ItemCount;
        _slashList.Visibility = count > 0 ? ViewStates.Visible : ViewStates.Gone;
        _slashEmpty.Visibility = count == 0 ? ViewStates.Visible : ViewStates.Gone;

        if (_slashList.LayoutParameters is { } lp)
        {
            var desiredHeight = count > 4 ? Rows.Dp(RequireContext(), 210) : ViewGroup.LayoutParams.WrapContent;
            if (lp.Height != desiredHeight)
            {
                lp.Height = desiredHeight;
                _slashList.LayoutParameters = lp;
            }
        }

        SyncPanelBackCallback();
    }

    private void RenderAttachments()
    {
        if (_attachments.Count == 0)
        {
            _attachmentsBar.Visibility = ViewStates.Gone;
            return;
        }

        _attachmentsBar.Visibility = ViewStates.Visible;
        _attachmentsList.RemoveAllViews();
        var ctx = RequireContext();
        var inflater = LayoutInflater.From(ctx)!;
        var targetPx = Rows.Dp(ctx, 56f);
        for (var i = 0; i < _attachments.Count; i++)
        {
            var index = i;
            var img = _attachments[i];
            var name = string.IsNullOrWhiteSpace(img.Name)
                           ? Rows.Fmt(ctx, ResourceConstant.String.chat_attachment_default_name_fmt, index + 1)
                           : img.Name!;

            var item = inflater.Inflate(ResourceConstant.Layout.item_chat_attachment, _attachmentsList, false)!;
            var thumb = item.FindViewById<ImageView>(ResourceConstant.Id.chat_attachment_thumb)!;
            var fallback = item.FindViewById<LinearLayout>(ResourceConstant.Id.chat_attachment_fallback)!;
            var fallbackName = item.FindViewById<TextView>(ResourceConstant.Id.chat_attachment_fallback_name)!;
            var remove = item.FindViewById<MaterialButton>(ResourceConstant.Id.chat_attachment_remove)!;

            var bitmap = TryDecodeAttachmentThumbnail(img.Base64Data, targetPx);
            if (bitmap is not null)
            {
                thumb.SetImageBitmap(bitmap);
                thumb.Visibility = ViewStates.Visible;
                fallback.Visibility = ViewStates.Gone;
            }
            else
            {
                thumb.Visibility = ViewStates.Gone;
                fallback.Visibility = ViewStates.Visible;
                fallbackName.Text = name;
            }

            remove.ContentDescription = Rows.Fmt(ctx, ResourceConstant.String.chat_attachment_remove_fmt, name);
            remove.Click += (_, _) =>
            {
                if (index < _attachments.Count)
                {
                    _attachments.RemoveAt(index);
                    RenderAttachments();
                }
            };
            _attachmentsList.AddView(item);
        }
    }

    /// <summary>按目标缩略图尺寸做 2 的幂采样解码，避免 5 MiB 大图以原图位图占用内存。</summary>
    private static Bitmap? TryDecodeAttachmentThumbnail(string? base64, int targetPx)
    {
        if (string.IsNullOrWhiteSpace(base64) || targetPx <= 0) return null;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }

        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, bounds);
        if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0) return null;

        var sampleSize = 1;
        var maxEdge = targetPx * 2;
        while (bounds.OutWidth / sampleSize > maxEdge || bounds.OutHeight / sampleSize > maxEdge) sampleSize *= 2;

        var options = new BitmapFactory.Options
        {
            InSampleSize = sampleSize,
            InPreferredConfig = Bitmap.Config.Argb8888
        };
        return BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, options);
    }

    private void ShowSlashBar()
    {
        _slashAutoFromInput = false;
        _slashFilterQuery = string.Empty;
        _slashExpanded = true;
        RenderSlashBar(_vm.State);
    }

    /// <summary>展开 / 收起输入胶囊上方的快捷 Tray，并让 + 图标旋转 45° 变为 ×。</summary>
    private void ToggleComposerTray()
    {
        SetComposerTrayExpanded(!_trayExpanded);
    }

    private void CollapseComposerTray()
    {
        if (_trayExpanded) SetComposerTrayExpanded(false);
    }

    private void SetComposerTrayExpanded(bool expanded)
    {
        _trayExpanded = expanded;
        if (expanded)
        {
            // Tray 与斜杠面板互斥：同一张 Composer 卡片上方只允许一个浮层，避免两层叠压。
            if (_slashExpanded)
            {
                _slashExpanded = false;
                _slashAutoFromInput = false;
                _slashFilterQuery = string.Empty;
                RenderSlashBar(_vm.State);
            }

            _composerTray.Alpha = 0f;
            _composerTray.Visibility = ViewStates.Visible;
            _composerTray.Animate()?.Alpha(1f).SetDuration(160).Start();
        }
        else
        {
            _composerTray.Animate()?.Alpha(0f).SetDuration(120).Start();
            _composerTray.PostDelayed
                (
                 () =>
                 {
                     if (!_trayExpanded)
                     {
                         _composerTray.Visibility = ViewStates.Gone;
                         _composerTray.Alpha = 1f;
                     }
                 }, 130
                );
        }

        var animator = _plusBtn.Animate();
        if (animator is not null)
            animator.Rotation(expanded ? 45f : 0f).SetDuration(180).Start();
        else
            _plusBtn.Rotation = expanded ? 45f : 0f;
        SyncPanelBackCallback();
    }

    /// <summary>
    ///     区分软硬键盘：软键盘 Enter 保持换行；物理键盘 Enter 发送，Shift+Enter 继续换行。
    /// </summary>
    /// <remarks>
    ///     .NET for Android 在挂有 <see cref="View.KeyPress" /> 处理器时，会把 <see cref="View.KeyEventArgs.Handled" />
    ///     的初值设为 <c>true</c>（见运行时 <c>IOnKeyListenerImplementor.OnKey</c> 的 IL：newobj 前先 ldc.i4.1）。
    ///     因此凡是本处理器不消费的按键（退格、删除、方向键、剪切/复制/粘贴等）都必须显式置 false，
    ///     否则 <see cref="View.DispatchKeyEvent" /> 会在交给 TextView 之前就吞掉事件，表现为“输入框删不掉字”。
    /// </remarks>
    private void OnInputKeyPress(object? sender, View.KeyEventArgs e)
    {
        if (e.Event is not { Action: KeyEventActions.Down, KeyCode: Keycode.Enter } key)
        {
            e.Handled = false;
            return;
        }

        // FLAG_SOFT_KEYBOARD = 0x2：来自软键盘的按键继续交给 EditText 插入换行。
        if (((int)key.Flags & 0x2) != 0 || key.IsShiftPressed)
        {
            e.Handled = false;
            return;
        }

        e.Handled = true;
        if (_vm.State.Transcript.Phase is RunPhase.Starting or RunPhase.Streaming) return;
        _ = SendOrCancelAsync();
    }

    private bool IsStopGuardActive()
    {
        if (SystemClock.ElapsedRealtime() >= _sendGuardUntilMs) return false;
        if (View is { } root)
            Snackbar.Make(root, ResourceConstant.String.chat_stop_guard_hint, BaseTransientBottomBar.LengthShort).Show();
        return true;
    }

    private void OnSlashChipClicked(SlashCommandDescriptorView cmd)
    {
        var commandName = EnsureLeadingSlash(cmd.Name);
        _slashExpanded = false;
        _slashAutoFromInput = false;
        _slashFilterQuery = string.Empty;
        if (string.IsNullOrWhiteSpace(cmd.InputHint))
        {
            _input.Text = string.Empty;
            RenderSlashBar(_vm.State);
            _ = _vm.RunSlashCommandAsync(commandName);
            return;
        }

        _input.Text = $"{commandName} ";
        _input.SetSelection(_input.Text?.Length ?? 0);
        _input.RequestFocus();
        RenderSlashBar(_vm.State);
    }

    private static string EnsureLeadingSlash(string name)
    {
        var trimmed = name.Trim();
        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
    }

    private void OnMenuClicked(int itemId)
    {
        if (itemId == ResourceConstant.Id.chat_menu_refresh)
        {
            _ = _vm.RefreshHistoryAsync();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_switch_model)
        {
            OpenModelPicker();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_credentials)
        {
            OpenCredentialsScreen();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_new_session)
        {
            _requestedSessionId = null;
            _ = _vm.SwitchOrCreateSessionAsync();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_cancel)
        {
            _ = _vm.CancelSessionAsync();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_inbox)
        {
            ShowInbox();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_archive)
        {
            StartArchiveCurrentSessionFlow();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_unarchive)
        {
            _ = UnarchiveCurrentSessionFlowAsync();
        }
        else if (itemId == ResourceConstant.Id.chat_menu_remove)
        {
            ConfirmRemoveCurrentSession();
        }
    }

    private void StartArchiveCurrentSessionFlow()
    {
        var phase = _vm.State.Transcript.Phase;
        if (phase is RunPhase.Starting or RunPhase.Streaming)
        {
            ShowStopAndArchiveCurrentDialog();
            return;
        }

        _ = ArchiveCurrentSessionFlowAsync(false);
    }

    private void ShowStopAndArchiveCurrentDialog()
    {
        new MaterialAlertDialogBuilder(RequireContext())
           .SetTitle(ResourceConstant.String.chats_archive_active_title)!
           .SetMessage(ResourceConstant.String.chats_archive_active_msg)!
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .SetPositiveButton
                (
                 ResourceConstant.String.chats_archive_active_confirm, (_, _) =>
                     _ = ArchiveCurrentSessionFlowAsync(true)
                )
           .Show();
    }

    private async Task ArchiveCurrentSessionFlowAsync(bool stopActivity)
    {
        var res = await _vm.ArchiveCurrentSessionAsync(stopActivity).ConfigureAwait(false);
        if (res.IsOk && !IsRemote && _bridge.Runtime.Host?.State == DshHostState.Ready)
            _ = _bridge.Agent.Sessions.RefreshAsync();
        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is not { } root) return;
                 if (res.IsOk)
                 {
                     Snackbar.Make(root, ResourceConstant.String.chats_archive_done, BaseTransientBottomBar.LengthShort).Show();
                     return;
                 }

                 if (!stopActivity && res.Error?.Code == DshFailureCode.SessionActive)
                 {
                     ShowStopAndArchiveCurrentDialog();
                     return;
                 }

                 Snackbar.Make
                     (
                      root,
                      Rows.Fmt
                          (
                           RequireContext(), ResourceConstant.String.chat_error_banner,
                           res.Error?.DiagnosticKey ?? res.Error?.Code.ToString() ?? "ERROR"
                          ),
                      BaseTransientBottomBar.LengthShort
                     ).Show();
             }
            );
    }

    private async Task UnarchiveCurrentSessionFlowAsync()
    {
        var res = await _vm.UnarchiveCurrentSessionAsync().ConfigureAwait(false);
        if (res.IsOk && !IsRemote && _bridge.Runtime.Host?.State == DshHostState.Ready)
            _ = _bridge.Agent.Sessions.RefreshAsync();
        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is not { } root) return;
                 if (res.IsOk)
                     Snackbar.Make(root, ResourceConstant.String.chats_unarchive_done, BaseTransientBottomBar.LengthShort).Show();
                 else
                     Snackbar.Make
                         (
                          root,
                          Rows.Fmt
                              (
                               RequireContext(), ResourceConstant.String.chat_error_banner,
                               res.Error?.DiagnosticKey ?? res.Error?.Code.ToString() ?? "ERROR"
                              ),
                          BaseTransientBottomBar.LengthShort
                         ).Show();
             }
            );
    }

    private void ConfirmRemoveCurrentSession()
    {
        var state = _vm.State;
        var isCachedOnly = !state.IsConnected;
        var titleRes = isCachedOnly
                           ? ResourceConstant.String.chats_remove_cached_title
                           : ResourceConstant.String.chats_remove_title;
        var msgRes = isCachedOnly
                         ? ResourceConstant.String.chats_remove_cached_msg
                         : ResourceConstant.String.chats_remove_msg;
        var positiveRes = isCachedOnly
                              ? ResourceConstant.String.chats_remove_cached_confirm
                              : ResourceConstant.String.chats_remove_confirm;

        new MaterialAlertDialogBuilder(RequireContext())
           .SetTitle(titleRes)!
           .SetMessage(msgRes)!
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .SetPositiveButton
                (
                 positiveRes, (_, _) =>
                     _ = RemoveCurrentSessionFlowAsync(false, isCachedOnly)
                )
           .Show();
    }

    private void ShowStopAndRemoveCurrentDialog()
    {
        new MaterialAlertDialogBuilder(RequireContext())
           .SetTitle(ResourceConstant.String.chats_remove_active_title)!
           .SetMessage(ResourceConstant.String.chats_remove_active_msg)!
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .SetPositiveButton
                (
                 ResourceConstant.String.chats_remove_active_confirm, (_, _) =>
                     _ = RemoveCurrentSessionFlowAsync(true, false)
                )
           .Show();
    }

    private async Task RemoveCurrentSessionFlowAsync(bool stopActivity, bool isCachedOnly)
    {
        var sessionId = _vm.State.ActiveSession.SessionId;
        var res = await _vm.DeleteCurrentSessionAsync(stopActivity).ConfigureAwait(false);
        if (res.IsOk && !IsRemote)
        {
            if (_bridge.Runtime.Host?.State == DshHostState.Ready)
                _ = _bridge.Agent.Sessions.RefreshAsync();
            else
                _ = _bridge.Agent.Sessions.LoadCachedSessionsAsync();
        }

        Activity?.RunOnUiThread
            (() =>
             {
                 if (res.IsOk)
                 {
                     if (_embeddedInPane)
                         (Activity as MainActivity)?.CloseDetailChatIfMatches(sessionId);
                     else
                         Activity?.Finish();
                     return;
                 }

                 if (!isCachedOnly && !stopActivity && res.Error?.Code == DshFailureCode.SessionActive)
                 {
                     ShowStopAndRemoveCurrentDialog();
                     return;
                 }

                 if (View is { } root)
                     Snackbar.Make
                         (
                          root,
                          Rows.Fmt
                              (
                               RequireContext(), ResourceConstant.String.chat_error_banner,
                               res.Error?.DiagnosticKey ?? res.Error?.Code.ToString() ?? "ERROR"
                              ),
                          BaseTransientBottomBar.LengthShort
                         ).Show();
             }
            );
    }

    /// <summary>
    ///     Polish-P2：点击顶栏标题 / 副标题直达当前工作区浏览，不再误弹模型选择器。
    ///     模型切换统一由底部内嵌胶囊承担；宽屏嵌入时同样复用 MainActivity 的工作区页签。
    /// </summary>
    private void OnSessionHeaderClicked()
    {
        StartActivity(MainActivity.CreateWorkspaceIntent(RequireContext(), string.Empty, false));
    }

    private void OnStatusActionClicked()
    {
        if (IsCredentialFailure(_vm.State.FailureCode))
        {
            OpenCredentialsScreen();
            return;
        }

        if (!IsEndpointReady())
        {
            if (!IsRemote) _ = _bridge.RunStartAsync();
        }
        else
        {
            _ = EnsureConnectedAsync();
        }
    }

    private async Task StartupAttachSequenceAsync(bool loadCache, bool connect)
    {
        if (loadCache) await LoadCacheFirstAsync().ConfigureAwait(false);
        if (connect) await EnsureConnectedAsync().ConfigureAwait(false);
    }

    private async Task LoadCacheFirstAsync()
    {
        try
        {
            bool hasRows;
            if (!string.IsNullOrWhiteSpace(_requestedSessionId))
            {
                await _vm.LoadCachedSessionAsync(_requestedSessionId).ConfigureAwait(false);
                hasRows = _vm.State.Transcript.Rows.Count > 0;
            }
            else
            {
                hasRows = await _vm.LoadMostRecentCachedSessionAsync().ConfigureAwait(false);
            }

            if (hasRows) Activity?.RunOnUiThread(() => (Activity as ChatActivity)?.MarkCacheFirstRendered());
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task EnsureConnectedAsync()
    {
        try
        {
            if (IsEndpointReady())
            {
                await _vm.ConnectAndAttachAsync(_requestedSessionId).ConfigureAwait(false);
                _requestedSessionId = null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn(BridgeHost.LogTag, "chat connect failed: " + ex.GetType().Name);
        }
    }

    private async Task LoadOlderHistoryAsync()
    {
        _followBottom = false;
        try
        {
            await _vm.LoadOlderHistoryAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OpenModelPicker()
    {
        var state = _vm.State;
        if (!state.IsConnected || !state.Capabilities.SwitchModelInSession)
        {
            if (View is { } root)
                Snackbar.Make(root, ResourceConstant.String.chat_model_switch_unsupported, BaseTransientBottomBar.LengthShort).Show();
            return;
        }

        _ = RefreshAndShowModelPickerAsync();
    }

    private async Task RefreshAndShowModelPickerAsync()
    {
        if (_vm.State.ModelGroups is null or { Count: 0 }) await _vm.RefreshModelCatalogAsync().ConfigureAwait(false);
        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is null || !IsAdded) return;
                 ModelPickerDialog.Show(ParentFragmentManager);
             }
            );
    }

    private void ShowCredentialOnboardingDialog()
    {
        var ctx = RequireContext();
        var content = LayoutInflater.From(ctx)!.Inflate(ResourceConstant.Layout.dialog_credential_onboarding, null)!;
        var dialog = new MaterialAlertDialogBuilder(ctx)
                    .SetTitle(ResourceConstant.String.credentials_onboarding_title)!
                    .SetView(content)!
                    .SetNegativeButton
                         (
                          ResourceConstant.String.credentials_onboarding_later,
                          (_, _) => _vm.DismissCredentialOnboarding()
                         )
                    .SetPositiveButton
                         (ResourceConstant.String.credentials_onboarding_action, (_, _) => OpenCredentialsScreen())
                    .Create();
        dialog.CancelEvent += (_, _) => _vm.DismissCredentialOnboarding();
        dialog.Show();
    }

    private void OpenCredentialsScreen()
    {
        _openedCredentials = true;
        StartActivity(new Intent(RequireContext(), typeof(CredentialsActivity)));
    }

    private static bool IsCredentialFailure(string? code)
    {
        return code is "CredentialsMissing" or "session_error.credentials_missing"
                                            or "session/provider-credentials-unavailable";
    }

    private async Task SendOrCancelAsync()
    {
        var state = _vm.State;
        if (state.Transcript.Phase is RunPhase.Starting or RunPhase.Streaming && state.Capabilities.CancelSession)
        {
            if (IsStopGuardActive()) return;
            _sendGuardUntilMs = SystemClock.ElapsedRealtime() + 800;
            await _vm.CancelSessionAsync().ConfigureAwait(false);
            return;
        }

        var text = _input.Text?.Trim() ?? string.Empty;
        if (text.Length == 0 && _attachments.Count == 0) return;

        if (text.StartsWith('/') && _attachments.Count == 0 && state.Capabilities.SlashCommands)
        {
            _sendGuardUntilMs = SystemClock.ElapsedRealtime() + 800;
            _input.Text = string.Empty;
            _followBottom = true;
            await _vm.RunSlashCommandAsync(text).ConfigureAwait(false);
            return;
        }

        var images = _attachments.ToArray();
        _lastSubmittedRequest = new PromptSendRequest
            (
             string.Empty,
             state.ActiveSession.SessionId,
             text,
             Images: images.Length > 0 ? images : null
            );

        // 发送后 800ms 内忽略停止 / 发送按钮的二次误触，给流式界面一个稳定窗口。
        _sendGuardUntilMs = SystemClock.ElapsedRealtime() + 800;
        _input.Text = string.Empty;
        _attachments.Clear();
        RenderAttachments();
        _followBottom = true;

        await _vm.SendWithImagesAsync(text, images).ConfigureAwait(false);
    }

    private async Task RecoverLastSendAsync(bool userConfirmedResend)
    {
        if (_vm.State.LastSend is not { } last || _lastSubmittedRequest is null) return;
        await _vm.RetryOrConfirmSendAsync(last.ClientOpId, _lastSubmittedRequest, userConfirmedResend).ConfigureAwait
            (false);
    }

    private void OpenImagePicker()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("image/*");
        intent.PutExtra(Intent.ExtraAllowMultiple, true);
#pragma warning disable CS0618
        StartActivityForResult(intent, RequestImagePick);
#pragma warning restore CS0618
    }

    private async Task LoadPickedImagesAsync(IReadOnlyList<Uri> uris)
    {
        var ctx = Context;
        if (ctx is null) return;
        var resolver = ctx.ContentResolver!;
        var limits = ImageUploadLimitsSpec.Default;
        var added = new List<PromptAttachmentImage>();

        await Task.Run
            (() =>
             {
                 foreach (var uri in uris)
                 {
                     if (_attachments.Count + added.Count >= limits.MaxImagesPerMessage) break;
                     var mime = resolver.GetType(uri) ?? "image/png";
                     if (!limits.AllowedMediaTypes.Contains(mime)) continue;
                     using var stream = resolver.OpenInputStream(uri);
                     if (stream is null) continue;
                     using var ms = new MemoryStream();
                     stream.CopyTo(ms);
                     if (ms.Length == 0 || ms.Length > limits.MaxImageBytes) continue;
                     var b64 = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
                     added.Add(new PromptAttachmentImage(mime, b64, $"img-{_attachments.Count + added.Count + 1}"));
                 }
             }
            ).ConfigureAwait(false);

        Activity?.RunOnUiThread
            (() =>
             {
                 if (View is null) return;
                 if (added.Count == 0)
                 {
                     Snackbar.Make
                         (
                          View, Rows.Fmt(ctx, ResourceConstant.String.chat_image_rejected, "FORMAT_OR_SIZE"),
                          BaseTransientBottomBar.LengthShort
                         ).Show();
                     return;
                 }

                 var candidate = _attachments.Concat(added).ToArray();
                 if (ImageAttachmentValidator.Validate(candidate, limits) is { } err)
                 {
                     Snackbar.Make
                         (
                          View, Rows.Fmt(ctx, ResourceConstant.String.chat_image_rejected, err.Code.ToString()),
                          BaseTransientBottomBar.LengthShort
                         ).Show();
                     return;
                 }

                 _attachments.AddRange(added);
                 RenderAttachments();
             }
            );
    }

    private void ScrollToBottomAndFollow()
    {
        _followBottom = true;
        _jumpBottomBar.Visibility = ViewStates.Gone;
        ScrollToLatestItem();
    }

    /// <summary>
    ///     回到列表最后一项并强制贴到底部：最后一项（例如超长 Turn Footer / 工具组）可能高于视口，
    ///     仅调用 ScrollToPosition 会停在项顶部；布局完成后用超大负偏移把该项底部对齐到列表底部。
    /// </summary>
    private void ScrollToLatestItem()
    {
        if (_adapter.ItemCount <= 0) return;

        _list.ScrollToPosition(_adapter.ItemCount - 1);
        _list.Post
            (() =>
             {
                 if (_adapter.ItemCount <= 0 || _list.LayoutParameters is null) return;
                 var last = _adapter.ItemCount - 1;
                 _layoutManager.ScrollToPositionWithOffset(last, -100000);
             }
            );
    }

    /// <summary>距底部超过 480dp 且用户已脱离贴底状态时显示停靠式回到底部提示条，绝不悬浮遮挡消息文字。</summary>
    private void UpdateScrollToBottomVisibility(RecyclerView recyclerView)
    {
        if (_followBottom)
        {
            // 贴底跟随时无需计算距离，直接隐藏提示条，避免流式输出期间每帧做滚动范围测量。
            _jumpBottomBar.Visibility = ViewStates.Gone;
            return;
        }

        var show = DistanceFromBottom(recyclerView) >= DpToPx(recyclerView, 480f);
        _jumpBottomBar.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
    }

    private static int DistanceFromBottom(RecyclerView recyclerView)
    {
        return Math.Max
            (
             0,
             recyclerView.ComputeVerticalScrollRange()
           - recyclerView.ComputeVerticalScrollExtent()
           - recyclerView.ComputeVerticalScrollOffset()
            );
    }

    private static int DpToPx(RecyclerView recyclerView, float dp)
    {
        return (int)Math.Round(dp * recyclerView.Context!.Resources!.DisplayMetrics!.Density);
    }

    /// <summary>系统返回键优先收起斜杠面板 / 快捷 Tray，而不是直接离开对话页。</summary>
    private sealed class PanelBackCallback(ChatFragment owner) : OnBackPressedCallback(false)
    {
        public override void HandleOnBackPressed()
        {
            if (owner._slashExpanded)
            {
                owner._slashExpanded = false;
                owner._slashAutoFromInput = false;
                owner._slashFilterQuery = string.Empty;
                owner.RenderSlashBar(owner._vm.State);
                return;
            }

            if (owner._trayExpanded) owner.SetComposerTrayExpanded(false);
        }
    }

    private sealed class ChatScrollListener(ChatFragment owner) : RecyclerView.OnScrollListener
    {
        public override void OnScrollStateChanged(RecyclerView recyclerView, int newState)
        {
            base.OnScrollStateChanged(recyclerView, newState);
            if (newState == RecyclerView.ScrollStateDragging)
                // 用户一开始拖拽就立刻暂停自动贴底，把滚动控制权交还给手指。
                owner._followBottom = false;
            else if (newState == RecyclerView.ScrollStateIdle
                  && DistanceFromBottom(recyclerView) <= DpToPx(recyclerView, 48f))
                // 停止滚动且已回到距底部 48dp 以内时恢复贴底。
                owner._followBottom = true;
            owner.UpdateScrollToBottomVisibility(recyclerView);
        }

        public override void OnScrolled(RecyclerView recyclerView, int dx, int dy)
        {
            base.OnScrolled(recyclerView, dx, dy);
            owner.UpdateScrollToBottomVisibility(recyclerView);
        }
    }
}
