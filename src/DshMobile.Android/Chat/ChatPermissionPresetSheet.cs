#region

using _Microsoft.Android.Resource.Designer;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using DshMobile.Agent.Engines;
using DshMobile.App.Automation;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Bridge;
using DshMobile.App.Ui;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Logging;
using DshMobile.Runtime.Hosting;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.MaterialSwitch;
using FragmentManager = AndroidX.Fragment.App.FragmentManager;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     会话权限合并弹层（全静态 XML <c>sheet_chat_permission_preset.xml</c>）。
///     上半区绑定 DSH 三项文件 / 命令预设；下半区仅在本地会话显示手机操控中继、四档策略、
///     临时授权与系统权限入口。所有控件与状态文本均来自 XML，代码只做文本 / 选中态 / 可见性绑定。
/// </summary>
internal sealed class ChatPermissionPresetSheet : BottomSheetDialogFragment
{
    /// <summary>FragmentManager 去重与查找使用的固定 tag。</summary>
    public const string SheetTag = "dsh.chat_permission_preset.sheet";

    private const string ArgCurrentPreset = "sheet.perm.current_preset";
    private const string ArgIsLocalSession = "sheet.perm.is_local_session";
    private const int TimedRefreshMs = 15_000;

    /// <summary>三项预设的固定展示顺序，与 XML 声明顺序一致。</summary>
    private static readonly string[] PresetOrder =
    [
        PermissionPresets.ReadOnly,
        PermissionPresets.WorkspaceWrite,
        PermissionPresets.DangerFullAccess
    ];

    /// <summary>四档策略的固定展示顺序，与 XML 中四行的声明顺序一致。</summary>
    private static readonly RelayPolicyMode[] ModeOrder =
    [
        RelayPolicyMode.Off,
        RelayPolicyMode.ReadOnly,
        RelayPolicyMode.SafeAsk,
        RelayPolicyMode.TimedSession
    ];

    private readonly ImageView[] _checks = new ImageView[3];
    private readonly View[] _rows = new View[3];
    private readonly View[] _modeRows = new View[4];
    private readonly RadioButton[] _modeRadios = new RadioButton[4];
    private readonly Action _timedRefresh;

    private View _a11yRow = null!;
    private BridgeHost _bridge = null!;
    private View _dshRestartCard = null!;
    private TextView _grantStatus = null!;
    private bool _isLocalSession;
    private View _notifyRow = null!;
    private Func<string, Task<bool>>? _onSelect;
    private View _overlayRow = null!;
    private View _relayRow = null!;
    private MaterialSwitch _relaySwitch = null!;
    private MaterialButton _restartDshButton = null!;
    private MaterialButton _revokeButton = null!;
    private View _root = null!;
    private bool _settingSwitch;
    private int _destroyed;

    public ChatPermissionPresetSheet()
    {
        _timedRefresh = OnTimedRefresh;
    }

    /// <summary>以固定 tag 打开合并弹层；已存在实例时不重复压栈。</summary>
    public static void Show
    (
        FragmentManager manager,
        string currentPreset,
        bool isLocalSession,
        Func<string, Task<bool>>? onSelect = null
    )
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is not null) return;

        var args = new Bundle();
        args.PutString(ArgCurrentPreset, currentPreset);
        args.PutBoolean(ArgIsLocalSession, isLocalSession);
        var sheet = new ChatPermissionPresetSheet
        {
            Arguments = args,
            _onSelect = onSelect
        };
        // 显式转 AndroidX 基类调用实例 Show，避免与静态辅助方法同名造成绑定歧义。
        ((AndroidX.Fragment.App.DialogFragment)sheet).Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
        _isLocalSession = Arguments?.GetBoolean(ArgIsLocalSession, false) ?? false;
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.sheet_chat_permission_preset, container, false)!;
        Edges.Pad(view, false, true);

        _root = view;
        _rows[0] = view.FindViewById(ResourceConstant.Id.sheet_perm_readonly_row)!;
        _rows[1] = view.FindViewById(ResourceConstant.Id.sheet_perm_workspace_row)!;
        _rows[2] = view.FindViewById(ResourceConstant.Id.sheet_perm_danger_row)!;
        _checks[0] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_readonly_check)!;
        _checks[1] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_workspace_check)!;
        _checks[2] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_danger_check)!;

        // 整行点击切换预设；勾选图标只做选中指示，不单独响应点击。
        for (var index = 0; index < _rows.Length; index++)
        {
            var preset = PresetOrder[index];
            _rows[index].Click += (_, _) => _ = SelectPresetAsync(preset);
        }

        // 手机操控仅在本地会话展示；远程 SSH 会话保留上半区并整体隐藏下半区。
        view.FindViewById(ResourceConstant.Id.sheet_perm_automation_section)!.Visibility =
            _isLocalSession ? ViewStates.Visible : ViewStates.Gone;
        if (_isLocalSession) BindAutomation(view);

        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        if (Dialog is BottomSheetDialog sheet)
        {
            // 内容较高：直接展开并禁止半收起，避免权限卡或底部按钮被折叠态裁掉。
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }

        RenderSelection();
        if (!_isLocalSession) return;

        // 重复 OnStart 前先解绑，保证只保留一份订阅。
        CsRelay.StateChanged -= OnRelayStateChanged;
        CsRelay.StateChanged += OnRelayStateChanged;
        _bridge.Changed -= OnBridgeChanged;
        _bridge.Changed += OnBridgeChanged;
        RenderAutomation();
    }

    public override void OnStop()
    {
        CsRelay.StateChanged -= OnRelayStateChanged;
        if (_bridge is not null) _bridge.Changed -= OnBridgeChanged;
        if (_root is not null) _root.RemoveCallbacks(_timedRefresh);
        base.OnStop();
    }

    public override void OnDestroyView()
    {
        if (Interlocked.Exchange(ref _destroyed, 1) == 0)
        {
            CsRelay.StateChanged -= OnRelayStateChanged;
            if (_bridge is not null) _bridge.Changed -= OnBridgeChanged;
            _root?.RemoveCallbacks(_timedRefresh);
        }

        base.OnDestroyView();
    }

    // ---------- DSH 操作权限预设 ----------

    /// <summary>按当前持久化预设刷新勾选态；配置变更后仍从 Arguments 恢复。</summary>
    private void RenderSelection()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        var selected = PermissionPresets.Normalize(CurrentPreset) ?? PermissionPresets.DangerFullAccess;
        for (var index = 0; index < _rows.Length; index++)
        {
            var active = string.Equals(PresetOrder[index], selected, StringComparison.Ordinal);
            _checks[index].Visibility = active ? ViewStates.Visible : ViewStates.Gone;
            _rows[index].Selected = active;
        }
    }

    private string CurrentPreset =>
        Arguments?.GetString(ArgCurrentPreset)
        ?? (ParentFragment as ChatFragment)?.CurrentPermissionPreset
        ?? PermissionPresets.DangerFullAccess;

    /// <summary>下发预设切换；成功后才关闭弹层，失败保留弹层并给出稳定错误提示。</summary>
    private async Task SelectPresetAsync(string preset)
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        // 已是当前预设时不重复下发命令，直接收起。
        if (string.Equals
            (
             PermissionPresets.Normalize(CurrentPreset) ?? PermissionPresets.DangerFullAccess,
             preset,
             StringComparison.Ordinal
            ))
        {
            DismissAllowingStateLoss();
            return;
        }

        // 首次打开用调用方回调；配置变更重建后回调丢失，回退到父 ChatFragment。
        Task<bool>? pending = _onSelect is not null
                                  ? _onSelect(preset)
                                  : ParentFragment is ChatFragment parent
                                      ? parent.SetPermissionPresetAsync(preset)
                                      : null;
        if (pending is null) return;

        var succeeded = await pending;
        if (Volatile.Read(ref _destroyed) != 0) return;

        if (succeeded)
        {
            Arguments?.PutString(ArgCurrentPreset, preset);
            DismissAllowingStateLoss();
            return;
        }

        Toast.MakeText
            (RequireContext(), ResourceConstant.String.chat_permission_switch_failed, ToastLength.Short)?.Show();
    }

    // ---------- 手机操控：绑定 ----------

    private void BindAutomation(View view)
    {
        _bridge = DshMobileApplication.Current.Bridge;

        // 中继总开关：绑定一次，后续只更新选中态与状态文本。
        _relayRow = view.FindViewById(ResourceConstant.Id.sheet_auto_relay_row)!;
        _relaySwitch = Rows.BindSwitchRow
            (
             _relayRow, ResourceConstant.Drawable.ic_phone,
             GetString(ResourceConstant.String.sheet_auto_relay_title),
             GetString(ResourceConstant.String.sheet_auto_relay_off_sub), false, OnRelaySwitchChanged
            );

        _dshRestartCard = view.FindViewById(ResourceConstant.Id.sheet_auto_dsh_restart_card)!;
        _restartDshButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_auto_restart_dsh_btn)!;
        _restartDshButton.Click += (_, _) => _ = RestartDshAsync();

        // 四档策略行：整行点击切换，RadioButton 仅作选中指示，不能自己抢点击。
        _modeRows[0] = view.FindViewById(ResourceConstant.Id.sheet_auto_mode_off)!;
        _modeRows[1] = view.FindViewById(ResourceConstant.Id.sheet_auto_mode_readonly)!;
        _modeRows[2] = view.FindViewById(ResourceConstant.Id.sheet_auto_mode_safe)!;
        _modeRows[3] = view.FindViewById(ResourceConstant.Id.sheet_auto_mode_timed)!;
        _modeRadios[0] = view.FindViewById<RadioButton>(ResourceConstant.Id.sheet_auto_mode_off_radio)!;
        _modeRadios[1] = view.FindViewById<RadioButton>(ResourceConstant.Id.sheet_auto_mode_readonly_radio)!;
        _modeRadios[2] = view.FindViewById<RadioButton>(ResourceConstant.Id.sheet_auto_mode_safe_radio)!;
        _modeRadios[3] = view.FindViewById<RadioButton>(ResourceConstant.Id.sheet_auto_mode_timed_radio)!;
        for (var index = 0; index < _modeRows.Length; index++)
        {
            var mode = ModeOrder[index];
            _modeRows[index].Click += (_, _) => OnModeSelected(mode);
        }

        _grantStatus = view.FindViewById<TextView>(ResourceConstant.Id.sheet_auto_grant_status)!;
        _revokeButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_auto_revoke_btn)!;
        _revokeButton.Click += (_, _) => OnRevokeClicked();

        // 系统权限行同样只绑定一次，之后只刷新副标题与状态徽标。
        _a11yRow = view.FindViewById(ResourceConstant.Id.sheet_auto_a11y_row)!;
        Rows.BindNavRow
            (
             _a11yRow, ResourceConstant.Drawable.ic_lock,
             GetString(ResourceConstant.String.sheet_auto_perm_a11y), null, OpenAccessibilitySettings
            );

        _overlayRow = view.FindViewById(ResourceConstant.Id.sheet_auto_overlay_row)!;
        Rows.BindNavRow
            (
             _overlayRow, ResourceConstant.Drawable.ic_open_in_new,
             GetString(ResourceConstant.String.sheet_auto_perm_overlay), null, OpenOverlaySettings
            );

        _notifyRow = view.FindViewById(ResourceConstant.Id.sheet_auto_notify_row)!;
        Rows.BindNavRow
            (
             _notifyRow, ResourceConstant.Drawable.ic_notification,
             GetString(ResourceConstant.String.sheet_auto_perm_notify), null, OpenNotificationSettings
            );

        view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_auto_open_full_btn)!.Click +=
            (_, _) => OpenFullAutomationSettings();
    }

    // ---------- 手机操控：中继总开关 ----------

    private void OnRelaySwitchChanged(bool on)
    {
        if (_settingSwitch) return;

        var context = RequireContext();
        if (on)
        {
            var (registered, stageError) = CsRelay.StartGuest(context, _bridge.Layout);
            _bridge.Note
                (
                 $"chat permission sheet: c# relay (guest) start; ui_* layer {(registered ? "registered" : stageError is null ? "conflict" : "not registered")}"
                );
            if (stageError is { } error)
                Toast.MakeText
                    (
                     context,
                     GetString
                         (ResourceConstant.String.automation_cs_guest_stage_failed, new Java.Lang.String(error)),
                     ToastLength.Long
                    )
                    ?.Show();
            else if (!registered)
                Toast.MakeText
                    (context, ResourceConstant.String.automation_cs_guest_conflict, ToastLength.Long)?.Show();
        }
        else
        {
            var removed = CsRelay.StopGuest(_bridge.Layout.UserDataDir);
            _bridge.Note
                ($"chat permission sheet: c# relay (guest) stop; ui_* layer {(removed ? "removed" : "left (not ours)")}");
        }

        RenderAutomation();
    }

    // ---------- 手机操控：四档策略 ----------

    private void OnModeSelected(RelayPolicyMode mode)
    {
        // 中继未开启时保持半透明禁用观感，但点击仍给出明确提示，不假装切换成功。
        if (CsRelay.Phase is RelayRuntimePhase.Stopped || CsRelay.Host is not { } host)
        {
            Toast.MakeText
                (RequireContext(), ResourceConstant.String.sheet_auto_mode_relay_required, ToastLength.Short)?.Show();
            return;
        }

        host.SetPolicyMode(mode);
        _bridge.Note($"chat permission sheet: policy mode -> {mode}");
        RenderAutomation();
    }

    private void RenderModes(bool relayOn, RelayPolicyMode mode)
    {
        for (var index = 0; index < _modeRows.Length; index++)
        {
            // 整行保持可点击以便提示“请先开启中继”，视觉上按禁用态半透明处理。
            _modeRows[index].Alpha = relayOn ? 1f : 0.38f;
            _modeRadios[index].Enabled = relayOn;
            _modeRadios[index].Checked = mode == ModeOrder[index];
        }
    }

    // ---------- 手机操控：临时授权 ----------

    private void OnRevokeClicked()
    {
        if (CsRelay.Host is not { } host) return;

        host.RevokeSessionGrants();
        _bridge.Note("chat permission sheet: session grants revoked");
        Toast.MakeText(RequireContext(), ResourceConstant.String.sheet_auto_revoked_toast, ToastLength.Short)?.Show();
        RenderAutomation();
    }

    private void RenderGrants(RelayHost? host, RelayPolicyStatus? status)
    {
        if (status is { Mode: RelayPolicyMode.TimedSession } timed)
        {
            var minutes = RemainingMinutes(timed);
            _grantStatus.Text = GetString
                (
                 ResourceConstant.String.sheet_auto_grant_timed_fmt, minutes, timed.RemainingSteps, timed.MaxSteps
                );
        }
        else if (status?.HasActiveSessionGrants == true)
        {
            _grantStatus.SetText(ResourceConstant.String.sheet_auto_grant_session_active);
        }
        else
        {
            _grantStatus.SetText(ResourceConstant.String.sheet_auto_grant_none);
        }

        var canRevoke = host is not null
                     && (status?.Mode == RelayPolicyMode.TimedSession || status?.HasActiveSessionGrants == true);
        _revokeButton.Enabled = canRevoke;
        _revokeButton.Alpha = canRevoke ? 1f : 0.38f;
    }

    private static int RemainingMinutes(RelayPolicyStatus status)
    {
        if (status.ExpiresAtMs is not { } expiresAtMs) return 0;
        // 限时托管的到期时刻使用单调时钟，不能与墙上时钟混算。
        var remainingMs = expiresAtMs - RelayClock.MonotonicNow();
        return remainingMs <= 0 ? 0 : (int)Math.Ceiling(remainingMs / 60_000d);
    }

    // ---------- 手机操控：系统权限 ----------

    private void RenderPermissions()
    {
        var context = RequireContext();

        var (a11ySubtitle, a11yBadge, a11yTone) = A11yStatus(context);
        ApplyPermissionRow(_a11yRow, a11ySubtitle, a11yBadge, a11yTone);

        var overlayGranted = Settings.CanDrawOverlays(context);
        var a11yBound = DshAccessibilityService.Instance is not null;
        var (overlaySubtitle, overlayBadge, overlayTone) = overlayGranted
            ? (Rows.AfterLabel(GetString(ResourceConstant.String.automation_overlay_granted)),
               GetString(ResourceConstant.String.automation_badge_granted), Rows.BadgeTone.Success)
            : a11yBound
                // 无障碍已绑定：后台可用 TYPE_ACCESSIBILITY_OVERLAY 直接弹窗，系统悬浮窗只是增强 / 备用。
                ? (Rows.AfterLabel(GetString(ResourceConstant.String.automation_overlay_ready_a11y)),
                   GetString(ResourceConstant.String.automation_badge_ready), Rows.BadgeTone.Success)
                : (Rows.AfterLabel(GetString(ResourceConstant.String.automation_overlay_not_granted)),
                   GetString(ResourceConstant.String.automation_badge_not_granted), Rows.BadgeTone.Neutral);
        ApplyPermissionRow(_overlayRow, overlaySubtitle, overlayBadge, overlayTone);

        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        var notifyEnabled = manager?.AreNotificationsEnabled() == true;
        ApplyPermissionRow
            (
             _notifyRow,
             GetString
                 (
                  notifyEnabled
                      ? ResourceConstant.String.sheet_auto_perm_notify_on
                      : ResourceConstant.String.sheet_auto_perm_notify_off
                 ),
             GetString
                 (
                  notifyEnabled
                      ? ResourceConstant.String.automation_badge_enabled
                      : ResourceConstant.String.automation_badge_missing
                 ),
             notifyEnabled ? Rows.BadgeTone.Success : Rows.BadgeTone.Neutral
            );
    }

    private static (string Subtitle, string Badge, Rows.BadgeTone Tone) A11yStatus(Context context)
    {
        if (DshAccessibilityService.Instance is not null)
            return (Rows.AfterLabel(context.GetString(ResourceConstant.String.automation_a11y_on)),
                    context.GetString(ResourceConstant.String.automation_badge_enabled), Rows.BadgeTone.Success);

        var package = context.PackageName!;
        var listed = (Settings.Secure.GetString
                          (context.ContentResolver, Settings.Secure.EnabledAccessibilityServices) ?? "")
                    .Split(':').Any(c => c.StartsWith(package + "/", StringComparison.OrdinalIgnoreCase));
        return listed
                   ? (Rows.AfterLabel(context.GetString(ResourceConstant.String.automation_a11y_not_bound)),
                      context.GetString(ResourceConstant.String.automation_badge_not_bound), Rows.BadgeTone.Warning)
                   : (Rows.AfterLabel(context.GetString(ResourceConstant.String.automation_a11y_off)),
                      context.GetString(ResourceConstant.String.automation_badge_missing), Rows.BadgeTone.Neutral);
    }

    private static void ApplyPermissionRow(View row, string subtitle, string badge, Rows.BadgeTone tone)
    {
        Rows.SetRowSubtitle(row, subtitle);
        Rows.SetBadge(row.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!, badge, tone);
    }

    private void OpenAccessibilitySettings()
    {
        var context = RequireContext();
        var component = new ComponentName(context.PackageName!, "dshmobile.relay.DshAccessibilityService")
            .FlattenToString();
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
        catch (Java.Lang.SecurityException)
        {
        }

        StartActivity(new Intent(Settings.ActionAccessibilitySettings));
    }

    private void OpenOverlaySettings()
    {
        var context = RequireContext();
        try
        {
            StartActivity
                (
                 new Intent
                     (Settings.ActionManageOverlayPermission, Android.Net.Uri.Parse("package:" + context.PackageName))
                );
        }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent(Settings.ActionManageOverlayPermission));
        }
    }

    private void OpenNotificationSettings()
    {
        var context = RequireContext();
        var details = new Intent("android.settings.APP_NOTIFICATION_SETTINGS");
        details.PutExtra("android.provider.extra.APP_PACKAGE", context.PackageName);
        try
        {
            StartActivity(details);
        }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent("android.settings.NOTIFICATION_SETTINGS"));
        }
    }

    private void OpenFullAutomationSettings()
    {
        var context = RequireContext();
        DismissAllowingStateLoss();
        StartActivity(new Intent(context, typeof(AutomationActivity)));
    }

    // ---------- 手机操控：DSH 重启 ----------

    private async Task RestartDshAsync()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        _restartDshButton.Enabled = false;
        _restartDshButton.SetText(ResourceConstant.String.sheet_auto_dsh_restarting);
        try
        {
            if (_bridge.Runtime.Host is { State: DshHostState.Ready })
            {
                var result = await _bridge.RunRestartForPluginsAsync(CancellationToken.None).ConfigureAwait(true);
                _bridge.Note($"chat permission sheet: DSH restart {(result.Ok ? "ok" : "FAILED " + result.Code)}");
            }
            else
            {
                // 宿主尚未就绪：走正常启动路径，启动后下一次 Render 会重新判断 ui_* 加载状态。
                await _bridge.RunStartAsync().ConfigureAwait(true);
                _bridge.Note("chat permission sheet: DSH not ready; start requested for ui_* tools");
            }
        }
#pragma warning disable CA1031 // 重启失败必须留在弹层内可见，不能把异常变成未观察任务。
        catch (Exception e)
#pragma warning restore CA1031
        {
            _bridge.Note($"chat permission sheet: DSH restart failed: {e.Message}");
        }
        finally
        {
            if (Volatile.Read(ref _destroyed) == 0)
            {
                _restartDshButton.SetText(ResourceConstant.String.sheet_auto_dsh_restart_btn);
                _restartDshButton.Enabled = true;
                RenderAutomation();
            }
        }
    }

    // ---------- 手机操控：渲染与生命周期 ----------

    private void RenderAutomation()
    {
        if (Volatile.Read(ref _destroyed) != 0 || !_isLocalSession || _bridge is null) return;

        var host = CsRelay.Host;
        var phase = CsRelay.Phase;
        var relayOn = phase is not RelayRuntimePhase.Stopped;
        var status = host?.PolicyStatus;
        var mode = status?.Mode ?? RelayPolicyMode.SafeAsk;

        _settingSwitch = true;
        _relaySwitch.Checked = relayOn;
        _settingSwitch = false;
        Rows.SetRowSubtitle(_relayRow, RelaySubtitle(phase, host));

        // 工具层已登记但当前 DSH 启动时未加载：必须重启后模型才可见 ui_* 工具。
        _dshRestartCard.Visibility = UiToolsRegistration.IsRegistered(_bridge.Layout.UserDataDir)
                                  && _bridge.Runtime.HostUiToolsAtStart is false
                                         ? ViewStates.Visible
                                         : ViewStates.Gone;

        RenderModes(relayOn, mode);
        RenderGrants(host, status);
        RenderPermissions();
        ScheduleTimedRefresh(mode);
    }

    private string RelaySubtitle(RelayRuntimePhase phase, RelayHost? host)
    {
        return phase switch
               {
                   RelayRuntimePhase.Starting => GetString(ResourceConstant.String.sheet_auto_relay_starting_sub),
                   RelayRuntimePhase.Running => GetString(ResourceConstant.String.sheet_auto_relay_on_sub),
                   RelayRuntimePhase.Degraded => GetString
                       (
                        ResourceConstant.String.sheet_auto_relay_degraded_sub, new Java.Lang.String
                            (host?.DegradedReason ?? "")
                       ),
                   _ => GetString(ResourceConstant.String.sheet_auto_relay_off_sub)
               };
    }

    private void ScheduleTimedRefresh(RelayPolicyMode mode)
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        _root.RemoveCallbacks(_timedRefresh);
        // 只有限时托管需要分钟级刷新；其他模式不保留任何定时任务。
        if (mode == RelayPolicyMode.TimedSession) _root.PostDelayed(_timedRefresh, TimedRefreshMs);
    }

    private void OnTimedRefresh()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        RenderAutomation();
    }

    private void OnRelayStateChanged()
    {
        PostRender();
    }

    private void OnBridgeChanged(object? sender, EventArgs e)
    {
        PostRender();
    }

    private void PostRender()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        var activity = Activity;
        if (activity is null) return;
        activity.RunOnUiThread
            (() =>
             {
                 // 事件可能在弹层销毁后才投递到 UI 线程，lambda 内部必须再次校验生命周期。
                 if (Volatile.Read(ref _destroyed) != 0) return;
                 RenderAutomation();
             }
            );
    }
}
