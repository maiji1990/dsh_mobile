#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Provider;
using Android.Views;
using AndroidX.Core.Widget;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Bridge;
using DshMobile.App.LocalNetwork;
using DshMobile.App.Ui;
using DshMobile.Application.LocalNetwork;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;
using DshMobile.Runtime.Automation.Relay.Shizuku;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Java.Lang;
using System.Globalization;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using String = Java.Lang.String;
using Uri = Android.Net.Uri;

#endregion

namespace DshMobile.App.Automation;

/// <summary>
///     手机操控页（TASK-010, ADR-0004 / ADR-0010 / UI Slice 4）：
///     全 XML 化布局（<c>activity_automation.xml</c>），严守页顶 <c>automation_approval_slot</c>、<c>FLAG_SECURE</c>、
///     <c>PageCardShown</c> 生命周期与权限只读引导边界；前置权限清单支持胶囊态直观自检。
/// </summary>
[Activity(Label = "@string/automation_title", Exported = false)]
public sealed class AutomationActivity : DshActivity
{
    private View _a11yRow = null!;
    private View[] _actions = [];
    private BridgeHost _bridge = null!;

    private ApprovalCardView? _card;
    private int _cardRequestId;
    private FrameLayout _cardSlot = null!;
    private RelayHostWatch? _csWatch;
    private View _detailsDivider = null!;
    private View _detailsRow = null!;
    private AlertDialog? _gapDialog;
    private RelayHost.AccessibilityNoticeInfo? _gapShown;
    private bool _introExpanded;
    private TextView _introText = null!;
    private MaterialButton _introToggle = null!;
    private View _lanRow = null!;
    private TextView _output = null!;
    private View _outputCard = null!;
    private View _outputDivider = null!;
    private View _overlayRow = null!;
    private NestedScrollView _page = null!;
    private LinearProgressIndicator _progress = null!;

    private View _relayRow = null!;
    private MaterialSwitch _relaySwitch = null!;
    private View _selftestRow = null!;
    private bool _settingSwitch;
    private View _shizukuRow = null!;
    private View? _surfacePrefRow;
    private View _toolsRow = null!;
    private Action? _unwatchHost;
    private RelayHost? _watchedHost;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_automation, ResourceConstant.String.automation_title);
        _bridge = DshMobileApplication.Current.Bridge;
        _progress = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.automation_progress)!;
        _page = FindViewById<NestedScrollView>(ResourceConstant.Id.automation_scroll)!;
        _cardSlot = FindViewById<FrameLayout>(ResourceConstant.Id.automation_approval_slot)!;

        _introText = FindViewById<TextView>(ResourceConstant.Id.automation_intro_text)!;
        _introToggle = FindViewById<MaterialButton>(ResourceConstant.Id.automation_intro_toggle)!;
        _introToggle.Click += (_, _) =>
        {
            _introExpanded = !_introExpanded;
            _introText.SetText
                (
                 _introExpanded ? ResourceConstant.String.automation_explain : ResourceConstant.String.automation_intro
                );
            _introToggle.SetText
                (_introExpanded ? ResourceConstant.String.automation_less : ResourceConstant.String.automation_more);
        };

        _relayRow = FindViewById(ResourceConstant.Id.automation_row_relay)!;
        _relaySwitch = Rows.BindSwitchRow
            (
             _relayRow, ResourceConstant.Drawable.ic_phone, GetString(ResourceConstant.String.automation_relay),
             GetString(ResourceConstant.String.automation_relay_card_sub), false, checkedState =>
             {
                 if (_settingSwitch) return;
                 _ = checkedState ? StartRelayAsync() : StopRelayAsync();
             }
            );

        _a11yRow = FindViewById(ResourceConstant.Id.automation_row_a11y)!;
        Rows.BindNavRow
            (
             _a11yRow, ResourceConstant.Drawable.ic_lock, GetString(ResourceConstant.String.automation_a11y), null,
             OpenAccessibilitySettings
            );

        _overlayRow = FindViewById(ResourceConstant.Id.automation_row_overlay)!;
        Rows.BindNavRow
            (
             _overlayRow, ResourceConstant.Drawable.ic_open_in_new,
             GetString(ResourceConstant.String.automation_overlay), null, OpenOverlaySettings
            );

        _lanRow = FindViewById(ResourceConstant.Id.automation_row_lan)!;
        Rows.BindNavRow
            (
             _lanRow, ResourceConstant.Drawable.ic_lan, GetString(ResourceConstant.String.lan_title), null,
             () => _ = RequestLanAsync()
            );

        _shizukuRow = FindViewById(ResourceConstant.Id.automation_row_shizuku)!;
        Rows.BindNavRow
            (
             _shizukuRow, ResourceConstant.Drawable.ic_key, GetString(ResourceConstant.String.automation_shizuku), null,
             ConnectShizuku
            );

        _toolsRow = FindViewById(ResourceConstant.Id.automation_row_tools)!;
        Rows.BindActionRow
            (_toolsRow, ResourceConstant.Drawable.ic_extension, GetString(ResourceConstant.String.automation_tools));

        _detailsDivider = FindViewById(ResourceConstant.Id.automation_details_divider)!;
        _detailsRow = FindViewById(ResourceConstant.Id.automation_row_details)!;
        Rows.BindActionRow
            (_detailsRow, ResourceConstant.Drawable.ic_info, GetString(ResourceConstant.String.automation_details));

        _selftestRow = FindViewById(ResourceConstant.Id.automation_row_selftest)!;
        Rows.BindActionRow
            (
             _selftestRow, ResourceConstant.Drawable.ic_check_circle,
             GetString(ResourceConstant.String.automation_selftest),
             GetString(ResourceConstant.String.automation_selftest_sub), () => _ = SelfTestAsync()
            );
        _outputDivider = FindViewById(ResourceConstant.Id.automation_output_divider)!;
        _outputCard = FindViewById(ResourceConstant.Id.automation_output_card)!;
        _output = FindViewById<TextView>(ResourceConstant.Id.automation_output)!;

        if (UiPrefs.DeveloperEnabled(this))
        {
            FindViewById(ResourceConstant.Id.automation_dev_header)!.Visibility = ViewStates.Visible;
            FindViewById(ResourceConstant.Id.automation_dev_card)!.Visibility = ViewStates.Visible;
            _surfacePrefRow = FindViewById(ResourceConstant.Id.automation_row_surface_pref)!;
            Rows.BindActionRow(_surfacePrefRow, ResourceConstant.Drawable.ic_build, "", null, ToggleSurfacePreference);
            ShowSurfacePreference();
        }

        _actions = _surfacePrefRow is { } sp
                       ? [_relayRow, _relaySwitch, _selftestRow, _shizukuRow, sp]
                       : [_relayRow, _relaySwitch, _selftestRow, _shizukuRow];

        // 防止只读输出框在自检刷新时抢占焦点导致顶部被 AppBar 遮挡
        _page.Focusable = true;
        _page.FocusableInTouchMode = true;
        _page.DescendantFocusability = DescendantFocusability.BeforeDescendants;
        _page.RequestFocus();

        ShowCsRelay();
        ShowLanPermission();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _ = RefreshAsync();
        WatchCsRelay(true);
        ShowCsRelay();
        ShowOverlayPermission();
        ShowLanPermission();
        CsRelay.PageCardShown = true;
    }

    protected override void OnPause()
    {
        CsRelay.PageCardShown = false;
        WatchCsRelay(false);
        base.OnPause();
    }

    private void ShowLanPermission()
    {
        var d = LocalNetworkAccess.Current(this);
        var (subRes, badgeText, tone) = d switch
                                        {
                                            LocalNetworkDecision.Granted => (ResourceConstant.String.lan_sub_granted,
                                                                             GetString
                                                                                 (
                                                                                  ResourceConstant.String
                                                                                     .automation_badge_granted
                                                                                 ), Rows.BadgeTone.Success),
                                            LocalNetworkDecision.NotRequired =>
                                                (ResourceConstant.String.lan_sub_notrequired,
                                                 GetString(ResourceConstant.String.automation_badge_not_required),
                                                 Rows.BadgeTone.Neutral),
                                            LocalNetworkDecision.Undeclared =>
                                                (ResourceConstant.String.lan_sub_undeclared,
                                                 GetString(ResourceConstant.String.automation_badge_conflict),
                                                 Rows.BadgeTone.Error),
                                            _ => (ResourceConstant.String.lan_sub_denied,
                                                  GetString(ResourceConstant.String.automation_badge_not_granted),
                                                  Rows.BadgeTone.Warning)
                                        };
        Rows.SetRowSubtitle(_lanRow, GetString(subRes));
        Rows.SetBadge(_lanRow.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, badgeText, tone);
    }

    private async Task RequestLanAsync()
    {
        var decision = await LocalNetworkAccess.EnsureAsync(this).ConfigureAwait(true);
        ShowLanPermission();
        if (decision == LocalNetworkDecision.NeedsPermission)
            Toast.MakeText(this, GetString(ResourceConstant.String.lan_denied_toast), ToastLength.Long)?.Show();
    }

    private async Task StartRelayAsync()
    {
        Enable(false);
        var (registered, stageError) = CsRelay.StartGuest(this, _bridge.Layout);
        _bridge.Note
            (
             $"c# relay (guest) start: ui_* scripts {(stageError is null ? "staged" : "NOT staged")}, ui_* layer {(registered ? "registered" : stageError is null ? "conflict" : "not registered")}"
            );
        ShowOutput
            (
             stageError is { } se
                 ? GetString(ResourceConstant.String.automation_cs_guest_stage_failed, new String(se))
                 : registered
                     ? ""
                     : GetString(ResourceConstant.String.automation_cs_guest_conflict)
            );
        WatchCsRelay(true);
        ShowCsRelay();
        Enable(true);
        await RefreshAsync();
    }

    private async Task StopRelayAsync()
    {
        var removed = CsRelay.StopGuest(_bridge.Layout.UserDataDir);
        _bridge.Note($"c# relay (guest) stop; ui_* layer {(removed ? "removed" : "left (not ours)")}");
        ShowCsRelay();
        await RefreshAsync();
    }

    private void WatchCsRelay(bool on)
    {
        _csWatch?.Dispose();
        _csWatch = null;
        _unwatchHost?.Invoke();
        _unwatchHost = null;
        _watchedHost = null;
        if (!on || CsRelay.Host is not { } host)
        {
            HideCard();
            CloseGapDialog();
            return;
        }

        _watchedHost = host;
        _csWatch = new RelayHostWatch(host, () => RunOnUiThread(ShowCsRelay));
        Action<InterlockQueue.Presentation> routing = p => RunOnUiThread(() => ShowRouting(host, p));
        Action<RelayHost.AccessibilityNoticeInfo?> notice = n => RunOnUiThread(() => ShowNotice(host, n));
        host.ApprovalRoutingChanged += routing;
        host.AccessibilityNoticeChanged += notice;
        _unwatchHost = () =>
        {
            host.ApprovalRoutingChanged -= routing;
            host.AccessibilityNoticeChanged -= notice;
        };
        ShowRouting(host, host.ApprovalRouting);
        ShowNotice(host, host.AccessibilityNotice);
    }

    private void ShowRouting(RelayHost host, InterlockQueue.Presentation? routing)
    {
        if (host != _watchedHost) return;
        if (routing is not { Via: InterlockChannel.Page, Request: { } request } || !CsRelay.PageCardShown)
        {
            HideCard();
            return;
        }

        if (_card is not null && _cardRequestId == request.Id)
        {
            _card.SetPendingCount(routing.WaitingCount);
            return;
        }

        HideCard();
        var id = request.Id;
        var capability = request.Prompt.Capability;
        _card = new ApprovalCardView
            (
             this, request.Prompt, routing.WaitingCount, choice =>
             {
                 HideCard();
                 var taken = host.ResolveApproval(choice, id);
                 _bridge.Note
                     (
                      $"c# relay page card: {capability} -> {choice.Wire()} (request {id}{(taken ? "" : ", already settled")})"
                     );
             }, () =>
             {
                 if (_cardRequestId != id) return;
                 HideCard();
                 var expired = host.ExpireApproval(id);
                 _bridge.Note
                     ($"c# relay page card: {capability} expired (request {id}{(expired ? "" : ", already settled")})");
             }
            );
        _cardRequestId = id;
        Window!.AddFlags(WindowManagerFlags.Secure);
        _cardSlot.AddView
            (
             _card.View,
             new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            );
        _cardSlot.Visibility = ViewStates.Visible;
        _card.Start();
        _page.ScrollTo(0, 0);
    }

    private void HideCard()
    {
        if (_card is null) return;
        _card.Stop();
        _card = null;
        _cardRequestId = 0;
        _cardSlot.RemoveAllViews();
        _cardSlot.Visibility = ViewStates.Gone;
        Window?.ClearFlags(WindowManagerFlags.Secure);
    }

    private void ShowNotice(RelayHost host, RelayHost.AccessibilityNoticeInfo? notice)
    {
        if (host != _watchedHost) return;
        if (notice is null)
        {
            CloseGapDialog();
            return;
        }

        if (_gapDialog is { IsShowing: true } && _gapShown == notice) return;
        CloseGapDialog();
        _gapShown = notice;
        var message = GetString
            (
             notice.Gap == AccessibilityGap.NotBound
                 ? ResourceConstant.String.relay_gap_not_bound
                 : ResourceConstant.String.relay_gap_revoked,
             new String(notice.Capability)
            );
        _gapDialog = new MaterialAlertDialogBuilder(this)
                    .SetIcon(ResourceConstant.Drawable.ic_lock)!
                    .SetTitle(ResourceConstant.String.relay_gap_title)!
                    .SetMessage(message)!
                    .SetCancelable(false)!
                    .SetPositiveButton
                         (
                          ResourceConstant.String.relay_gap_open, (_, _) =>
                          {
                              host.DismissAccessibilityNotice();
                              OpenAccessibilitySettings();
                          }
                         )
                    .SetNegativeButton
                         (ResourceConstant.String.relay_gap_dismiss, (_, _) => host.DismissAccessibilityNotice())
                    .Show();
    }

    private void CloseGapDialog()
    {
        _gapDialog?.Dismiss();
        _gapDialog = null;
        _gapShown = null;
    }

    private void OpenAccessibilitySettings()
    {
        var component = new ComponentName(PackageName!, "dshmobile.relay.DshAccessibilityService").FlattenToString();
        try
        {
            var details = new Intent("android.settings.ACCESSIBILITY_DETAILS_SETTINGS");
            details.PutExtra(Intent.ExtraComponentName, component);
            StartActivity(details);
            return;
        }
        catch (ActivityNotFoundException)
        {
        }
        catch (SecurityException)
        {
        }

        StartActivity(new Intent(Settings.ActionAccessibilitySettings));
    }

    private void OpenOverlaySettings()
    {
        try
        {
            StartActivity(new Intent(Settings.ActionManageOverlayPermission, Uri.Parse("package:" + PackageName)));
        }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent(Settings.ActionManageOverlayPermission));
        }
    }

    private void ShowOverlayPermission()
    {
        var granted = Settings.CanDrawOverlays(this);
        var a11yBound = DshAccessibilityService.Instance is not null;
        var subtitleRes = granted
                              ? ResourceConstant.String.automation_overlay_granted
                              : a11yBound
                                  // 无障碍已绑定：后台可用 TYPE_ACCESSIBILITY_OVERLAY 直接弹窗，系统悬浮窗只是增强 / 备用。
                                  ? ResourceConstant.String.automation_overlay_ready_a11y
                                  : ResourceConstant.String.automation_overlay_not_granted;
        var (badgeRes, tone) = granted
                                   ? (ResourceConstant.String.automation_badge_granted, Rows.BadgeTone.Success)
                                   : a11yBound
                                       ? (ResourceConstant.String.automation_badge_ready, Rows.BadgeTone.Success)
                                       : (ResourceConstant.String.automation_badge_not_granted, Rows.BadgeTone.Neutral);
        Rows.SetRowSubtitle(_overlayRow, Rows.AfterLabel(GetString(subtitleRes)));
        Rows.SetBadge
            (
             _overlayRow.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             GetString(badgeRes), tone
            );
    }

    private (string Line, string Badge, Rows.BadgeTone Tone) A11yStatus(AccessibilityGap? gap)
    {
        return gap switch
               {
                   null => (GetString(ResourceConstant.String.automation_a11y_on),
                            GetString(ResourceConstant.String.automation_badge_enabled), Rows.BadgeTone.Success),
                   AccessibilityGap.NotBound => (GetString(ResourceConstant.String.automation_a11y_not_bound),
                                                 GetString(ResourceConstant.String.automation_badge_not_bound),
                                                 Rows.BadgeTone.Warning),
                   _ => (GetString(ResourceConstant.String.automation_a11y_off),
                         GetString(ResourceConstant.String.automation_badge_missing), Rows.BadgeTone.Neutral)
               };
    }

    private AccessibilityGap? LocalA11yGap()
    {
        if (DshAccessibilityService.Instance is not null) return null;
        var package = PackageName!;
        var listed = (Settings.Secure.GetString(ContentResolver, Settings.Secure.EnabledAccessibilityServices) ?? "")
                    .Split(':').Any(c => c.StartsWith(package + "/", StringComparison.OrdinalIgnoreCase));
        return listed ? AccessibilityGap.NotBound : AccessibilityGap.Revoked;
    }

    private async Task ShowCsStatusAsync(RelayHost host)
    {
        var s = await Task.Run(host.Status);
        var shizuku = await Task.Run(ShizukuClient.Probe);
        var registered = UiToolsRegistration.IsRegistered(_bridge.Layout.UserDataDir);
        if (IsDestroyed) return;
        Rows.SetRowSubtitle(_relayRow, RelayLine(s.Phase, s.ChannelRunning, s.DegradedReason));
        BindA11yRow(s.AccessibilityGap);
        BindShizukuRow(shizuku);
        BindToolsRow(registered);
        Rows.SetRowSubtitle
            (_detailsRow, string.Join('\n', $"允许的能力：{string.Join(", ", s.Allowed)}", $"guest CLI：{s.GuestEntry}"));
        _detailsDivider.Visibility = ViewStates.Visible;
        _detailsRow.Visibility = ViewStates.Visible;
    }

    private void BindA11yRow(AccessibilityGap? gap)
    {
        var (line, badge, tone) = A11yStatus(gap);
        Rows.SetRowSubtitle(_a11yRow, Rows.AfterLabel(line));
        Rows.SetBadge(_a11yRow.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, badge, tone);
    }

    private void BindShizukuRow(ShizukuProbe probe)
    {
        var line = ShizukuLine(probe);
        var (badge, tone) = ShizukuConnection.Decide(probe) switch
                            {
                                ShizukuConnectState.Granted => (GetString
                                                                    (ResourceConstant.String.automation_badge_granted),
                                                                Rows.BadgeTone.Success),
                                ShizukuConnectState.CanRequest => (GetString
                                                                       (
                                                                        ResourceConstant.String
                                                                           .automation_badge_not_granted
                                                                       ), Rows.BadgeTone.Warning),
                                ShizukuConnectState.PermanentlyDenied => (GetString
                                                                              (
                                                                               ResourceConstant.String
                                                                                  .automation_badge_not_granted
                                                                              ), Rows.BadgeTone.Error),
                                _ => (GetString(ResourceConstant.String.automation_badge_missing),
                                      Rows.BadgeTone.Neutral)
                            };
        Rows.SetRowSubtitle(_shizukuRow, Rows.AfterLabel(line));
        Rows.SetBadge(_shizukuRow.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, badge, tone);
    }

    private void BindToolsRow(bool registered)
    {
        string line;
        string badge;
        Rows.BadgeTone tone;
        if (_bridge.Runtime.HostUiToolsAtStart is not null)
        {
            var view = WithHostView(new UiToolsView(registered, null, false, false));
            line = UiToolsLine(view);
            (badge, tone) = view switch
                            {
                                { Conflict: true } => (GetString(ResourceConstant.String.automation_badge_conflict),
                                                       Rows.BadgeTone.Error),
                                { DshRestartNeeded: true } => (GetString
                                                                   (ResourceConstant.String.automation_badge_restart),
                                                               Rows.BadgeTone.Warning),
                                { LoadedByDsh: true } => (GetString(ResourceConstant.String.automation_badge_live),
                                                          Rows.BadgeTone.Success),
                                { Registered: true } => (GetString(ResourceConstant.String.automation_badge_registered),
                                                         Rows.BadgeTone.Primary),
                                _ => (GetString(ResourceConstant.String.automation_badge_missing),
                                      Rows.BadgeTone.Neutral)
                            };
        }
        else
        {
            line = GetString
                (
                 registered
                     ? ResourceConstant.String.automation_tools_cs_registered
                     : ResourceConstant.String.automation_tools_off
                );
            badge = GetString
                (
                 registered
                     ? ResourceConstant.String.automation_badge_registered
                     : ResourceConstant.String.automation_badge_missing
                );
            tone = registered ? Rows.BadgeTone.Primary : Rows.BadgeTone.Neutral;
        }

        Rows.SetRowSubtitle(_toolsRow, Rows.AfterLabel(line));
        Rows.SetBadge(_toolsRow.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, badge, tone);
    }

    private string RelayLine(RelayRuntimePhase phase, bool channelRunning, string? degradedReason)
    {
        return GetString
                   (
                    phase switch
                    {
                        RelayRuntimePhase.Starting => ResourceConstant.String.automation_relay_starting,
                        RelayRuntimePhase.Running  => ResourceConstant.String.automation_relay_running,
                        RelayRuntimePhase.Degraded => ResourceConstant.String.automation_relay_degraded,
                        _                          => ResourceConstant.String.automation_relay_off
                    }
                   )
             + (channelRunning ? " · " + GetString(ResourceConstant.String.automation_relay_mailbox) : "")
             + (degradedReason is { } r ? " · " + r : "");
    }

    private void ShowCsRelay()
    {
        var host = CsRelay.Host;
        var phase = CsRelay.Phase;
        var on = phase is not RelayRuntimePhase.Stopped;
        _settingSwitch = true;
        _relaySwitch.Checked = on;
        _settingSwitch = false;
        Rows.SetRowSubtitle
            (
             _relayRow, on
                            ? RelayLine(phase, host?.IsChannelRunning == true, host?.DegradedReason)
                            : GetString(ResourceConstant.String.automation_relay_card_sub)
            );
        if (!on)
        {
            _detailsDivider.Visibility = ViewStates.Gone;
            _detailsRow.Visibility = ViewStates.Gone;
        }

        if (CsRelay.GuestFacing && host is not null) _ = ShowCsStatusAsync(host);
    }

    private async Task RefreshAsync()
    {
        if (CsRelay.GuestFacing && CsRelay.Host is { } host)
            await ShowCsStatusAsync(host);
        else
            await ShowCsStoppedStatusAsync();
    }

    private async Task ShowCsStoppedStatusAsync()
    {
        var gap = LocalA11yGap();
        var shizuku = await Task.Run(ShizukuClient.Probe);
        var registered = UiToolsRegistration.IsRegistered(_bridge.Layout.UserDataDir);
        if (IsDestroyed) return;
        BindA11yRow(gap);
        BindShizukuRow(shizuku);
        BindToolsRow(registered);
        _detailsDivider.Visibility = ViewStates.Gone;
        _detailsRow.Visibility = ViewStates.Gone;
        _bridge.Note($"relay status (C#): stopped, ui_* layer {(registered ? "registered" : "absent")}");
    }

    private string? StoredSurfacePreference()
    {
        return GetSharedPreferences(RelaySurfaces.PrefsFile, FileCreationMode.Private)!
           .GetString(RelaySurfaces.PreferenceKey, null);
    }

    private SurfacePreference CurrentSurfacePreference()
    {
        return RelaySurfaces.ParsePreference(StoredSurfacePreference());
    }

    private string SurfacePreferenceLabel(SurfacePreference p)
    {
        return GetString
            (
             p == SurfacePreference.BackgroundPreferred
                 ? ResourceConstant.String.automation_surface_pref_bg
                 : ResourceConstant.String.automation_surface_pref_fg
            );
    }

    private void ShowSurfacePreference()
    {
        if (_surfacePrefRow is null) return;
        var text = GetString
            (
             ResourceConstant.String.automation_surface_pref,
             new String(SurfacePreferenceLabel(CurrentSurfacePreference()))
            );
        var i = text.IndexOf('：', StringComparison.Ordinal);
        _surfacePrefRow.FindViewById<TextView>(ResourceConstant.Id.row_title)!.Text = i < 0 ? text : text[..i];
        Rows.SetRowSubtitle(_surfacePrefRow, Rows.AfterLabel(text));
    }

    private void ToggleSurfacePreference()
    {
        var next = CurrentSurfacePreference() == SurfacePreference.BackgroundPreferred
                       ? SurfacePreference.Foreground
                       : SurfacePreference.BackgroundPreferred;
        var editor = GetSharedPreferences(RelaySurfaces.PrefsFile, FileCreationMode.Private)!.Edit()!;
        editor.PutString(RelaySurfaces.PreferenceKey, next.Name());
        editor.Commit();
        CsRelay.Host?.OnPreferencesChanged();
        ShowSurfacePreference();
        ShowOutput
            (
             GetString
                 (ResourceConstant.String.automation_surface_pref_changed, new String(SurfacePreferenceLabel(next)))
            );
        _bridge.Note($"relay surface preference -> {next.Name()} (developer)");
    }

    private string ShizukuLine(ShizukuProbe p)
    {
        return ShizukuConnection.Decide(p) switch
               {
                   ShizukuConnectState.Granted => GetString
                       (
                        ResourceConstant.String.automation_shizuku_granted, new String
                            (
                             p.Version.ToString(CultureInfo.InvariantCulture)
                            ),
                        new String
                            (
                             p.Uid == 0 ? "root" :
                             p.Uid == 2000 ? "shell" : p.Uid.ToString(CultureInfo.InvariantCulture)
                            )
                       ),
                   ShizukuConnectState.CanRequest => GetString(ResourceConstant.String.automation_shizuku_not_granted),
                   ShizukuConnectState.PermanentlyDenied => GetString
                       (ResourceConstant.String.automation_shizuku_denied),
                   ShizukuConnectState.Unsupported => GetString(ResourceConstant.String.automation_shizuku_unsupported),
                   _                               => GetString(ResourceConstant.String.automation_shizuku_not_running)
               };
    }

    private void ConnectShizuku()
    {
        var state = ShizukuClient.RequestIfNeeded(out var probe);
        var line = ShizukuLine(probe);
        BindShizukuRow(probe);
        ShowOutput
            (
             state == ShizukuConnectState.CanRequest
                 ? GetString(ResourceConstant.String.automation_shizuku_requested)
                 : line
            );
        _bridge.Note($"shizuku connect: {state} (v{probe.Version}, uid {probe.Uid})");
    }

    private UiToolsView WithHostView(UiToolsView t)
    {
        if (_bridge.Runtime.HostUiToolsAtStart is not { } loaded) return t;
        return t with { LoadedByDsh = loaded, DshRestartNeeded = loaded != t.Registered };
    }

    private string UiToolsLine(UiToolsView t)
    {
        if (t.Conflict) return GetString(ResourceConstant.String.automation_tools_conflict);
        if (t.DshRestartNeeded)
            return GetString
                (
                 t.Registered
                     ? ResourceConstant.String.automation_tools_restart_on
                     : ResourceConstant.String.automation_tools_restart_off
                );
        if (t.LoadedByDsh == true) return GetString(ResourceConstant.String.automation_tools_live);
        return GetString
            (
             t.Registered
                 ? ResourceConstant.String.automation_tools_registered
                 : ResourceConstant.String.automation_tools_off
            );
    }

    private async Task SelfTestAsync()
    {
        Enable(false);
        ShowOutput(GetString(ResourceConstant.String.automation_selftest_running));
        var runtime = _bridge.Runtime;
        var r = await Task.Run(() => runtime.RunRelaySelfTestAsync(TimeSpan.FromSeconds(115), CancellationToken.None));
        Enable(true);
        var exit = r.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?";
        ShowOutput
            (
             r.ExitCode is null && r.Error is { } e
                 ? $"selftest FAILED {e}"
                 : $"exit={exit}{(r.Ok || r.Error is null ? "" : " · " + r.Error)}\n\n{r.Output}"
            );
        _bridge.Note($"relay selftest exit={exit}");
    }

    private void ShowOutput(string text)
    {
        if (IsDestroyed) return;
        _output.Text = text.TrimEnd();
        var visible = text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _outputDivider.Visibility = visible;
        _outputCard.Visibility = visible;
    }

    private void Enable(bool on)
    {
        _progress.Visibility = on ? ViewStates.Gone : ViewStates.Visible;
        foreach (var v in _actions)
        {
            v.Enabled = on;
            v.Alpha = on ? 1f : 0.38f;
        }
    }

    private sealed record UiToolsView(bool Registered, bool? LoadedByDsh, bool DshRestartNeeded, bool Conflict);
}
