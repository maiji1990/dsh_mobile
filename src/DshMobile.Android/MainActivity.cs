#region

using _Microsoft.Android.Resource.Designer;
using Android;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Util;
using Android.Views;
using AndroidX.Activity;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using DshMobile.Agent.Presentation;
using DshMobile.App.Chat;
using DshMobile.App.Chats;
using DshMobile.App.Files;
using DshMobile.App.Inbox;
using DshMobile.App.LocalNetwork;
using DshMobile.App.More;
using DshMobile.App.Ui;
using DshMobile.Core.Ui;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Button;
using Google.Android.Material.Navigation;
using Google.Android.Material.NavigationRail;
using ActivityFlags = Android.Content.ActivityFlags;
using Fragment = AndroidX.Fragment.App.Fragment;

#endregion

namespace DshMobile.App;

/// <summary>
///     App shell (ADR-0021 + N-06-02 / N-06-03 + PR-09 N-09-01):
///     会话、工作区与更多三栏采用 Material 3 底栏或 600dp 侧边 NavigationRailView，默认进入原生会话列表；
///     顶部展示跨会话待办收件箱横幅并在 <c>nav_chats</c> 实时显示待办角标，支持从聊天工具卡直达工作区预览/Diff。
/// </summary>
[Activity
    (
        Label = "@string/app_name",
        MainLauncher = true,
        Exported = true,
        LaunchMode = LaunchMode.SingleTop,
        // Width changes update the navigation layout without recreating the current tab.
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
                             | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
        WindowSoftInputMode = SoftInput.AdjustResize
    )]
public sealed class MainActivity : AppCompatActivity
{
    public const string ExtraNavTab = "main.extra.nav_tab";
    public const string ExtraWorkspacePath = "main.extra.workspace_path";
    public const string ExtraOpenGitDiff = "main.extra.open_git_diff";

    private const string TabKey = "navigation.tab.tag";

    /// <summary>Material 3 window size class "medium": from here on the rail replaces the bottom bar.</summary>
    private const int RailMinWidthDp = 600;

    /// <summary>UI-S6：宽屏双栏左侧会话列表的目标宽度。</summary>
    private const float ChatListPaneWidthDp = 340f;

    /// <summary>UI-S6：嵌入右栏的 <see cref="ChatFragment" /> 固定 tag，保证宽窄切换时无重复实例。</summary>
    private const string DetailChatTag = "main.chat.detail";

    private static readonly (int Id, string Tag)[] Tabs =
    [
        (ResourceConstant.Id.nav_chats, "chats"),
        (ResourceConstant.Id.nav_files, "files"),
        (ResourceConstant.Id.nav_more, "more")
    ];

    private BottomNavigationView _bar = null!;
    private View _barDivider = null!;
    private View _detailDivider = null!;
    private View _detailEmpty = null!;
    private View _detailPane = null!;
    private string? _detailSessionId;
    private bool _imeVisible;
    private View _inboxBanner = null!;
    private TextView _inboxBannerText = null!;
    private int _inboxRenderPosted;

    private bool _networkColdStart = true;
    private NavigationRailView _rail = null!;
    private View _railDivider = null!;
    private View _root = null!;

    /// <summary>程序化同步底部导航栏与侧轨选中态时抑制递归的 ItemSelected 回调。</summary>
    private bool _switchingTabs;

    private int _tab = ResourceConstant.Id.nav_chats;
    private FrameLayout _tabContent = null!;

    /// <summary>Polish-P3：窄屏隐藏底部 3-Tab，子页据此显示返回首页箭头；宽屏保留侧轨双栏。</summary>
    public bool IsWideLayout { get; private set; }

    /// <summary>UI-S6：当前是否处于「宽屏 + 会话页签」的列表-详情双栏模式。</summary>
    public bool IsWideChatsDualPane => IsWideLayout && !_webOwner && _tab == ResourceConstant.Id.nav_chats;
    private bool _webOwner;
    private bool _immersiveWebReady;
    private long _lastBackExitHintElapsedMs;
    private bool _listening;

    /// <summary>当前是否处于「DSH 正常运行且官方界面就绪」的沉浸式全屏状态。</summary>
    private bool IsImmersiveWebChromeActive => _webOwner && _tab == ResourceConstant.Id.nav_chats && _immersiveWebReady;

    /// <summary>由对话页同步官方界面就绪状态，控制 DSH 正常运行时自动隐藏底部三栏、异常或停机时立即恢复。</summary>
    internal void SetImmersiveWebReady(bool ready)
    {
        if (_immersiveWebReady == ready) return;
        _immersiveWebReady = ready;
        UpdateNavigationChromeVisibility();
    }
    private static WeakReference<MainActivity>? _foregroundActivity;

    internal static MainActivity? ForegroundActivity =>
        _foregroundActivity is { } reference && reference.TryGetTarget(out var activity) &&
        !activity.IsFinishing && !activity.IsDestroyed
            ? activity
            : null;

    /// <summary>构造从原生聊天等页面直达工作区文件预览或 Git Diff 的 Intent（N-06-02）。</summary>
    public static Intent CreateWorkspaceIntent(Context context, string relativePath, bool openGitDiff)
    {
        return new Intent(context, typeof(MainActivity))
              .AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop)
              .PutExtra(ExtraNavTab, ResourceConstant.Id.nav_files)
              .PutExtra(ExtraWorkspacePath, relativePath)
              .PutExtra(ExtraOpenGitDiff, openGitDiff);
    }

    /// <summary>
    ///     Polish-P3：公开的轻量导航入口。首页设置图标切到 MoreFragment、底部工作区胶囊切到 FilesFragment，
    ///     以及返回键/深链都走这里，保持底部占位导航与可见侧轨的选中态一致。
    /// </summary>
    public void OpenTab(int navId)
    {
        var target = Tabs.Any(t => t.Id == navId) ? navId : ResourceConstant.Id.nav_chats;
        if (_tab != target) Show(target);
        SelectNav(target);
    }

    internal FilesFragment? EnsureFilesTabVisible(string? relativePath = null, bool preferDiff = false)
    {
        OpenTab(ResourceConstant.Id.nav_files);
        var files = SupportFragmentManager.FindFragmentByTag("files") as FilesFragment;
        if (files is not null && !string.IsNullOrWhiteSpace(relativePath))
            files.OpenWorkspaceTarget(relativePath, preferDiff);
        return files;
    }

#if DSH_PORTAL_LAB
    internal void OpenOfficialChat(bool reload = false)
    {
        if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return;
        if (reload) ReleaseOfficialChat();
        if (_tab != ResourceConstant.Id.nav_chats) OpenTab(ResourceConstant.Id.nav_chats);
        if (Current() is ChatsFragment chats) chats.EnsureChatVisible();
    }

    internal void ReleaseOfficialChat() =>
        (SupportFragmentManager.FindFragmentByTag("chats") as ChatsFragment)?.ReleaseChat();
#endif

    /// <summary>宿主桥接触发官方对话重载确认弹窗；用户确认后才重载，取消则不改变当前会话。</summary>
    internal bool TriggerOfficialChatReloadFromBridge()
    {
#if DSH_PORTAL_LAB
        if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return false;
        var bridge = DshMobileApplication.Current.Bridge;
        if (!bridge.BrowserSelected || bridge.IsBusy || !bridge.CanOpenLocalWebUiPortal) return false;
        new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(this)
            .SetTitle(ResourceConstant.String.web_inline_reload)!
            .SetMessage(ResourceConstant.String.web_inline_reload_warning)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton(ResourceConstant.String.web_inline_reload, (_, _) =>
            {
                var current = DshMobileApplication.Current.Bridge;
                if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return;
                if (!current.BrowserSelected || current.IsBusy || !current.CanOpenLocalWebUiPortal) return;
                OpenOfficialChat(reload: true);
            }).Show();
        return true;
#else
        return false;
#endif
    }

    /// <summary>同步两个导航控件的选中态；底部栏在窄屏仅作为不可见状态载体，不参与布局高度。</summary>
    private void SelectNav(int id)
    {
        _switchingTabs = true;
        try
        {
            foreach (var nav in new NavigationBarView[] { _bar, _rail })
                if (nav.SelectedItemId != id)
                    nav.SelectedItemId = id;
        }
        finally
        {
            _switchingTabs = false;
        }
    }

    /// <summary>
    ///     UI-S6：在右栏加载或切换会话。已有同类（本地/远程）聊天实例时直接复用并跳转，
    ///     否则在固定的 <see cref="DetailChatTag" /> 上替换为新实例，避免重复 Fragment。
    /// </summary>
    public void OpenChatInDetailPane(string sessionId, bool isRemote, string? focusEventId)
    {
        if (!IsWideChatsDualPane) return;

        if (SupportFragmentManager.FindFragmentByTag(DetailChatTag) is ChatFragment existing
         && existing.IsRemote == isRemote)
        {
            _detailSessionId = sessionId;
            existing.NavigateToSession(sessionId, focusEventId);
            _detailEmpty.Visibility = ViewStates.Gone;
            return;
        }

        _detailSessionId = sessionId;
        var args = new Bundle();
        args.PutString(ChatActivity.ExtraSessionId, sessionId);
        if (!string.IsNullOrWhiteSpace(focusEventId)) args.PutString(ChatActivity.ExtraFocusEventId, focusEventId);
        if (isRemote) args.PutBoolean(ChatActivity.ExtraIsRemote, true);
        args.PutBoolean(ChatActivity.ExtraEmbeddedInPane, true);

        var fragment = new ChatFragment { Arguments = args };
        SupportFragmentManager
           .BeginTransaction()
           .Replace(ResourceConstant.Id.main_detail_container, fragment, DetailChatTag)
           .SetReorderingAllowed(true)
           .Commit();
        _detailEmpty.Visibility = ViewStates.Gone;
    }

    /// <summary>当右栏正展示的会话被归档或删除时自动移除嵌入式详情，避免右栏悬空展示已移除会话。</summary>
    public void CloseDetailChatIfMatches(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)
         || string.Equals(_detailSessionId, sessionId, StringComparison.Ordinal))
            RemoveDetailChat();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        var savedTab = SavedTab(savedInstanceState);
        // Previous versions saved a numeric tab ID and can contain the removed terminal tab in FragmentManager state.
        base.OnCreate(savedTab.HasValue ? savedInstanceState : null);
        Edges.Enable(Window!);
        SetContentView(ResourceConstant.Layout.activity_main);
        _bar = FindViewById<BottomNavigationView>(ResourceConstant.Id.bottom_nav)!;
        _barDivider = FindViewById(ResourceConstant.Id.bottom_nav_divider)!;
        _rail = FindViewById<NavigationRailView>(ResourceConstant.Id.nav_rail)!;
        _railDivider = FindViewById(ResourceConstant.Id.nav_rail_divider)!;
        _inboxBanner = FindViewById(ResourceConstant.Id.main_inbox_banner)!;
        _inboxBannerText = FindViewById<TextView>(ResourceConstant.Id.main_inbox_banner_text)!;
        _tabContent = FindViewById<FrameLayout>(ResourceConstant.Id.tab_content)!;
        _detailPane = FindViewById(ResourceConstant.Id.main_detail_pane)!;
        _detailDivider = FindViewById(ResourceConstant.Id.main_detail_divider)!;
        _detailEmpty = FindViewById(ResourceConstant.Id.main_detail_empty)!;
        var inboxBtn = FindViewById<MaterialButton>(ResourceConstant.Id.main_inbox_banner_btn)!;
        _inboxBanner.Click += (_, _) => OpenInboxSheet();
        inboxBtn.Click += (_, _) => OpenInboxSheet();
        var content = FindViewById(ResourceConstant.Id.tab_content)!;
        _root = FindViewById(ResourceConstant.Id.screen_root)!;
        ViewCompat.SetOnApplyWindowInsetsListener
            (
             _root, new Edges.Listener
                 ((v, insets) =>
                  {
                      var bars = insets.GetInsets
                          (WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout())!;
                      var ime = Edges.ImeVisible(insets);
                      _imeVisible = ime;
                      // 统一由 SafeAreaImePolicy 计算单层避让：键盘弹起时根布局不叠加底栏、tab_content 承担 max(底栏, IME)，
                      // 避免停靠键盘双扣，也避免悬浮键盘（imeBottom < bars.Bottom 或为 0）时内容区跌入导航栏/手势条区域。
                      var layout = SafeAreaImePolicy.ComputeShellInsets
                          (bars.Left, bars.Top, bars.Right, bars.Bottom, insets.GetInsets(WindowInsetsCompat.Type.Ime())!.Bottom, ime, hostConsumesIme: true);
                      v.SetPadding(layout.RootLeft, layout.RootTop, layout.RootRight, layout.RootBottom);
                      UpdateNavigationChromeVisibility();
                      content.SetPadding(0, 0, 0, layout.ContentBottom);
                      return insets;
                  }
                 )
            );

        _tab = savedTab ?? ResourceConstant.Id.nav_chats;
        foreach (var nav in new NavigationBarView[] { _bar, _rail })
        {
            nav.ItemSelected += (_, e) =>
            {
                e.Handled = true;
                if (_switchingTabs) return;
                Show(e.Item.ItemId);
            };
            nav.ItemReselected += (_, e) => (Current() as ITabRoot)?.OnReselected();
        }

        _webOwner = DshMobileApplication.Current.Bridge.BrowserSelected;
        ApplyWidth(Resources!.Configuration!);
        Show(_tab);
        SelectNav(_tab);
        if (savedInstanceState is null) ApplyNavigationIntent(Intent);

        OnBackPressedDispatcher.AddCallback(this, new BackCallback(this));

        // The foreground-service notification is only visible with this permission (Android 13+). The user answers the
        // system dialog; the service runs either way, so a denial is not an error.
        if (savedInstanceState is null && OperatingSystem.IsAndroidVersionAtLeast(33)
                                       && CheckSelfPermission
                                              (Manifest.Permission.PostNotifications) != Permission.Granted)
            RequestPermissions([Manifest.Permission.PostNotifications], 1);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent is not null)
        {
            Intent = intent;
            ApplyNavigationIntent(intent);
        }
    }

    protected override void OnStart()
    {
        base.OnStart();
        // ADR-0040: probe after the first frame only; force on the process' first OnStart, TTL afterwards.
        var bridge = DshMobileApplication.Current.Bridge;
        var coldStart = _networkColdStart;
        _networkColdStart = false;
        _ = bridge.RefreshNetworkAsync(coldStart, coldStart ? "cold-start" : "foreground");
        bridge.Changed += OnOwnerChanged;
        UpdateOwner();
        // ADR-0029: 回到前台时按节流间隔静默检查签名通道清单（仅只读拉取清单，不下载不安装）。
        if (UiPrefs.ShouldAutoCheckUpdates(this, DateTimeOffset.UtcNow))
        {
            var channel = UiPrefs.UpdateChannel(this);
            _ = DshMobileApplication.Current.Bridge.RunAutoUpdateCheckAsync
                (
                 channel,
                 () => UiPrefs.SetLastAutoCheckUtcMs(this, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                );
        }

        // ADR-0031: 到前台时按用户开关与电源约束静默预热 DSH，让点击「启动 DSH」落在已就绪或接近就绪的宿主上。
        _ = TryEagerWarmupAsync();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _foregroundActivity = new WeakReference<MainActivity>(this);
    }

    protected override void OnPause()
    {
        if (_foregroundActivity is { } reference && reference.TryGetTarget(out var current) &&
            ReferenceEquals(current, this))
            _foregroundActivity = null;
        base.OnPause();
    }

    private void OnOwnerChanged(object? sender, EventArgs args)
    {
        if (_webOwner != DshMobileApplication.Current.Bridge.BrowserSelected)
            RunOnUiThread(() =>
            {
                if (!IsDestroyed && !IsFinishing && _ownerActive) UpdateOwner();
            });
    }

    private bool _ownerActive;
    private void UpdateOwner()
    {
        _ownerActive = true;
        var bridge = DshMobileApplication.Current.Bridge;
        var changed = _webOwner != bridge.BrowserSelected;
        _webOwner = bridge.BrowserSelected;
        if (!_webOwner) _immersiveWebReady = false;
        ListenToNative(!_webOwner);
        if (changed) ApplyChatPanes();
        UpdateNavigationChromeVisibility();
        RenderInbox(bridge.Agent.Inbox.State);
    }

    private void ListenToNative(bool enabled)
    {
        if (_listening == enabled) return;
        _listening = enabled;
        var agent = DshMobileApplication.Current.Bridge.Agent;
        if (enabled)
        {
            agent.Inbox.StateChanged += OnInboxStateChanged;
            agent.Sessions.SessionArchivedOrRemoved += OnSessionArchivedOrRemoved;
        }
        else
        {
            agent.Inbox.StateChanged -= OnInboxStateChanged;
            agent.Sessions.SessionArchivedOrRemoved -= OnSessionArchivedOrRemoved;
        }
    }

    protected override void OnStop()
    {
        _ownerActive = false;
        DshMobileApplication.Current.Bridge.Changed -= OnOwnerChanged;
        ListenToNative(false);
        base.OnStop();
    }

    private void OnSessionArchivedOrRemoved(string sessionId)
    {
        RunOnUiThread(() => CloseDetailChatIfMatches(sessionId));
    }

    private void OnInboxStateChanged(InboxUiState state)
    {
        if (Interlocked.Exchange(ref _inboxRenderPosted, 1) == 0)
            RunOnUiThread
                (() =>
                 {
                     Volatile.Write(ref _inboxRenderPosted, 0);
                     RenderInbox(DshMobileApplication.Current.Bridge.Agent.Inbox.State);
                 }
                );
    }

    private void RenderInbox(InboxUiState state)
    {
        if (!_webOwner && state.TotalCount > 0)
        {
            _inboxBanner.Visibility = ViewStates.Visible;
            _inboxBannerText.Text = Rows.Fmt
                (
                 this, ResourceConstant.String.inbox_banner_fmt, state.TotalCount, state.ApprovalCount,
                 state.QuestionCount
                );
        }
        else
        {
            _inboxBanner.Visibility = ViewStates.Gone;
        }

        foreach (var nav in new NavigationBarView[] { _bar, _rail })
            if (!_webOwner && state.TotalCount > 0)
            {
                var badge = nav.GetOrCreateBadge(ResourceConstant.Id.nav_chats);
                badge.SetVisible(true);
                badge.Number = state.TotalCount;
            }
            else
            {
                nav.RemoveBadge(ResourceConstant.Id.nav_chats);
            }
    }

    private void OpenInboxSheet()
    {
        if (SupportFragmentManager.FindFragmentByTag(InboxBottomSheet.SheetTag) is null)
            new InboxBottomSheet().Show(SupportFragmentManager, InboxBottomSheet.SheetTag);
    }

    private void ApplyNavigationIntent(Intent? intent)
    {
        if (intent is null) return;
        var targetTab = intent.GetIntExtra(ExtraNavTab, 0);
        if (Tabs.Any(t => t.Id == targetTab)) OpenTab(targetTab);
        var workspacePath = intent.GetStringExtra(ExtraWorkspacePath);
        if (!string.IsNullOrWhiteSpace(workspacePath) &&
            SupportFragmentManager.FindFragmentByTag("files") is FilesFragment files)
        {
            var openDiff = intent.GetBooleanExtra(ExtraOpenGitDiff, false);
            files.OpenWorkspaceTarget(workspacePath, openDiff);
        }
    }

    /// <summary>
    ///     5A：预热只做一次决策（开关 / 用户已停止 / 忙 / 运行层未就绪 / 低电量 / 省电 / 温控），失败只写操作日志。
    ///     静默预热不经过局域网权限门禁（该门禁只在手动启动/远程页触发），因此不会弹出打断用户的系统对话框。
    /// </summary>
    private async Task TryEagerWarmupAsync()
    {
        var enabled = UiPrefs.EagerWarmupEnabled(this);
        if (!enabled) return;
        var (lowBattery, powerSave) = UiPrefs.WarmupPower(this);
        try
        {
            await DshMobileApplication.Current.Bridge.TryWarmupAsync(enabled, lowBattery, powerSave).ConfigureAwait
                (false);
        }
        catch (Exception e)
        {
            Log.Warn("DshMobile", "eager warmup failed: " + e.GetType().Name);
        }
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        ApplyWidth(newConfig);
    }

    /// <summary>ADR-0032: the LAN permission request is answered here; the gate lives in <see cref="LocalNetworkAccess" />.</summary>
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        LocalNetworkAccess.OnRequestResult(requestCode, grantResults);
    }

    /// <summary>按窗口宽度切换稳固底部导航栏（窄屏）与左侧导航轨（宽屏），并重新应用系统栏内边距。</summary>
    private void ApplyWidth(Configuration config)
    {
        IsWideLayout = config.ScreenWidthDp >= RailMinWidthDp;
        UpdateNavigationChromeVisibility();
        SelectNav(_tab);
        ApplyChatPanes();
        NotifyShellWidth();
        ViewCompat.RequestApplyInsets(_root);
    }

    private void UpdateNavigationChromeVisibility()
    {
        var chrome = SafeAreaImePolicy.ComputeNavigationChromeVisibility(
            IsWideLayout, _imeVisible, IsImmersiveWebChromeActive);
        var bottomState = chrome.ShowBottomBar ? ViewStates.Visible : ViewStates.Gone;
        var railState = chrome.ShowSideRail ? ViewStates.Visible : ViewStates.Gone;
        _bar.Visibility = bottomState;
        _barDivider.Visibility = bottomState;
        _rail.Visibility = railState;
        _railDivider.Visibility = railState;
    }

    /// <summary>Polish-P3：把宽窄变化广播给已存在的页签，让子页顶栏返回箭头与会话页悬浮工作区条即时切换。</summary>
    private void NotifyShellWidth()
    {
        foreach (var (_, tag) in Tabs)
            if (SupportFragmentManager.FindFragmentByTag(tag) is ITabRoot root)
                root.OnShellWidthChanged(IsWideLayout);
    }

    /// <summary>
    ///     UI-S6：只在宽屏 + 会话页签启用双栏；离开双栏（窄屏或切到文件/更多）即移除右栏聊天实例，
    ///     防止同一个会话同时驻留在嵌入式 ChatFragment 与单栏 ChatActivity 中。
    /// </summary>
    private void ApplyChatPanes()
    {
        var dual = IsWideChatsDualPane;
        if (!dual) RemoveDetailChat();

        var lp = (LinearLayout.LayoutParams)_tabContent.LayoutParameters!;
        var width = dual ? Rows.Dp(this, ChatListPaneWidthDp) : 0;
        var weight = dual ? 0f : 1f;
        if (lp.Width != width || Math.Abs(lp.Weight - weight) > 0.001f)
        {
            lp.Width = width;
            lp.Weight = weight;
            _tabContent.LayoutParameters = lp;
        }

        _detailDivider.Visibility = dual ? ViewStates.Visible : ViewStates.Gone;
        _detailPane.Visibility = dual ? ViewStates.Visible : ViewStates.Gone;
        UpdateDetailEmptyState();
    }

    private void UpdateDetailEmptyState()
    {
        _detailEmpty.Visibility = SupportFragmentManager.FindFragmentByTag(DetailChatTag) is null
                                      ? ViewStates.Visible
                                      : ViewStates.Gone;
    }

    private void RemoveDetailChat()
    {
        _detailSessionId = null;
        if (SupportFragmentManager.FindFragmentByTag(DetailChatTag) is not { } detail)
        {
            _detailEmpty.Visibility = ViewStates.Visible;
            return;
        }

        SupportFragmentManager.BeginTransaction().Remove(detail).CommitNowAllowingStateLoss();
        _detailEmpty.Visibility = ViewStates.Visible;
    }

    /// <summary>返回键优先关闭右栏详情，再交给页签自身处理，最后才退出应用。</summary>
    private bool CloseDetailPane()
    {
        if (SupportFragmentManager.FindFragmentByTag(DetailChatTag) is null) return false;
        RemoveDetailChat();
        return true;
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutString(TabKey, Tabs.First(tab => tab.Id == _tab).Tag);
    }

    protected override void OnRestoreInstanceState(Bundle savedInstanceState)
    {
        if (SavedTab(savedInstanceState).HasValue) base.OnRestoreInstanceState(savedInstanceState);
    }

    private static int? SavedTab(Bundle? state)
    {
        var tag = state?.GetString(TabKey);
        return Tabs.Where(tab => tab.Tag == tag).Select(tab => (int?)tab.Id).FirstOrDefault();
    }

    private void Show(int id)
    {
        var fm = SupportFragmentManager;
        var tx = fm.BeginTransaction();
        if (fm.FindFragmentByTag("home") is { } removedHome)
            // 升级覆盖安装保留状态时若残留旧 "home" 栈标签，统一安全清理避免异常。
            tx.Remove(removedHome);
        foreach (var (tabId, tag) in Tabs)
        {
            var f = fm.FindFragmentByTag(tag);
            if (tabId == id)
            {
                if (f is null)
                    tx.Add(ResourceConstant.Id.tab_content, Create(tabId), tag);
                else
                    tx.Show(f);
            }
            else if (f is not null && !f.IsHidden)
            {
                tx.Hide(f);
            }
        }

        tx.SetReorderingAllowed(true);
        tx.CommitNow();
        _tab = id;
        ApplyChatPanes();
        UpdateNavigationChromeVisibility();
        // 保持不可见的底部状态载体与可见侧轨同步到同一页签。
        SelectNav(id);
        (fm.FindFragmentByTag(Tabs.First(t => t.Id == id).Tag) as ITabRoot)?.OnShellWidthChanged(IsWideLayout);
    }

    private static Fragment Create(int id)
    {
        return id switch
               {
                   _ when id == ResourceConstant.Id.nav_files => new FilesFragment(),
                   _ when id == ResourceConstant.Id.nav_more  => new MoreFragment(),
                   _                                          => new ChatsFragment()
               };
    }

    private Fragment? Current()
    {
        return SupportFragmentManager.FindFragmentByTag(Tabs.First(t => t.Id == _tab).Tag);
    }

    /// <summary>Back: the tab's own back first (a folder up), then back to Chats, then out of the app.</summary>
    private sealed class BackCallback(MainActivity owner) : OnBackPressedCallback(true)
    {
        public override void HandleOnBackPressed()
        {
            if (owner.IsWideLayout && owner._tab == ResourceConstant.Id.nav_chats && owner.CloseDetailPane())
            {
                owner._lastBackExitHintElapsedMs = 0;
                return;
            }
            if ((owner.Current() as ITabRoot)?.OnBack() == true)
            {
                owner._lastBackExitHintElapsedMs = 0;
                return;
            }
            if (owner._tab != ResourceConstant.Id.nav_chats)
            {
                owner._lastBackExitHintElapsedMs = 0;
                // Polish-P3：窄屏子页返回首页同样走 OpenTab，保证底部状态载体与侧轨同步且无残影。
                owner.OpenTab(ResourceConstant.Id.nav_chats);
                return;
            }

            // 沉浸式 DSH 主对话页无浮层可退时，启用「再按一次返回桌面」防边缘侧滑误退；
            // 二次确认通过 MoveTaskToBack 移至后台，保留运行中的 DSH 与页面实例。
            if (owner.IsImmersiveWebChromeActive)
            {
                var now = Android.OS.SystemClock.ElapsedRealtime();
                if (!SafeAreaImePolicy.ShouldExitOnSecondBack(now, owner._lastBackExitHintElapsedMs))
                {
                    owner._lastBackExitHintElapsedMs = now;
                    Toast.MakeText(owner, "再按一次返回桌面", ToastLength.Short)?.Show();
                    return;
                }

                owner._lastBackExitHintElapsedMs = 0;
                owner.MoveTaskToBack(true);
                return;
            }

            Enabled = false;
            owner.OnBackPressedDispatcher.OnBackPressed();
            Enabled = true;
        }
    }
}

/// <summary>A tab fragment's hooks into the shell.</summary>
public interface ITabRoot
{
    /// <summary>Handles back inside the tab (e.g. a folder up); false lets the shell handle it.</summary>
    bool OnBack()
    {
        return false;
    }

    /// <summary>The tab's item was tapped again (scroll to top, refresh, …).</summary>
    void OnReselected()
    {
    }

    /// <summary>Polish-P3：窄屏 / 宽屏切换时同步子页顶栏返回箭头与首页悬浮工作区条。</summary>
    void OnShellWidthChanged(bool wide)
    {
    }
}
