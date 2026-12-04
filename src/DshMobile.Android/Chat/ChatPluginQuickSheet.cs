#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Android.Views;
using AndroidX.RecyclerView.Widget;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Sdui;
using DshMobile.App.Bridge;
using DshMobile.App.Plugins;
using DshMobile.App.Plugins.Sdui;
using DshMobile.App.Ui;
using DshMobile.Runtime.Hosting;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Chip;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using System.Text.Json;
using FragmentManager = AndroidX.Fragment.App.FragmentManager;
using OperationCanceledException = System.OperationCanceledException;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     ADR-0046 修订：对话底栏紧凑状态胶囊的「方式 1」原生详情弹层。
///     全静态 XML（<c>sheet_chat_plugin_quick.xml</c>）：顶部插件切换条、当前插件头部、快捷动作条、
///     内部页签条与 SDUI 内容区都只做文本/可见性绑定，绝不在代码里动态创建控件。
///     打开顺序与 <c>PluginSduiActivity</c> 一致：Live SDUI 3 秒探测 → 版本化缓存/包清单 → 宿主内置只读文档。
/// </summary>
internal sealed class ChatPluginQuickSheet : BottomSheetDialogFragment, IPluginSduiAdapterCallbacks
{
    /// <summary>FragmentManager 去重与查找使用的固定 tag。</summary>
    public const string SheetTag = "dsh.chat_plugin_quick.sheet";

    /// <summary>向 <see cref="ChatFragment" /> 回传斜杠命令（只填输入框、不自动发送）。</summary>
    public const string RequestSlashCommand = "chat_plugin_quick.slash_command";

    /// <summary>通知 <see cref="ChatFragment" /> 当前选中插件已变化，需要重新渲染底栏胶囊。</summary>
    public const string RequestPackageSelected = "chat_plugin_quick.package_selected";

    /// <summary>结果 Bundle 中命令文本的键。</summary>
    public const string ResultSlashCommand = "command";

    /// <summary>结果 Bundle 中插件包名的键。</summary>
    public const string ResultPackageName = "package_name";

    private const int MaxSwitcherChips = 8;
    private const int MaxTabChips = 8;
    private const int MaxActionButtons = 4;
    private const int LiveProbeTimeoutMs = 3000;

    private readonly MaterialButton[] _actionButtons = new MaterialButton[MaxActionButtons];
    private readonly Chip[] _switchChips = new Chip[MaxSwitcherChips];
    private readonly Chip[] _tabChips = new Chip[MaxTabChips];

    private string? _activePackage;
    private string? _activeVersion;
    private string? _activeDefaultTabId;
    /// <summary>当前文档是否已完成加载结算（用于区分「加载中」与「加载完成但无页签」）。</summary>
    private bool _activeDocumentSettled;
    /// <summary>过滤掉与内部页签重复的 open_panel 后，真正展示在动作条上的动作。</summary>
#pragma warning disable CA1859 // 对外只暴露只读接口，具体存储实现不应成为契约。
    private IReadOnlyList<ChatPluginComposerActionItem> _visibleActions = [];
#pragma warning restore CA1859
    private PluginSduiAdapter _adapter = null!;
    private LinearLayout _actionsRow = null!;
    private View _actionsScroll = null!;
    private BridgeHost _bridge = null!;
    private CancellationTokenSource? _loadCts;
    private int _renderScheduled;
    private View _root = null!;
    private MaterialCardView _feedback = null!;
    private TextView _feedbackText = null!;
    private bool _isBindingTabs;
    private LinearProgressIndicator _progress = null!;
    private MaterialButton _refreshButton = null!;
    private RecyclerView _recycler = null!;
    private View _emptyContainer = null!;
    private TextView _emptyTitle = null!;
    private TextView _emptyBody = null!;
    private View _statusDot = null!;
    private TextView _subtitle = null!;
    private Chip _moreSwitchChip = null!;
    private View _switcherScroll = null!;
    private ChipGroup _switcherChips = null!;
    private View _tabScroll = null!;
    private ChipGroup _tabChipGroup = null!;
    private TextView _title = null!;
    private PluginSduiViewModel _viewModel = null!;
    private PluginSduiFormDialog? _formDialog;
    private PendingSduiFormRequest? _shownFormRequest;
    private int _destroyed;
    private IReadOnlyList<ChatPluginGroupSummary> _groups = [];

    /// <summary>以固定 tag 打开弹层；已存在实例时不重复压栈。</summary>
    public static new void Show(FragmentManager manager, string? initialPackageName)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is not null) return;

        var sheet = new ChatPluginQuickSheet();
        var args = new Bundle();
        if (!string.IsNullOrWhiteSpace(initialPackageName))
            args.PutString(ResultPackageName, initialPackageName.Trim());
        sheet.Arguments = args;
        // 显式转 AndroidX 基类调用实例 Show，避免与上面的静态辅助方法同名造成绑定歧义。
        ((AndroidX.Fragment.App.DialogFragment)sheet).Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.sheet_chat_plugin_quick, container, false)!;
        Edges.Pad(view, false, true);

        _root = view;
        _bridge = DshMobileApplication.Current.Bridge;
        _switcherScroll = view.FindViewById(ResourceConstant.Id.sheet_plugin_switcher_scroll)!;
        _switcherChips = view.FindViewById<ChipGroup>(ResourceConstant.Id.sheet_plugin_switcher_chips)!;
        _statusDot = view.FindViewById(ResourceConstant.Id.sheet_plugin_status_dot)!;
        _title = view.FindViewById<TextView>(ResourceConstant.Id.sheet_plugin_title)!;
        _subtitle = view.FindViewById<TextView>(ResourceConstant.Id.sheet_plugin_subtitle)!;
        _refreshButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_refresh_btn)!;
        _actionsScroll = view.FindViewById(ResourceConstant.Id.sheet_plugin_actions_scroll)!;
        _actionsRow = view.FindViewById<LinearLayout>(ResourceConstant.Id.sheet_plugin_actions_row)!;
        _tabScroll = view.FindViewById(ResourceConstant.Id.sheet_plugin_tab_scroll)!;
        _tabChipGroup = view.FindViewById<ChipGroup>(ResourceConstant.Id.sheet_plugin_tab_chips)!;
        _progress = view.FindViewById<LinearProgressIndicator>(ResourceConstant.Id.sheet_plugin_progress)!;
        _feedback = view.FindViewById<MaterialCardView>(ResourceConstant.Id.sheet_plugin_feedback)!;
        _feedbackText = view.FindViewById<TextView>(ResourceConstant.Id.sheet_plugin_feedback_text)!;
        _recycler = view.FindViewById<RecyclerView>(ResourceConstant.Id.sheet_plugin_recycler)!;
        _emptyContainer = view.FindViewById(ResourceConstant.Id.sheet_plugin_empty_container)!;
        _emptyTitle = view.FindViewById<TextView>(ResourceConstant.Id.sheet_plugin_empty_title)!;
        _emptyBody = view.FindViewById<TextView>(ResourceConstant.Id.sheet_plugin_empty_body)!;

        _switchChips[0] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_0)!;
        _switchChips[1] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_1)!;
        _switchChips[2] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_2)!;
        _switchChips[3] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_3)!;
        _switchChips[4] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_4)!;
        _switchChips[5] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_5)!;
        _switchChips[6] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_6)!;
        _switchChips[7] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_7)!;
        _moreSwitchChip = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_switch_chip_more)!;

        _tabChips[0] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_0)!;
        _tabChips[1] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_1)!;
        _tabChips[2] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_2)!;
        _tabChips[3] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_3)!;
        _tabChips[4] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_4)!;
        _tabChips[5] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_5)!;
        _tabChips[6] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_6)!;
        _tabChips[7] = view.FindViewById<Chip>(ResourceConstant.Id.sheet_plugin_tab_chip_7)!;

        _actionButtons[0] = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_action_0)!;
        _actionButtons[1] = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_action_1)!;
        _actionButtons[2] = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_action_2)!;
        _actionButtons[3] = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_action_3)!;

        _recycler.SetLayoutManager(new LinearLayoutManager(RequireContext()));
        _recycler.SetItemAnimator(null);
        _adapter = new PluginSduiAdapter(this);
        _recycler.SetAdapter(_adapter);

        for (var index = 0; index < _switchChips.Length; index++)
        {
            var chipIndex = index;
            _switchChips[index].Click += (_, _) => OnSwitchChipClicked(chipIndex);
        }

        for (var index = 0; index < _tabChips.Length; index++)
        {
            var chipIndex = index;
            _tabChips[index].Click += (_, _) => OnTabChipClicked(chipIndex);
        }

        for (var index = 0; index < _actionButtons.Length; index++)
        {
            var actionIndex = index;
            _actionButtons[index].Click += (_, _) => OnActionButtonClicked(actionIndex);
        }

        _moreSwitchChip.Click += (_, _) => ShowMoreSwitcherDialog();
        _refreshButton.Click += (_, _) => _ = RefreshAsync();
        view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_open_full_btn)!.Click +=
            (_, _) => OpenFullPanelAndDismiss(_viewModel?.State.ActiveTabId);
        view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_empty_retry_btn)!.Click +=
            (_, _) => _ = ReloadActivePluginAsync();
        view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_plugin_empty_full_btn)!.Click +=
            (_, _) => OpenFullPanelAndDismiss(_viewModel?.State.ActiveTabId);

        _loadCts = new CancellationTokenSource();
        _viewModel = _bridge.Agent.CreatePluginSduiViewModel();
        _viewModel.StateChanged += OnStateChanged;
        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        if (Dialog is BottomSheetDialog sheet)
        {
            // 内容较高：直接展开并禁止半收起，避免切换条/页签被折叠态裁掉。
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }

        RenderGroups(_bridge.Agent.ChatPluginSlots.Snapshot);
        _bridge.Agent.ChatPluginSlots.StateChanged += OnSlotsChanged;
    }

    public override void OnStop()
    {
        _bridge.Agent.ChatPluginSlots.StateChanged -= OnSlotsChanged;
        base.OnStop();
    }

    private void OnSlotsChanged()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        Activity?.RunOnUiThread
            (() =>
             {
                 // 事件可能在弹层销毁后才投递到 UI 线程，lambda 内部必须再次校验生命周期。
                 if (Volatile.Read(ref _destroyed) != 0) return;
                 RenderGroups(_bridge.Agent.ChatPluginSlots.Snapshot);
             }
            );
    }

    public override void OnDestroyView()
    {
        if (Interlocked.Exchange(ref _destroyed, 1) == 0)
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;

            if (_viewModel is not null) _viewModel.StateChanged -= OnStateChanged;
            _shownFormRequest = null;
            _formDialog?.Dispose();
            _formDialog = null;
            _recycler.SetAdapter(null);
            if (_viewModel is not null) _ = _viewModel.DisposeAsync().AsTask();
        }

        base.OnDestroyView();
    }

    // ---------- 插件切换条 ----------

    private void RenderGroups(ChatPluginSlotsSnapshot snapshot)
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        _groups = snapshot.PluginGroups ?? [];
        // 开关被关闭或所有插件都消失：弹层已无内容可展示，直接关闭而不是留下空壳。
        if (!snapshot.Enabled || _groups.Count == 0)
        {
            DismissAllowingStateLoss();
            return;
        }

        var showSwitcher = _groups.Count > 1;
        _switcherScroll.Visibility = showSwitcher ? ViewStates.Visible : ViewStates.Gone;
        _switcherChips.Visibility = showSwitcher ? ViewStates.Visible : ViewStates.Gone;

        // 当前插件仍存在时，用最新快照同步头部圆点/陈旧态与动作条，确保「刷新」后立即变色。
        var activeGroup = _activePackage is null
                              ? null
                              : _groups.FirstOrDefault
                                  (group => string.Equals(group.PackageName, _activePackage, StringComparison.Ordinal));
        if (activeGroup is not null)
        {
            _activeVersion = activeGroup.PluginVersion;
            _activeDefaultTabId = activeGroup.DefaultTabId;
            RenderHeader(activeGroup);
            RenderActions(activeGroup);
        }
        else if (_activePackage is not null)
        {
            // 当前插件已从分组中消失（卸载/禁用）：回到「未选择」，由 SelectInitialPackage 重新挑一个。
            _activePackage = null;
            _activeVersion = null;
            _activeDefaultTabId = null;
        }

        var visibleChipCount = showSwitcher ? Math.Min(_groups.Count, MaxSwitcherChips) : 0;
        for (var index = 0; index < _switchChips.Length; index++)
        {
            var chip = _switchChips[index];
            if (index >= visibleChipCount)
            {
                chip.Visibility = ViewStates.Gone;
                chip.Checked = false;
                chip.Text = string.Empty;
                continue;
            }

            var group = _groups[index];
            chip.Text = group.Title;
            chip.Checked = string.Equals(group.PackageName, _activePackage, StringComparison.Ordinal);
            chip.Visibility = ViewStates.Visible;
        }

        _moreSwitchChip.Visibility = showSwitcher && _groups.Count > MaxSwitcherChips
                                        ? ViewStates.Visible
                                        : ViewStates.Gone;

        if (_activePackage is null) SelectInitialPackage();
    }

    private void SelectInitialPackage()
    {
        var argumentsPackage = Arguments?.GetString(ResultPackageName)?.Trim();
        var storedPackage = UiPrefs.ChatPluginLastSelectedPackage(RequireContext());
        var candidate = _groups.FirstOrDefault
                            (group => string.Equals(group.PackageName, argumentsPackage, StringComparison.Ordinal))
                        ?? _groups.FirstOrDefault
                            (group => string.Equals(group.PackageName, storedPackage, StringComparison.Ordinal))
                        ?? (_groups.Count > 0 ? _groups[0] : null);

        if (candidate is not null) SelectPackage(candidate, persist: false);
    }

    private void OnSwitchChipClicked(int index)
    {
        if (index < 0 || index >= Math.Min(_groups.Count, MaxSwitcherChips)) return;

        SelectPackage(_groups[index], persist: true);
    }

    private void ShowMoreSwitcherDialog()
    {
        if (_groups.Count <= MaxSwitcherChips) return;

        var remaining = _groups.Skip(MaxSwitcherChips).ToArray();
        var labels = remaining.Select(group => group.Title).ToArray();
        new MaterialAlertDialogBuilder(RequireContext())
           .SetTitle(ResourceConstant.String.chat_plugin_quick_plugins_more)!
           .SetItems
                (
                 labels, (_, args) =>
                 {
                     if (args.Which < 0 || args.Which >= remaining.Length) return;
                     SelectPackage(remaining[args.Which], persist: true);
                 }
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private void SelectPackage(ChatPluginGroupSummary group, bool persist)
    {
        if (_destroyed != 0) return;

        _activePackage = group.PackageName;
        _activeVersion = group.PluginVersion;
        _activeDefaultTabId = group.DefaultTabId;
        if (persist)
        {
            UiPrefs.SetChatPluginLastSelectedPackage(RequireContext(), group.PackageName);
            var result = new Bundle();
            result.PutString(ResultPackageName, group.PackageName);
            ParentFragmentManager.SetFragmentResult(RequestPackageSelected, result);
        }

        // 关键：先在本地完成 ViewModel / 表单 / 取消源的隔离与重置，再发起新插件的异步加载。
        ResetViewModelForSwitch();

        RenderHeader(group);
        RenderActions(group);

        // 单选态始终按包名精确匹配，避免标题重复或空白时误选。
        for (var index = 0; index < _switchChips.Length; index++)
        {
            if (index >= _groups.Count) break;
            _switchChips[index].Checked = string.Equals
                (_groups[index].PackageName, group.PackageName, StringComparison.Ordinal);
        }

        // 捕获局部变量，确保异步回调只操作本次切换的实例，绝不会串到下一次切换。
        var viewModel = _viewModel;
        var packageName = group.PackageName;
        var pluginVersion = group.PluginVersion;
        var defaultTabId = group.DefaultTabId;
        var ct = _loadCts!.Token;
        _ = LoadActivePluginAsync(viewModel, packageName, pluginVersion, defaultTabId, ct);
    }

    /// <summary>
    ///     切换插件时的状态隔离：取消旧加载、释放旧表单与旧 ViewModel，重建新的 ViewModel 并重置所有渲染槽位。
    ///     必须在 UI 线程调用。
    /// </summary>
    private void ResetViewModelForSwitch()
    {
        var previousCts = _loadCts;
        _loadCts = new CancellationTokenSource();
        previousCts?.Cancel();
        previousCts?.Dispose();

        // 先清空记录再释放表单，避免 Dispose 触发的 onDismissed 回写旧 ViewModel。
        _shownFormRequest = null;
        _formDialog?.Dispose();
        _formDialog = null;

        var previousViewModel = _viewModel;
        if (previousViewModel is not null)
        {
            previousViewModel.StateChanged -= OnStateChanged;
            _ = previousViewModel.DisposeAsync().AsTask();
        }

        _viewModel = _bridge.Agent.CreatePluginSduiViewModel();
        _viewModel.StateChanged += OnStateChanged;
        Interlocked.Exchange(ref _renderScheduled, 0);

        _activeDocumentSettled = false;
        _visibleActions = [];
        _actionsScroll.Visibility = ViewStates.Gone;
        _actionsRow.Visibility = ViewStates.Gone;
        _adapter.Submit([]);
        _recycler.Visibility = ViewStates.Gone;
        _emptyContainer.Visibility = ViewStates.Gone;
        _tabScroll.Visibility = ViewStates.Gone;
        _tabChipGroup.Visibility = ViewStates.Gone;
        _feedback.Visibility = ViewStates.Gone;
        _feedbackText.Text = string.Empty;
        _refreshButton.Enabled = true;
        _progress.Visibility = ViewStates.Visible;
    }

    private void RenderHeader(ChatPluginGroupSummary group)
    {
        _title.Text = group.Title;
        _subtitle.Text = string.IsNullOrWhiteSpace(group.PluginVersion)
                             ? group.PackageName
                             : $"{group.PackageName} · v{group.PluginVersion}";
        _statusDot.Alpha = group.IsStale ? 0.68f : 1f;
        _statusDot.BackgroundTintList = ColorStateList.ValueOf(new Color(ResolveToneColor(group.Tone)));
    }

    private int ResolveToneColor(string? tone)
    {
        var attr = tone?.Trim().ToLowerInvariant() switch
                   {
                       "danger" => ResourceConstant.Attribute.colorError,
                       "warn" => ResourceConstant.Attribute.colorTertiary,
                       "success" => ResourceConstant.Attribute.colorPrimary,
                       "info" => ResourceConstant.Attribute.colorSecondary,
                       _ => ResourceConstant.Attribute.colorOutline
                   };
        return Rows.Color(_statusDot, attr);
    }

    // ---------- 快捷动作条 ----------

    private void RenderActions(ChatPluginGroupSummary group)
    {
        var tabs = _viewModel.State.Tabs;
        var visible = new List<ChatPluginComposerActionItem>(group.Actions.Count);
        foreach (var action in group.Actions)
        {
            if (string.Equals(action.Kind, SduiChatComposerActionKinds.SlashCommand, StringComparison.Ordinal))
            {
                // 斜杠命令与页签无关，始终保留。
                visible.Add(action);
                continue;
            }

            if (!string.Equals(action.Kind, SduiChatComposerActionKinds.OpenPanel, StringComparison.Ordinal))
                continue;

            if (tabs.Count == 0)
            {
                // 文档仍在加载时先不展示 open_panel，避免加载完成后才消失造成闪动；
                // 只有「加载已结算且确实没有页签」时才保留。
                if (_activeDocumentSettled) visible.Add(action);
                continue;
            }

            var targetTabId = action.TabId?.Trim();
            if (string.IsNullOrEmpty(targetTabId))
                // 指向根面板的动作已被内部页签条覆盖，隐藏。
                continue;

            if (tabs.Any
                    (tab => string.Equals(tab.Id, targetTabId, StringComparison.Ordinal)))
                // 目标页签已由内部页签条覆盖，弹层内可直接切换，不再重复展示。
                continue;

            visible.Add(action);
        }

        // 以数组落盘，字段保持只读接口类型，避免被分析器建议改成 List。
        _visibleActions = visible.ToArray();
        var visibleCount = Math.Min(_visibleActions.Count, _actionButtons.Length);
        for (var index = 0; index < _actionButtons.Length; index++)
        {
            var button = _actionButtons[index];
            if (index >= visibleCount)
            {
                button.Visibility = ViewStates.Gone;
                button.Text = string.Empty;
                continue;
            }

            button.Text = _visibleActions[index].Label;
            button.Visibility = ViewStates.Visible;
        }

        _actionsScroll.Visibility = _visibleActions.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        _actionsRow.Visibility = _visibleActions.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
    }

    /// <summary>按当前激活插件重新计算动作条（文档加载结算或页签变化后调用）。</summary>
    private void RenderActionsForActiveGroup()
    {
        if (_activePackage is null) return;

        var activeGroup = _groups.FirstOrDefault
            (group => string.Equals(group.PackageName, _activePackage, StringComparison.Ordinal));
        if (activeGroup is not null) RenderActions(activeGroup);
    }

    private void OnActionButtonClicked(int index)
    {
        if (_activePackage is null || _destroyed != 0) return;
        if (index < 0 || index >= _visibleActions.Count) return;

        // 直接从过滤后的可见动作读取，避免与 _visibleActions 下标错位。
        var action = _visibleActions[index];
        if (string.Equals(action.Kind, SduiChatComposerActionKinds.SlashCommand, StringComparison.Ordinal))
        {
            var command = action.Command?.Trim();
            if (string.IsNullOrWhiteSpace(command)) return;

            // 仅回传给 ChatFragment 填入输入框并聚焦，绝不自动发送。
            var result = new Bundle();
            result.PutString(ResultSlashCommand, command);
            ParentFragmentManager.SetFragmentResult(RequestSlashCommand, result);
            DismissAllowingStateLoss();
            return;
        }

        if (string.Equals(action.Kind, SduiChatComposerActionKinds.OpenPanel, StringComparison.Ordinal))
        {
            var targetTab = action.TabId?.Trim();
            if (!string.IsNullOrWhiteSpace(targetTab) &&
                _viewModel.State.Tabs.Any(tab => string.Equals(tab.Id, targetTab, StringComparison.Ordinal)))
            {
                // 当前文档已有该页签：直接在弹层内切换，不打断用户上下文。
                _viewModel.SelectTab(targetTab);
                return;
            }

            OpenFullPanelAndDismiss(targetTab);
        }
    }

    // ---------- 页签与内容 ----------

    private void OnStateChanged(PluginSduiUiState state)
    {
        var viewModel = _viewModel;
        if (Volatile.Read(ref _destroyed) != 0) return;

        if (Interlocked.Exchange(ref _renderScheduled, 1) != 0) return;
        Activity?.RunOnUiThread
            (() =>
             {
                 Interlocked.Exchange(ref _renderScheduled, 0);
                 // 销毁或已切换到新 ViewModel 时丢弃迟到状态，避免把旧插件卡片渲染进新弹层。
                 if (Volatile.Read(ref _destroyed) != 0 || !ReferenceEquals(_viewModel, viewModel)) return;
                 RenderState(state);
             }
            );
    }

    private void RenderState(PluginSduiUiState state)
    {
        _progress.Visibility = state.IsLoading || state.IsExecutingAction
                                   ? ViewStates.Visible
                                   : ViewStates.Gone;

        RenderTabs(state);
        // 页签集合可能随加载状态变化，同步重算快捷动作过滤（避免重复展示 open_panel）。
        RenderActionsForActiveGroup();
        _adapter.Submit(state.RenderItems);
        RenderEmptyState(state);
        RenderFeedback(state);
        SyncPendingForm(state);
    }

    private void RenderTabs(PluginSduiUiState state)
    {
        _isBindingTabs = true;
        try
        {
            var tabs = state.Tabs;
            var showTabs = tabs.Count > 1;
            _tabScroll.Visibility = showTabs ? ViewStates.Visible : ViewStates.Gone;
            _tabChipGroup.Visibility = showTabs ? ViewStates.Visible : ViewStates.Gone;
            _tabChipGroup.Enabled = showTabs;

            var visibleCount = showTabs ? Math.Min(tabs.Count, MaxTabChips) : 0;
            for (var index = 0; index < _tabChips.Length; index++)
            {
                var chip = _tabChips[index];
                if (index >= visibleCount)
                {
                    chip.Checked = false;
                    chip.Visibility = ViewStates.Gone;
                    continue;
                }

                var tab = tabs[index];
                chip.Text = tab.Label;
                chip.Checked = string.Equals(tab.Id, state.ActiveTabId, StringComparison.Ordinal);
                chip.Visibility = ViewStates.Visible;
            }
        }
        finally
        {
            _isBindingTabs = false;
        }
    }

    private void OnTabChipClicked(int index)
    {
        if (_isBindingTabs || _viewModel is null) return;

        var tabs = _viewModel.State.Tabs;
        if (index < 0 || index >= tabs.Count) return;
        _viewModel.SelectTab(tabs[index].Id);
    }

    private void RenderEmptyState(PluginSduiUiState state)
    {
        var hasItems = state.RenderItems.Count > 0;
        _recycler.Visibility = hasItems ? ViewStates.Visible : ViewStates.Gone;

        // 加载中且尚无渲染项时保持空白（进度条已在顶部），避免闪出「暂无内容」空态。
        if (!hasItems && state.IsLoading)
        {
            _emptyContainer.Visibility = ViewStates.Gone;
            return;
        }

        _emptyContainer.Visibility = hasItems ? ViewStates.Gone : ViewStates.Visible;
        if (hasItems) return;

        var failed = !string.IsNullOrWhiteSpace(state.FailureCode);
        _emptyTitle.SetText
            (
             failed
                 ? ResourceConstant.String.chat_plugin_quick_error_title
                 : ResourceConstant.String.chat_plugin_quick_empty_title
            );
        _emptyBody.SetText
            (
             failed
                 ? ResourceConstant.String.chat_plugin_quick_error_body
                 : ResourceConstant.String.chat_plugin_quick_empty_body
            );
    }

    private void RenderFeedback(PluginSduiUiState state)
    {
        var text = state.StatusMessage;
        if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(state.FailureCode))
            text = state.FailureCode;
        if (string.IsNullOrWhiteSpace(text))
        {
            _feedback.Visibility = ViewStates.Gone;
            _feedbackText.Text = string.Empty;
            return;
        }

        _feedback.Visibility = ViewStates.Visible;
        _feedbackText.Text = text;
    }

    // ---------- 数据加载 ----------

    private async Task LoadActivePluginAsync
    (
        PluginSduiViewModel viewModel,
        string packageName,
        string? pluginVersion,
        string? defaultTabId,
        CancellationToken ct
    )
    {
        try
        {
            if (await TryInitializeLiveAsync(viewModel, packageName, ct).ConfigureAwait(false))
            {
                MarkDocumentSettled(viewModel);
                ApplyDefaultTabIfPresent(viewModel, defaultTabId, ct);
                return;
            }

            if (ct.IsCancellationRequested) return;

            var loadResult = await _bridge.Agent.PluginSduiStore
                                          .LoadAsync(packageName, pluginVersion, ct)
                                          .ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            if (loadResult.Found && loadResult.Document is { } document)
            {
                var source = PluginSduiStore.ResolveDisplaySource(loadResult.Source, document.Source);
                await viewModel.InitializeAsync(document, source, ct).ConfigureAwait(false);
                MarkDocumentSettled(viewModel);
                ApplyDefaultTabIfPresent(viewModel, defaultTabId, ct);
                return;
            }

            // Live 与本地缓存均未命中：回退宿主内置只读文档（仅白名单包，且再次过校验器）。
            if (BuiltinPluginSduiCatalog.TryCreateDocument(packageName, pluginVersion) is { } builtin &&
                PluginSduiValidator.Validate(builtin).IsValid)
            {
                await viewModel.InitializeAsync(builtin, BuiltinPluginSduiCatalog.BuiltinSource, ct)
                                .ConfigureAwait(false);
                MarkDocumentSettled(viewModel);
                ApplyDefaultTabIfPresent(viewModel, defaultTabId, ct);
                return;
            }

            Activity?.RunOnUiThread
                (() =>
                 {
                     // UI 回调可能晚于弹层销毁或下一次插件切换，必须二次校验生命周期与取消。
                     if (Volatile.Read(ref _destroyed) != 0 || ct.IsCancellationRequested) return;
                     _activeDocumentSettled = true;
                     RenderActionsForActiveGroup();
                     _progress.Visibility = ViewStates.Gone;
                     _emptyTitle.SetText(ResourceConstant.String.chat_plugin_quick_error_title);
                     _emptyBody.SetText(ResourceConstant.String.chat_plugin_quick_error_body);
                     _recycler.Visibility = ViewStates.Gone;
                     _emptyContainer.Visibility = ViewStates.Visible;
                 }
                );
        }
        catch (OperationCanceledException)
        {
            // 切换插件或关闭弹层时静默取消。
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // 取消后旧 ViewModel 被释放可能抛出 ObjectDisposedException 等迟到异常，直接忽略。
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Activity?.RunOnUiThread
                (() =>
                 {
                     if (Volatile.Read(ref _destroyed) != 0 || ct.IsCancellationRequested) return;
                     _activeDocumentSettled = true;
                     RenderActionsForActiveGroup();
                     _progress.Visibility = ViewStates.Gone;
                     _feedback.Visibility = ViewStates.Visible;
                     _feedbackText.Text = GetString(ResourceConstant.String.chat_plugin_quick_feedback_failed);
                 }
                );
        }
    }

    /// <summary>
    ///     标记当前文档已完成加载结算，并在 UI 线程重算动作条：
    ///     未结算前隐藏 open_panel，结算后再按真实页签集合过滤，避免按钮闪现后消失。
    /// </summary>
    private void MarkDocumentSettled(PluginSduiViewModel viewModel)
    {
        Activity?.RunOnUiThread
            (() =>
             {
                 if (Volatile.Read(ref _destroyed) != 0) return;
                 if (!ReferenceEquals(_viewModel, viewModel)) return;
                 _activeDocumentSettled = true;
                 RenderActionsForActiveGroup();
             }
            );
    }

    /// <summary>文档初始化完成后应用插件的默认页签；仅在文档确实包含该页签时切换。</summary>
    private void ApplyDefaultTabIfPresent(PluginSduiViewModel viewModel, string? defaultTabId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(defaultTabId)) return;

        Activity?.RunOnUiThread
            (() =>
             {
                 if (Volatile.Read(ref _destroyed) != 0 || ct.IsCancellationRequested) return;
                 if (!ReferenceEquals(_viewModel, viewModel)) return;
                 if (viewModel.State.Tabs.Any
                         (tab => string.Equals(tab.Id, defaultTabId, StringComparison.Ordinal)))
                     viewModel.SelectTab(defaultTabId);
             }
            );
    }

    private Task ReloadActivePluginAsync()
    {
        if (Volatile.Read(ref _destroyed) != 0 || _activePackage is null) return Task.CompletedTask;

        // 旧 CTS 必须先取消再释放，避免连续切换插件时累积未释放的取消令牌源。
        var previous = _loadCts;
        _loadCts = new CancellationTokenSource();
        previous?.Cancel();
        previous?.Dispose();

        _adapter.Submit([]);
        _recycler.Visibility = ViewStates.Gone;
        _emptyContainer.Visibility = ViewStates.Gone;
        _feedback.Visibility = ViewStates.Gone;
        _progress.Visibility = ViewStates.Visible;

        var viewModel = _viewModel;
        var packageName = _activePackage;
        var pluginVersion = _activeVersion;
        var defaultTabId = _activeDefaultTabId;
        var ct = _loadCts.Token;
        return LoadActivePluginAsync(viewModel, packageName, pluginVersion, defaultTabId, ct);
    }

    /// <summary>
    ///     Live SDUI 短探测：宿主就绪、describe 声明 Live 且校验通过才初始化；
    ///     任何不支持/未就绪/超时/失败都回退静态路径，绝不伪造成功。
    /// </summary>
    private async Task<bool> TryInitializeLiveAsync
    (
        PluginSduiViewModel viewModel,
        string packageName,
        CancellationToken ct
    )
    {
        if (_bridge.Runtime.Host?.State != DshHostState.Ready) return false;

        SduiLiveDiscoveryDescriptor discovery;
        using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            probeCts.CancelAfter(LiveProbeTimeoutMs);
            try
            {
                var describe = await _bridge.Agent.DescribePluginContractAsync(packageName, probeCts.Token)
                                           .ConfigureAwait(false);
                if (ct.IsCancellationRequested || !describe.IsOk || describe.Value is not { } result) return false;

                var contract = PluginContract.FromDescribe(result, packageName);
                if (contract.LiveSdui is not { } live ||
                    !PluginSduiValidator.ValidateLiveDiscovery(live).IsValid)
                    return false;

                discovery = live;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }

        if (ct.IsCancellationRequested) return false;

        var initialized = await viewModel.InitializeLiveAsync
                              (packageName, discovery, locale: ResolvePreferredLanguage(), ct: ct)
                          .ConfigureAwait(false);
        return initialized.IsOk;
    }

    private static string ResolvePreferredLanguage()
    {
        var tag = Java.Util.Locale.Default?.ToLanguageTag();
        return string.IsNullOrWhiteSpace(tag) ? "zh-CN" : tag;
    }

    // ---------- 刷新 / 完整面板 ----------

    private async Task RefreshAsync()
    {
        if (_activePackage is null || _loadCts is null || Volatile.Read(ref _destroyed) != 0) return;

        // 捕获本次刷新对应的实例与取消源，避免等待期间切换插件后误更新新弹层状态。
        var viewModel = _viewModel;
        var packageName = _activePackage;
        var ct = _loadCts.Token;
        _refreshButton.Enabled = false;
        _progress.Visibility = ViewStates.Visible;
        _feedback.Visibility = ViewStates.Visible;
        _feedbackText.SetText(ResourceConstant.String.chat_plugin_quick_feedback_refreshing);

        try
        {
            await _bridge.Agent.ChatPluginSlots.RefreshStatusPillsAsync(true, packageName, ct)
                         .ConfigureAwait(false);

            var outcome = viewModel.State.IsLiveMode
                              ? await viewModel.RefreshAllAsync(ct).ConfigureAwait(false)
                              : await viewModel.RefreshAutoLoadSourcesAsync(ct).ConfigureAwait(false);

            Activity?.RunOnUiThread
                (() =>
                 {
                     if (Volatile.Read(ref _destroyed) != 0 || ct.IsCancellationRequested) return;
                     if (!ReferenceEquals(_viewModel, viewModel)) return;
                     _progress.Visibility = ViewStates.Gone;
                     _feedbackText.SetText
                         (
                          outcome.IsOk
                              ? ResourceConstant.String.chat_plugin_quick_feedback_refreshed
                              : ResourceConstant.String.chat_plugin_quick_feedback_failed
                         );
                 }
                );
        }
        catch (OperationCanceledException)
        {
            // 取消时保持现状。
        }
        catch (Exception)
        {
            // 切换插件后旧 ViewModel / 网关可能已被释放，忽略这类迟到异常，避免未观察任务异常。
        }
        finally
        {
            // ConfigureAwait(false) 之后可能不在 UI 线程：恢复按钮必须切回主线程，避免跨线程操作视图。
            Activity?.RunOnUiThread
                (() =>
                 {
                     if (Volatile.Read(ref _destroyed) != 0 || ct.IsCancellationRequested) return;
                     if (!ReferenceEquals(_viewModel, viewModel)) return;
                     _refreshButton.Enabled = true;
                 }
                );
        }
    }

    private void OpenFullPanelAndDismiss(string? tabId)
    {
        if (_activePackage is null) return;

        var context = Context;
        if (context is not null)
            StartActivity(PluginSduiActivity.CreateIntent(context, _activePackage, _activeVersion, tabId));
        DismissAllowingStateLoss();
    }

    // ---------- 表单 ----------

    private void SyncPendingForm(PluginSduiUiState state)
    {
        var pending = state.PendingFormRequest;
        if (pending is not null && ReferenceEquals(pending, _shownFormRequest))
        {
            _formDialog?.ApplyFieldErrors(state.FormFieldErrors);
            return;
        }

        if (pending is null) return;

        _formDialog?.Dispose();
        _formDialog = null;
        _shownFormRequest = pending;
        _formDialog = PluginSduiFormDialog.Show
            (
             RequireContext(),
             pending,
             values => _viewModel.SubmitFormAsync(pending, values, _loadCts?.Token ?? CancellationToken.None),
             () => HandleFormDismissed(pending)
            );
        _formDialog.ApplyFieldErrors(state.FormFieldErrors);
    }

    private void HandleFormDismissed(PendingSduiFormRequest request)
    {
        if (!ReferenceEquals(_shownFormRequest, request)) return;

        _shownFormRequest = null;
        _formDialog = null;
        _viewModel.DismissPendingForm();
    }

    // ---------- IPluginSduiAdapterCallbacks ----------

    public void OnAction(string actionId, JsonElement? item)
    {
        if (string.Equals(actionId, PluginProbeCoordinator.RetryActionId, StringComparison.Ordinal))
        {
            _ = _viewModel.RetryProbeAsync();
            return;
        }

        _ = _viewModel.InvokeButtonActionAsync(actionId, item);
    }

    public void OnSegmentedChanged(string stateKey, string value, string? onChangeActionId)
    {
        _ = _viewModel.SelectSegmentedValueAsync(stateKey, value, onChangeActionId);
    }

    public void OnExternalLink(string url)
    {
        PluginBrowserDialogs.ConfirmAndOpenExternalHttpsUrl(RequireContext(), _root, url);
    }

    public void OnConfigBoolean(string settingsNamespace, PluginConfigFieldView field, bool value)
    {
        _ = _viewModel.SaveSettingsBridgeFieldAsync(settingsNamespace, field, value ? "true" : "false");
    }

    /// <summary>
    ///     配置项的编辑/选择/重置沿用完整面板的安全实现（<c>SecretInputProtection</c> 与 IME 修复都在那里），
    ///     弹层不重复实现一套，避免安全能力被简化或分叉。
    /// </summary>
    public void OnConfigEdit(string settingsNamespace, PluginConfigFieldView field) =>
        OpenFullPanelAndDismiss(_viewModel.State.ActiveTabId);

    public void OnConfigSelect(string settingsNamespace, PluginConfigFieldView field) =>
        OpenFullPanelAndDismiss(_viewModel.State.ActiveTabId);

    public void OnConfigReset(string settingsNamespace, PluginConfigFieldView field) =>
        OpenFullPanelAndDismiss(_viewModel.State.ActiveTabId);

    public void OnOpenSettingsTab(string tabId) => _viewModel.SelectTab(tabId);
}
