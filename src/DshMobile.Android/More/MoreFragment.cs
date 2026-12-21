#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using AndroidX.Core.Content;
using AndroidX.Core.Widget;
using DshMobile.Agent.Presentation;
using DshMobile.App.Automation;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Bridge;
using DshMobile.App.Chats;
using DshMobile.App.Credentials;
using DshMobile.App.Developer;
using DshMobile.App.Inbox;
using DshMobile.App.Network;
using DshMobile.App.Plugins;
using DshMobile.App.Remote;
using DshMobile.App.RuntimeUi;
using DshMobile.App.Terminal;
using DshMobile.App.Ui;
using DshMobile.Application.Ui;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Updates;
using Google.Android.Material.AppBar;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Fragment = AndroidX.Fragment.App.Fragment;

#endregion

namespace DshMobile.App.More;

/// <summary>
///     More 标签页（ADR-0021 / UI Slice 4 / UI-S6）：
///     全 XML 化声明（<c>fragment_more.xml</c> + <c>view_setting_*_row</c>），顶部由大块概览卡压缩为
///     单行运行摘要条（状态圆点 + 本机/远程摘要 + 紧凑控制按钮），点击直接拉起宿主快速控制抽屉；
///     顶栏按待办数量显示跨会话收件箱入口，并将其余设置行副标题收敛到 1~2 行。
/// </summary>
public sealed class MoreFragment : Fragment, ITabRoot, HostQuickControlBottomSheet.IHost
{
    private BridgeHost _bridge = null!;
    private View _developerDivider = null!;
    private IMenuItem? _inboxMenuItem;
    private LinearProgressIndicator _progress = null!;
    private int _renderPosted;
    private View _rowAppearance = null!;
    private View _rowAutomation = null!;

    private View _rowCredentials = null!;
    private View _rowDeveloper = null!;
    private View _rowRemote = null!;
    private View _rowRuntime = null!;
    private View _rowUpdates = null!;
    private View _openWebUiDivider = null!;
    private View _rowOpenWebUi = null!;
    private View _rowWebUiCompat = null!;
    private MaterialSwitch _webUiCompatSwitch = null!;
    private MaterialSwitch _browserSwitch = null!;
    private View _browserRow = null!;
    private bool _syncingBrowser;
    private NestedScrollView _scroll = null!;
    private TextView _statusDetail = null!;
    private ImageView _statusDot = null!;
    private TextView _statusTitle = null!;
    private View _summaryStrip = null!;
    private Toast? _toast;
    private MaterialToolbar _toolbar = null!;

    /// <summary>程序化同步兼容模式开关时抑制 CheckedChange，避免误触发二次确认弹窗。</summary>
    private bool _syncingWebUiCompatSwitch;

    private int _versionTaps;
    private MaterialSwitch _warmupSwitch = null!;

    public void OnHostQuickAction(HomeAction action)
    {
        HostQuickControlSupport.Run(this, _bridge, action);
    }

    public void OnHostQuickOpenRemote()
    {
        Open(typeof(RemoteActivity));
    }

    public void OnHostQuickOpenRuntime()
    {
        Open(typeof(RuntimeActivity));
    }

    public void OnHostQuickOpenCredentials()
    {
        Open(typeof(CredentialsActivity));
    }

    public void OnHostQuickCancelUpdate()
    {
        _bridge.CancelUpdate();
    }

    /// <summary>再次点击「更多」页签时平滑回到顶部。</summary>
    public void OnReselected()
    {
        if (View is not null) _scroll.SmoothScrollTo(0, 0);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.fragment_more, container, false)!;
        _bridge = DshMobileApplication.Current.Bridge;

        _toolbar = view.FindViewById<MaterialToolbar>(ResourceConstant.Id.more_toolbar)!;
        _toolbar.NavigationIcon = null;
        _inboxMenuItem = _toolbar.Menu?.FindItem(ResourceConstant.Id.more_menu_inbox);
        _inboxMenuItem?.SetVisible(false);
        _toolbar.MenuItemClick += (_, e) =>
        {
            if (e.Item?.ItemId == ResourceConstant.Id.more_menu_inbox) OpenInboxSheet();
        };

        _progress = view.FindViewById<LinearProgressIndicator>(ResourceConstant.Id.more_progress)!;
        _summaryStrip = view.FindViewById(ResourceConstant.Id.more_summary_strip)!;
        _summaryStrip.Click += (_, _) => OpenHostQuickControl();
        _statusDot = view.FindViewById<ImageView>(ResourceConstant.Id.more_status_dot)!;
        _statusTitle = view.FindViewById<TextView>(ResourceConstant.Id.more_status_title)!;
        _statusDetail = view.FindViewById<TextView>(ResourceConstant.Id.more_status_detail)!;
        view.FindViewById<MaterialButton>(ResourceConstant.Id.more_summary_action)!.Click +=
            (_, _) => OpenHostQuickControl();

        var ctx = RequireContext();
        _rowCredentials = view.FindViewById(ResourceConstant.Id.more_row_credentials)!;
        Rows.BindNavRow
            (
             _rowCredentials, ResourceConstant.Drawable.ic_key, GetString(ResourceConstant.String.more_credentials),
             null, () => Open(typeof(CredentialsActivity))
            );

        var rowPlugins = view.FindViewById(ResourceConstant.Id.more_row_plugins)!;
        Rows.BindNavRow
            (
             rowPlugins, ResourceConstant.Drawable.ic_extension, GetString(ResourceConstant.String.more_plugins),
             null, () => Open(typeof(PluginsActivity))
            );

        // 完整 WebUI 兼容模式：开关状态与 UiPrefs 同步，用户拨动时统一走安全确认与重启流程。
        _rowWebUiCompat = view.FindViewById(ResourceConstant.Id.more_row_webui_compat)!;
        _webUiCompatSwitch = Rows.BindSwitchRow
            (
             _rowWebUiCompat, ResourceConstant.Drawable.ic_open_in_new,
             GetString(ResourceConstant.String.more_webui_compat),
             GetString(ResourceConstant.String.more_webui_compat_sub), UiPrefs.FullWebUiCompatEnabled(ctx),
             OnWebUiCompatSwitchChanged
            );

        Rows.BindSwitchRow(view.FindViewById(ResourceConstant.Id.more_row_web_touch)!,
            ResourceConstant.Drawable.ic_extension, GetString(ResourceConstant.String.web_touch),
            GetString(ResourceConstant.String.web_touch_sub), UiPrefs.WebTouch(ctx),
            enabled => UiPrefs.SetWebTouch(ctx, enabled));
        Rows.BindNavRow(view.FindViewById(ResourceConstant.Id.more_row_sandbox_probe)!,
            ResourceConstant.Drawable.ic_storage, GetString(ResourceConstant.String.sandbox_probe),
            GetString(ResourceConstant.String.sandbox_probe_sub), CheckSandbox);
        _browserRow = view.FindViewById(ResourceConstant.Id.more_row_webui_primary)!;
#if DSH_PORTAL_LAB
        Rows.BindNavRow(view.FindViewById(ResourceConstant.Id.more_row_chat_reload)!,
            ResourceConstant.Drawable.ic_refresh, GetString(ResourceConstant.String.web_inline_reload),
            GetString(ResourceConstant.String.web_inline_reload_sub), ConfirmReload);
        _browserSwitch = Rows.BindSwitchRow(_browserRow, ResourceConstant.Drawable.ic_open_in_new,
            GetString(ResourceConstant.String.web_inline_mode), GetString(ResourceConstant.String.web_inline_mode_sub),
            _bridge.BrowserSelected, ConfirmBrowser);
#else
        _browserSwitch = Rows.BindSwitchRow(_browserRow, ResourceConstant.Drawable.ic_open_in_new,
            GetString(ResourceConstant.String.web_primary), GetString(ResourceConstant.String.web_primary_sub),
            _bridge.BrowserSelected, ConfirmBrowser);
#endif
        _rowOpenWebUi = view.FindViewById(ResourceConstant.Id.more_row_open_webui)!;
        Rows.BindNavRow
            (
             _rowOpenWebUi, ResourceConstant.Drawable.ic_open_in_new, GetString(ResourceConstant.String.more_open_webui),
             null, OpenLocalWebUi
            );
        _openWebUiDivider = view.FindViewById(ResourceConstant.Id.more_open_webui_divider)!;

        _rowAutomation = view.FindViewById(ResourceConstant.Id.more_row_automation)!;
        Rows.BindNavRow
            (
             _rowAutomation, ResourceConstant.Drawable.ic_phone, GetString(ResourceConstant.String.more_automation),
             null, () => Open(typeof(AutomationActivity))
            );

        _rowRemote = view.FindViewById(ResourceConstant.Id.more_row_remote)!;
        Rows.BindNavRow
            (
             _rowRemote, ResourceConstant.Drawable.ic_cloud, GetString(ResourceConstant.String.more_remote),
             null, () => Open(typeof(RemoteActivity))
            );

        var rowNetwork = view.FindViewById(ResourceConstant.Id.more_row_network)!;
        Rows.BindNavRow
            (
             rowNetwork, ResourceConstant.Drawable.ic_lan, GetString(ResourceConstant.String.more_network),
             null, () => Open(typeof(NetworkSettingsActivity))
            );

        var rowTerminal = view.FindViewById(ResourceConstant.Id.more_row_terminal)!;
        Rows.BindNavRow
            (
             rowTerminal, ResourceConstant.Drawable.ic_terminal, GetString(ResourceConstant.String.more_terminal),
             null, () => Open(typeof(TerminalActivity))
            );

        _rowRuntime = view.FindViewById(ResourceConstant.Id.more_row_runtime)!;
        Rows.BindNavRow
            (
             _rowRuntime, ResourceConstant.Drawable.ic_storage, GetString(ResourceConstant.String.more_runtime),
             null, () => Open(typeof(RuntimeActivity))
            );

        var rowWarmup = view.FindViewById(ResourceConstant.Id.more_row_warmup)!;
        // 5A：默认开启的后台预热；保留一句 ≤18 字短副标题，说明可关闭与自动保护。
        _warmupSwitch = Rows.BindSwitchRow
            (
             rowWarmup, ResourceConstant.Drawable.ic_refresh, GetString(ResourceConstant.String.more_warmup),
             GetString(ResourceConstant.String.more_warmup_short_sub), UiPrefs.EagerWarmupEnabled(ctx),
             enabled => UiPrefs.SetEagerWarmupEnabled(ctx, enabled)
            );

        var rowAbout = view.FindViewById(ResourceConstant.Id.more_row_about)!;
        Rows.BindActionRow
            (
             rowAbout, ResourceConstant.Drawable.ic_info, GetString(ResourceConstant.String.more_about),
             Rows.Fmt(ctx, ResourceConstant.String.more_about_sub, AppVersion(ctx)), OnVersionTapped
            );

        // ADR-0049：应用更新入口固定显示当前版本与通道；发现可安装更新时副标题给出目标版本并标出徽标。
        _rowUpdates = view.FindViewById(ResourceConstant.Id.more_row_updates)!;
        Rows.BindNavRow
            (
             _rowUpdates, ResourceConstant.Drawable.ic_download, GetString(ResourceConstant.String.more_updates),
             null, OpenUpdates
            );

        // Polish-P3：外观入口实时显示当前模式，点击弹出清爽对话框选择主题与动态取色。
        _rowAppearance = view.FindViewById(ResourceConstant.Id.more_row_appearance)!;
        Rows.BindNavRow
            (
             _rowAppearance, ResourceConstant.Drawable.ic_palette, GetString(ResourceConstant.String.more_appearance),
             null, ShowAppearanceDialog
            );

        var rowLicenses = view.FindViewById(ResourceConstant.Id.more_row_licenses)!;
        Rows.BindNavRow
            (
             rowLicenses, ResourceConstant.Drawable.ic_article, GetString(ResourceConstant.String.more_licenses),
             null, ShowLicenses
            );

        _developerDivider = view.FindViewById(ResourceConstant.Id.more_developer_divider)!;
        _rowDeveloper = view.FindViewById(ResourceConstant.Id.more_row_developer)!;
        Rows.BindNavRow
            (
             _rowDeveloper, ResourceConstant.Drawable.ic_code, GetString(ResourceConstant.String.developer_title),
             null, () => Open(typeof(DeveloperActivity))
            );

        _scroll = view.FindViewById<NestedScrollView>(ResourceConstant.Id.more_scroll)!;
        if (_scroll.ChildCount > 0) Edges.ClampMaxWidth(_scroll.GetChildAt(0));

        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        _bridge.Changed += OnStateChanged;
        _bridge.Agent.Credentials.StateChanged += OnCredentialsChanged;
        _bridge.Agent.Inbox.StateChanged += OnInboxStateChanged;
        Render();
    }

    public override void OnStop()
    {
        _bridge.Changed -= OnStateChanged;
        _bridge.Agent.Credentials.StateChanged -= OnCredentialsChanged;
        _bridge.Agent.Inbox.StateChanged -= OnInboxStateChanged;
        base.OnStop();
    }

    public override void OnResume()
    {
        base.OnResume();
        if (IsAdded && View is not null)
        {
            _warmupSwitch.Checked = UiPrefs.EagerWarmupEnabled(RequireContext());
            SyncWebUiCompatSwitch();
            Render();
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        ScheduleRender();
    }

    private void OnCredentialsChanged(CredentialsUiState _)
    {
        ScheduleRender();
    }

    private void OnInboxStateChanged(InboxUiState _)
    {
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) == 0)
            Activity?.RunOnUiThread
                (() =>
                 {
                     Volatile.Write(ref _renderPosted, 0);
                     if (IsAdded && View is not null) Render();
                 }
                );
    }

    private void Render()
    {
        var ctx = RequireContext();
        var status = _bridge.Status;
        var busy = _bridge.IsBusy;
        _progress.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;

        var phaseRes = status.Phase switch
                       {
                           HomePhase.NotInstalled => ResourceConstant.String.home_label_not_installed,
                           HomePhase.Starting or HomePhase.WaitingForDsh => ResourceConstant.String.home_label_starting,
                           HomePhase.Ready => ResourceConstant.String.home_label_ready,
                           HomePhase.Stopping => ResourceConstant.String.home_label_stopping,
                           HomePhase.Busy => ResourceConstant.String.home_label_busy,
                           HomePhase.Failed => ResourceConstant.String.home_label_failed,
                           _ => ResourceConstant.String.home_label_stopped
                       };
#if DSH_PORTAL_LAB
        _statusTitle.Text = Rows.Fmt(ctx, ResourceConstant.String.web_inline_control, GetString(phaseRes));
#else
        _statusTitle.Text = Rows.Fmt(ctx, ResourceConstant.String.more_summary_local_fmt, GetString(phaseRes));
#endif

        var version = status.DshVersion;
        var remoteSession = CsRemoteConnection.Session;
        var remoteText = remoteSession is null
                             ? GetString(ResourceConstant.String.more_overview_remote_disconnected)
                             : Rows.Fmt
                                 (
                                  ctx,
                                  ResourceConstant.String.more_overview_remote_connected,
                                  string.IsNullOrWhiteSpace
                                      (remoteSession.Profile.Label)
                                      ? remoteSession.Profile.Host
                                      : remoteSession.Profile.Label
                                 );
        _statusDetail.Text = string.IsNullOrWhiteSpace(version)
                                 ? remoteText
                                 : Rows.Fmt(ctx, ResourceConstant.String.more_summary_detail_fmt, remoteText, version);

        _statusDot.ImageTintList = ColorStateList.ValueOf
            (
             status.Phase == HomePhase.Ready
                 ? new Color(ContextCompat.GetColor(ctx, ResourceConstant.Color.dshm_running))
                 : new Color(Rows.Color(_statusDot, ResourceConstant.Attribute.colorOnSurfaceVariant))
            );

        RenderInboxEntry(_bridge.Agent.Inbox.State);

        // 各分组右侧状态胶囊
        var creds = _bridge.Agent.Credentials.State.Entries;
        if (creds.Count > 0)
        {
            var configuredCount = creds.Count(e => e.Configured);
            Rows.SetBadge
                (
                 _rowCredentials.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
                 configuredCount > 0
                     ? Rows.Fmt(ctx, ResourceConstant.String.more_badge_configured_count, configuredCount)
                     : GetString(ResourceConstant.String.more_badge_unconfigured),
                 configuredCount > 0 ? Rows.BadgeTone.Success : Rows.BadgeTone.Neutral
                );
        }
        else
        {
            Rows.SetBadge(_rowCredentials.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, null);
        }

        var relayOn = CsRelay.Phase is not RelayRuntimePhase.Stopped;
        Rows.SetBadge
            (
             _rowAutomation.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             GetString
                 (
                  relayOn
                      ? ResourceConstant.String.automation_badge_enabled
                      : ResourceConstant.String.automation_relay_off
                 ),
             relayOn ? Rows.BadgeTone.Success : Rows.BadgeTone.Neutral
            );

        var remoteConnected = remoteSession is not null;
        Rows.SetBadge
            (
             _rowRemote.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             GetString
                 (
                  remoteConnected
                      ? ResourceConstant.String.more_badge_connected
                      : ResourceConstant.String.more_badge_disconnected
                 ),
             remoteConnected ? Rows.BadgeTone.Primary : Rows.BadgeTone.Neutral
            );

        Rows.SetBadge
            (
             _rowRuntime.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             string.IsNullOrWhiteSpace(version) ? null : version
            );

        RenderUpdatesEntry(ctx);
        RenderAppearance(ctx);
        RenderWebUiCompatSection(busy);

        var devVisible = UiPrefs.DeveloperEnabled(ctx) ? ViewStates.Visible : ViewStates.Gone;
        _developerDivider.Visibility = devVisible;
        _rowDeveloper.Visibility = devVisible;
    }

    /// <summary>
    ///     ADR-0049：应用更新行显示“当前版本 · 通道”；若本次检查已有可安装的 App 或层更新，
    ///     则改为“可更新至目标版本”并显示“有更新”徽标，点击跳转运行环境页的在线更新卡片。
    /// </summary>
    private void RenderUpdatesEntry(Context ctx)
    {
        var channel = UiPrefs.UpdateChannel(ctx);
        var channelLabel = GetString
            (
             channel == "preview"
                 ? ResourceConstant.String.update_channel_preview_label
                 : ResourceConstant.String.update_channel_stable_label
            );
        var plan = _bridge.LastCheck is { Ok: true } check && _bridge.LastCheckChannel == channel
                       ? UpdatePlanner.Plan(check.Choices)
                       : null;

        var subtitle = plan is { HasWork: true }
                           ? Rows.Fmt
                               (
                                ctx, ResourceConstant.String.more_updates_target_fmt,
                                plan.App is { } app ? app.Version : UpdateUi.DescribeLayerPlan(plan), channelLabel
                               )
                           : Rows.Fmt
                               (
                                ctx, ResourceConstant.String.more_updates_sub_fmt, AppVersion(ctx), channelLabel
                               );

        Rows.SetRowSubtitle(_rowUpdates, subtitle);
        Rows.SetBadge
            (
             _rowUpdates.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             plan is { HasWork: true } ? GetString(ResourceConstant.String.more_updates_available) : null,
             Rows.BadgeTone.Warning
            );
    }

    /// <summary>打开运行环境页并定位到“在线更新”卡片。</summary>
    private void OpenUpdates()
    {
        var intent = new Intent(RequireContext(), typeof(RuntimeActivity));
        intent.PutExtra(RuntimeActivity.ExtraFocusUpdates, true);
        StartActivity(intent);
    }

    /// <summary>Polish-P3：外观行右侧实时显示当前模式，纯淡灰文字、无胶囊底色。</summary>
    private void RenderAppearance(Context ctx)
    {
        var modeRes = UiPrefs.ThemeMode(ctx) switch
                      {
                          UiPrefs.ThemeModeLight => ResourceConstant.String.appearance_light,
                          UiPrefs.ThemeModeDark  => ResourceConstant.String.appearance_dark,
                          _                      => ResourceConstant.String.appearance_system
                      };
        Rows.SetBadge
            (
             _rowAppearance.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             GetString(modeRes)
            );
    }

    /// <summary>
    /// 渲染完整 WebUI 兼容模式开关与「打开完整 WebUI」快捷入口：
    /// 宿主忙碌时禁用开关防重入；入口行与分隔线仅在兼容模式已开启且宿主就绪时同步显示。
    /// </summary>
    private void RenderWebUiCompatSection(bool busy)
    {
        SyncWebUiCompatSwitch();
        var browser = _bridge.BrowserSelected;
        _syncingBrowser = true;
        try { _browserSwitch.Checked = browser; }
        finally { _syncingBrowser = false; }
        _browserSwitch.Enabled = !busy;
        Rows.SetRowEnabled(_browserRow, !busy);
        _webUiCompatSwitch.Enabled = !busy && !browser;
        Rows.SetRowEnabled(_rowWebUiCompat, !busy && !browser);

        var canOpen = _bridge.CanOpenLocalWebUiPortal;
#if DSH_PORTAL_LAB
        if (View?.FindViewById(ResourceConstant.Id.more_row_chat_reload) is { } reload)
        {
            reload.Visibility = browser ? ViewStates.Visible : ViewStates.Gone;
            Rows.SetRowEnabled(reload, browser && canOpen && !busy);
        }
#endif
        var visibility = canOpen ? ViewStates.Visible : ViewStates.Gone;
        _rowOpenWebUi.Visibility = visibility;
        _openWebUiDivider.Visibility = visibility;
        Rows.SetRowEnabled(_rowOpenWebUi, canOpen && !busy);
    }

    /// <summary>
    /// 用户手动拨动兼容模式开关：先恢复真实偏好对应的视觉状态，再走安全二次确认；
    /// 取消确认不会留下「假开启」，确认后才由回调同步并重启 DSH。
    /// </summary>
    private void OnWebUiCompatSwitchChanged(bool enabled)
    {
        if (_syncingWebUiCompatSwitch)
        {
            return;
        }

        var ctx = RequireContext();
        var actualEnabled = UiPrefs.FullWebUiCompatEnabled(ctx);
        if (actualEnabled == enabled)
        {
            return;
        }

        if (_bridge.IsBusy)
        {
            SyncWebUiCompatSwitch();
            return;
        }

        PluginBrowserDialogs.ConfirmToggleFullWebUiCompat(
            ctx,
            View,
            _bridge,
            enabled,
            restartHostAsync: async () => await _bridge.RunRestartForPluginsAsync(CancellationToken.None),
            onPreferenceChanged: () =>
            {
                SyncWebUiCompatSwitch();
                ScheduleRender();
            });

        // 确认框取消或等待确认期间，开关视觉必须回到真实偏好；确认后再由回调同步。
        SyncWebUiCompatSwitch();
    }

    /// <summary>静默同步开关到持久化偏好，避免代码同步 Checked 时再次触发确认弹窗。</summary>
    private void SyncWebUiCompatSwitch()
    {
        if (_webUiCompatSwitch is null)
        {
            return;
        }

        _syncingWebUiCompatSwitch = true;
        try
        {
            _webUiCompatSwitch.Checked = UiPrefs.FullWebUiCompatEnabled(RequireContext());
        }
        finally
        {
            _syncingWebUiCompatSwitch = false;
        }
    }

    private void ConfirmBrowser(bool enable)
    {
        if (_syncingBrowser || !IsAdded || _browserSwitch is null) return;
        RenderWebUiCompatSection(_bridge.IsBusy);
        if (_bridge.IsBusy || enable == _bridge.BrowserSelected) return;
        if (!enable && _bridge.Runtime.HostOwnsProcesses)
        {
            Toast(GetString(ResourceConstant.String.web_primary_stop_first));
            return;
        }
        var ctx = RequireContext();
        if (enable && !CustomTabsPortalLauncher.HasBrowser(ctx))
        {
            Toast(GetString(ResourceConstant.String.plugins_browser_not_found));
            return;
        }
        new MaterialAlertDialogBuilder(ctx)
            .SetTitle(enable ? ResourceConstant.String.web_primary_on : ResourceConstant.String.web_primary_off)!
            .SetMessage(enable ? ResourceConstant.String.web_primary_confirm : ResourceConstant.String.web_primary_exit)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton(enable ? ResourceConstant.String.web_primary_start : ResourceConstant.String.web_primary_restore,
                (_, _) => _ = ApplyBrowserAsync(enable))
            .Show();
    }

    private async Task ApplyBrowserAsync(bool enable)
    {
        if (!IsAdded || Activity is not { } owner || _bridge.IsBusy) return;
        var provider = !enable || CustomTabsPortalLauncher.HasBrowser(owner);
        Task<bool> Launch(Uri uri)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.RunOnUiThread(() =>
            {
                try
                {
                    done.TrySetResult(IsAdded && Activity == owner && !owner.IsFinishing && !owner.IsDestroyed &&
                        CustomTabsPortalLauncher.Launch(owner, View, uri));
                }
                catch (Exception) { done.TrySetResult(false); }
            });
            return done.Task;
        }
        var code = await Task.Run(() => _bridge.SwitchBrowserAsync(enable, provider, Launch));
        if (!IsAdded || Activity != owner) return;
        ScheduleRender();
        if (code == "OK" && enable) return;
        var text = code switch
        {
            "OK" => ResourceConstant.String.web_primary_saved,
            "WEBUI_RELAY_ACTIVE" => ResourceConstant.String.web_primary_relay,
            "WEBUI_NO_BROWSER" => ResourceConstant.String.plugins_browser_not_found,
            "WEBUI_STOP_REQUIRED" => ResourceConstant.String.web_primary_stop_first,
            "WEBUI_BUSY" => ResourceConstant.String.web_primary_blocked,
            "WEB_TOKEN_TIMEOUT" => ResourceConstant.String.plugins_webui_token_timeout,
            _ => ResourceConstant.String.web_primary_failed
        };
        Toast(GetString(text));
    }

#if DSH_PORTAL_LAB
    private void ConfirmReload()
    {
        if (Activity is not MainActivity shell || !_bridge.BrowserSelected || _bridge.IsBusy) return;
        var key = _bridge.Runtime.Host?.Web.Key;
        new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(ResourceConstant.String.web_inline_reload)!
            .SetMessage(ResourceConstant.String.web_inline_reload_warning)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton(ResourceConstant.String.web_inline_reload, (_, _) =>
            {
                if (IsAdded && Activity == shell && !_bridge.IsBusy && _bridge.BrowserSelected &&
                    _bridge.CanOpenLocalWebUiPortal && key == _bridge.Runtime.Host?.Web.Key)
                    shell.OpenOfficialChat(reload: true);
            }).Show();
    }
#endif

    private void OpenLocalWebUi()
    {
        PluginBrowserDialogs.ConfirmAndOpenLocalWebUi(RequireContext(), View, _bridge);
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

    private void OpenInboxSheet()
    {
        var manager = ParentFragmentManager;
        if (manager.FindFragmentByTag(InboxBottomSheet.SheetTag) is null)
            new InboxBottomSheet().Show(manager, InboxBottomSheet.SheetTag);
    }

    private void OpenHostQuickControl()
    {
        var ctx = RequireContext();
        var status = _bridge.Status;
        var (titleText, detailText) = HostQuickControlSupport.Describe(ctx, _bridge, status);
        HostQuickControlBottomSheet.Show(ChildFragmentManager, titleText, detailText);
    }

    [Obsolete("Uses Fragment activity result for runtime import parity")]
    public override void OnActivityResult(int requestCode, int resultCode, Intent? data)
    {
#pragma warning disable CS0618
        base.OnActivityResult(requestCode, resultCode, data);
#pragma warning restore CS0618
        HostQuickControlSupport.HandleActivityResult(_bridge, requestCode, (Result)resultCode, data);
    }

    private void Open(Type activity)
    {
        StartActivity(new Intent(RequireContext(), activity));
    }

    internal static string AppVersion(Context ctx)
    {
        var info = ctx.PackageManager!.GetPackageInfo(ctx.PackageName!, 0);
        return info?.VersionName ?? "?";
    }

    /// <summary>Like Android's own developer options: seven taps on the version.</summary>
    private void OnVersionTapped()
    {
        var ctx = RequireContext();
        if (UiPrefs.DeveloperEnabled(ctx))
        {
            Toast(GetString(ResourceConstant.String.developer_already));
            return;
        }

        _versionTaps++;
        var left = UiPrefs.DeveloperTaps - _versionTaps;
        if (left <= 0)
        {
            UiPrefs.SetDeveloperEnabled(ctx, true);
            _versionTaps = 0;
            Toast(GetString(ResourceConstant.String.developer_enabled));
            Render();
        }
        else if (left <= 3)
        {
            Toast(Rows.Fmt(ctx, ResourceConstant.String.developer_steps, left));
        }
    }

    private void Toast(string text)
    {
        _toast?.Cancel();
        _toast = Android.Widget.Toast.MakeText(RequireContext(), text, ToastLength.Short);
        _toast!.Show();
    }

    /// <summary>
    ///     Polish-P3 外观设置：清爽对话框内选择跟随系统 / 浅色 / 深色，并可开关壁纸动态取色；
    ///     选择后立即写入 <see cref="UiPrefs" /> 并调用 <see cref="UiPrefs.ApplyThemeMode" />。
    ///     动态取色需要 Application 启动时应用，因此变化时明确提示重启 App 生效。
    /// </summary>
    private void ShowAppearanceDialog()
    {
        var ctx = RequireContext();
        var content = LayoutInflater.From(ctx)!.Inflate(ResourceConstant.Layout.dialog_appearance, null, false)!;
        var group = content.FindViewById<RadioGroup>(ResourceConstant.Id.appearance_theme_group)!;
        group.Check
            (
             UiPrefs.ThemeMode(ctx) switch
             {
                 UiPrefs.ThemeModeLight => ResourceConstant.Id.appearance_theme_light,
                 UiPrefs.ThemeModeDark  => ResourceConstant.Id.appearance_theme_dark,
                 _                      => ResourceConstant.Id.appearance_theme_system
             }
            );
        var dynamicSwitch = content.FindViewById<MaterialSwitch>(ResourceConstant.Id.appearance_dynamic_switch)!;
        dynamicSwitch.Checked = UiPrefs.DynamicColorEnabled(ctx);

        new MaterialAlertDialogBuilder(ctx)
           .SetTitle(ResourceConstant.String.more_appearance)!
           .SetView(content)!
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .SetPositiveButton
                (
                 ResourceConstant.String.appearance_apply, (_, _) =>
                     ApplyAppearance(group.CheckedRadioButtonId, dynamicSwitch.Checked)
                )
           .Show();
    }

    private void ApplyAppearance(int checkedId, bool dynamicColor)
    {
        var ctx = RequireContext();
        var mode = checkedId switch
                   {
                       ResourceConstant.Id.appearance_theme_light => UiPrefs.ThemeModeLight,
                       ResourceConstant.Id.appearance_theme_dark  => UiPrefs.ThemeModeDark,
                       _                                          => UiPrefs.ThemeModeSystem
                   };
        var dynamicChanged = UiPrefs.DynamicColorEnabled(ctx) != dynamicColor;
        UiPrefs.SetThemeMode(ctx, mode);
        UiPrefs.SetDynamicColorEnabled(ctx, dynamicColor);
        // 立即持久化并让 AppCompat 应用默认夜间模式（已启动页面会按系统标准自行重建）。
        UiPrefs.ApplyThemeMode(ctx);
        RenderAppearance(ctx);
        if (dynamicChanged)
            Toast
                (
                 GetString
                     (
                      dynamicColor
                          ? ResourceConstant.String.appearance_dynamic_on_hint
                          : ResourceConstant.String.appearance_dynamic_off_hint
                     )
                );
    }

    private async void CheckSandbox()
    {
        if (!IsAdded || Activity is not { } owner) return;
        var result = await Task.Run(() => _bridge.CheckCommandSandboxAsync());
        if (!IsAdded || Activity != owner || View == null || owner.IsFinishing || owner.IsDestroyed) return;
        if (result == null) { Toast(GetString(ResourceConstant.String.sandbox_probe_busy)); return; }
        static string Describe(string state) => state switch
        {
            "full" => "完整支持", "partial" => "部分支持", "missing" => "找不到可执行文件",
            "denied" => "系统拒绝执行", "unsupported" => "系统不支持", "timeout" => "检查超时",
            "module" => "缺少运行层模块", "sigsys" => "系统调用被拦截", "signal" => "进程被终止",
            "rejected" => "后端探测失败", _ => "无法判断"
        };
        Rows.ShowScrollableTextDialog(RequireContext(), ResourceConstant.String.sandbox_probe,
            $"{result.Code}\nBubblewrap · {Describe(result.Bubblewrap)}\nLandlock · {Describe(result.Landlock)}\n\n" +
            GetString(ResourceConstant.String.sandbox_probe_hint));
    }

    private void ShowLicenses()
    {
        var ctx = RequireContext();
        Rows.ShowScrollableTextDialog
            (ctx, ResourceConstant.String.more_licenses, GetString(ResourceConstant.String.licenses_body));
    }
}
