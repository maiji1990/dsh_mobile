using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using _Microsoft.Android.Resource.Designer;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using DshMobile.App.Bridge;
using DshMobile.App.LocalNetwork;
using DshMobile.Application.LocalNetwork;
using DshMobile.App.Network;
using DshMobile.App.RuntimeUi;
using DshMobile.App.Terminal;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Application.Ui;
using DshMobile.Core.Ui;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Updates;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;

namespace DshMobile.App;

public sealed partial class MainActivity
{
    private LinearLayout _launchOverlayBody = null!;
    private TextView _phaseBadge = null!;
    private MaterialButton _terminalBtn = null!;
    private TextView _statusTitle = null!;
    private TextView _statusDetail = null!;
    private LinearProgressIndicator _progressBar = null!;
    private TextView _progressText = null!;
    private MaterialButton _primaryBtn = null!;
    private MaterialButton _cancelOrStopBtn = null!;
    private MaterialButtonToggleGroup _backendGroup = null!;
    private MaterialButton _backendPRootBtn = null!;
    private MaterialButton _backendChrootBtn = null!;
    private MaterialButton _backendDroidspacesBtn = null!;
    private TextView _backendHint = null!;
    private bool _selectingBackend;
    private string? _backendError;
    private MaterialButtonToggleGroup _channelGroup = null!;
    private MaterialButton _channelStableBtn = null!;
    private MaterialButton _channelPreviewBtn = null!;
    private MaterialButton _checkUpdatesBtn = null!;
    private MaterialButton _networkBtn = null!;
    private MaterialButton _importRuntimeBtn = null!;
    private MaterialButton _importDshBtn = null!;
    private MaterialButton _rollbackBtn = null!;
    private MaterialButton _toggleLogsBtn = null!;
    private MaterialButton _copyLogsBtn = null!;
    private LinearLayout _logsContainer = null!;
    private TextView _logsText = null!;
    private View _launchOverlayScroll = null!;
    private int _scrollBaseLeft;
    private int _scrollBaseTop;
    private int _scrollBaseRight;
    private int _scrollBaseBottom;

    private HomeAction? _primaryAction;
    private bool _logsExpanded;
    private bool _wasBusy;
    private sealed record LaunchFacts(bool RuntimeInstalled);
    private LaunchFacts? _facts;

    partial void InitLaunchOverlay()
    {
        _launchOverlayBody = FindViewById<LinearLayout>(ResourceConstant.Id.launch_overlay_body)!;
        Edges.ClampMaxWidth(_launchOverlayBody);
        // <include android:id="@+id/launch_overlay" /> 会覆盖根节点 ID launch_overlay_scroll，
        // _launchOverlay 本身即 view_launch_overlay.xml 根 NestedScrollView。
        _launchOverlayScroll = _launchOverlay;
        (_scrollBaseLeft, _scrollBaseTop, _scrollBaseRight, _scrollBaseBottom) =
            (_launchOverlayScroll.PaddingLeft, _launchOverlayScroll.PaddingTop, _launchOverlayScroll.PaddingRight, _launchOverlayScroll.PaddingBottom);

        _phaseBadge = FindViewById<TextView>(ResourceConstant.Id.launch_phase_badge)!;
        _terminalBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_terminal)!;
        _statusTitle = FindViewById<TextView>(ResourceConstant.Id.launch_status_title)!;
        _statusDetail = FindViewById<TextView>(ResourceConstant.Id.launch_status_detail)!;
        _progressBar = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.launch_progress)!;
        _progressText = FindViewById<TextView>(ResourceConstant.Id.launch_progress_text)!;
        _primaryBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_primary)!;
        _cancelOrStopBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_cancel_or_stop)!;
        _backendGroup = FindViewById<MaterialButtonToggleGroup>(ResourceConstant.Id.launch_backend_group)!;
        _backendPRootBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_backend_proot)!;
        _backendChrootBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_backend_chroot)!;
        _backendDroidspacesBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_backend_droidspaces)!;
        // Change orientation after the current layout pass so Android remeasures the card.
        _backendGroup.LayoutChange += (_, _) => _backendGroup.Post(() => FitBackendButtons(_backendGroup));
        _backendHint = FindViewById<TextView>(ResourceConstant.Id.launch_backend_hint)!;
        _channelGroup = FindViewById<MaterialButtonToggleGroup>(ResourceConstant.Id.launch_channel_group)!;
        _channelStableBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_channel_stable)!;
        _channelPreviewBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_channel_preview)!;
        _checkUpdatesBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_check_updates)!;
        _networkBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_network)!;
        _importRuntimeBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_import_runtime)!;
        _importDshBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_import_dsh)!;
        _rollbackBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_rollback)!;
        _toggleLogsBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_toggle_logs)!;
        _copyLogsBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_copy_logs)!;
        _logsContainer = FindViewById<LinearLayout>(ResourceConstant.Id.launch_logs_container)!;
        _logsText = FindViewById<TextView>(ResourceConstant.Id.launch_logs_text)!;

        _terminalBtn.Click += (_, _) =>
            StartActivity(new Intent(this, typeof(TerminalActivity)));
        _backendPRootBtn.Click += (_, _) => HandleBackendSelected(GuestBackend.PRoot);
        _backendChrootBtn.Click += (_, _) => HandleBackendSelected(GuestBackend.Chroot);
        _backendDroidspacesBtn.Click += (_, _) => HandleBackendSelected(GuestBackend.Droidspaces);

        _networkBtn.Click += (_, _) =>
        {
            if (IsFinishing || IsDestroyed || SupportFragmentManager.IsStateSaved) return;
            new LaunchNetworkBottomSheet().Show(SupportFragmentManager, LaunchNetworkBottomSheet.SheetTag);
        };

        _importRuntimeBtn.Click += (_, _) => RunImportWithStopPrompt(
            RuntimeImportFlow.RequestCode,
            () => RuntimeImportFlow.PickIntent());

        _importDshBtn.Click += (_, _) => RunImportWithStopPrompt(
            RuntimeImportFlow.DshRequestCode,
            () => RuntimeImportFlow.PickDshIntent());

        _rollbackBtn.Click += (_, _) => ConfirmRollback();
        _toggleLogsBtn.Click += (_, _) => ToggleLogs();
        _copyLogsBtn.Click += (_, _) => CopyRedactedLogs();
        _primaryBtn.Click += (_, _) => HandlePrimaryClick();
        _cancelOrStopBtn.Click += (_, _) => HandleCancelOrStopClick();
        _channelStableBtn.Click += (_, _) => HandleChannelSelected(ReleaseChannels.Stable);
        _channelPreviewBtn.Click += (_, _) => HandleChannelSelected(ReleaseChannels.Preview);
        _checkUpdatesBtn.Click += (_, _) => _ = CheckLaunchUpdatesAsync(onlineSetup: false);
    }

    partial void ApplyLaunchOverlayInsets(int contentTop, int contentBottom)
    {
        if (_launchOverlayScroll is null) return;
        _launchOverlayScroll.SetPadding(
            _scrollBaseLeft,
            _scrollBaseTop + contentTop,
            _scrollBaseRight,
            _scrollBaseBottom + contentBottom);
    }

    partial void OnLaunchStart()
    {
        RenderLaunchOverlay();
        _ = RefreshLaunchFactsAsync();
    }

    partial void OnLaunchBridgeChanged()
    {
        var status = _bridge.Status;
        var busy = IsBusy(status);
        if (_wasBusy && !busy)
            _ = RefreshLaunchFactsAsync();
        _wasBusy = busy;
        RenderLaunchOverlayOnUiThread();
    }

    partial void HandleLaunchOverlayBack(ref bool handled)
    {
        if (!_logsExpanded) return;
        _logsExpanded = false;
        RenderLogs();
        handled = true;
    }

    partial void RenderLaunchOverlay()
    {
        var status = _bridge.Status;
        RenderPhaseBadge(status);

        var (title, detail) = HostQuickControlSupport.Describe(this, _bridge, status);
        _primaryAction = status.Primary;

        // 检查失败已在对应通道的结果框和日志中展示。不要用它覆盖运行状态，尤其是在切换通道后。
        if (status.FailedOperation is { Operation: not HomeStatus.UpdateCheckOperation } failed)
        {
            title = Rows.Fmt(
                this,
                ResourceConstant.String.home_failed_operation,
                OperationNames.Label(this, failed.Operation));
            detail = BuildFailureDetail(failed);
        }
        else if (status.Phase == HomePhase.Ready && !string.IsNullOrWhiteSpace(_portalDiagnosticMessage))
        {
            title = "页面加载异常";
            detail = $"{_portalDiagnosticMessage}\n可重新加载对话页面，或查看运行日志排查。";
        }

        _statusTitle.Text = title;
        _statusDetail.Text = detail;
        RenderProgress();
        RenderBackend(status);
        RenderPrimaryButton(status);
        RenderCancelOrStopButton(status);
        RenderTools(status);
        RenderLogs();
    }

    private async Task RefreshLaunchFactsAsync()
    {
        try
        {
            var facts = await _bridge.Runtime.ReadFactsAsync(CancellationToken.None).ConfigureAwait(false);
            _facts = new LaunchFacts(facts.RuntimeInstalled);
        }
        catch
        {
            // 读取运行层事实失败时保留旧值，界面仍按当前桥接状态渲染。
        }

        try
        {
            RenderLaunchOverlayOnUiThread();
        }
        catch
        {
            // 界面已销毁或控件不可用时不再刷新，避免异步回调导致崩溃。
        }
    }

    private void RenderLaunchOverlayOnUiThread()
    {
        if (Looper.MyLooper() == Looper.MainLooper)
            RenderLaunchOverlay();
        else
            RunOnUiThread(RenderLaunchOverlay);
    }

    private static bool IsBusy(HomeStatus status)
        => status.Phase is HomePhase.Starting
            or HomePhase.WaitingForDsh
            or HomePhase.Stopping
            or HomePhase.Busy;

    private void RenderPhaseBadge(HomeStatus status)
    {
        var (label, tone) = status.Phase switch
        {
            HomePhase.NotInstalled => ("未安装", Rows.BadgeTone.Neutral),
            HomePhase.Stopped => ("已停止", Rows.BadgeTone.Neutral),
            HomePhase.Starting => ("启动中", Rows.BadgeTone.Warning),
            HomePhase.WaitingForDsh => ("等待 DSH", Rows.BadgeTone.Warning),
            HomePhase.Ready => ("已就绪", Rows.BadgeTone.Success),
            HomePhase.Stopping => ("停止中", Rows.BadgeTone.Warning),
            HomePhase.Busy => ("处理中", Rows.BadgeTone.Warning),
            HomePhase.Failed => ("失败", Rows.BadgeTone.Error),
            _ => ("未知", Rows.BadgeTone.Neutral)
        };
        Rows.SetBadge(_phaseBadge, label, tone);
    }

    private static string BuildFailureDetail(OperationOutcome failed)
        => OperationNames.Error(failed.Code, failed.Message);

    private void RenderProgress()
    {
        var progress = _bridge.Progress;
        if (progress is null || string.IsNullOrWhiteSpace(progress.Step))
        {
            if (IsBusy(_bridge.Status) || _portalStatusWaiting)
            {
                _progressBar.Visibility = ViewStates.Visible;
                _progressBar.Indeterminate = true;
                _progressText.Visibility = ViewStates.Gone;
            }
            else
            {
                _progressBar.Visibility = ViewStates.Gone;
                _progressText.Visibility = ViewStates.Gone;
            }
            return;
        }

        _progressBar.Visibility = ViewStates.Visible;
        _progressText.Visibility = ViewStates.Visible;

        if (progress.Total > 0)
        {
            var percent = (int)Math.Clamp(progress.Done * 100L / progress.Total, 0L, 100L);
            _progressBar.Indeterminate = false;
            _progressBar.Max = 100;
            _progressBar.Progress = percent;
            _progressText.Text = Rows.Fmt(
                this,
                ResourceConstant.String.home_detail_progress,
                progress.Step,
                percent);
        }
        else
        {
            _progressBar.Indeterminate = true;
            _progressText.Text = progress.Step;
        }
    }

    private bool ShouldReloadPortal()
        => _failed != null || _recovery.IsLocked || !_portalStatusWaiting;

    private void RenderPrimaryButton(HomeStatus status)
    {
        _primaryBtn.Visibility = ViewStates.Gone;
        _primaryBtn.Enabled = false;
        var busy = _selectingBackend || _bridge.IsBusy;

        if (status.Phase == HomePhase.Ready)
        {
            _primaryBtn.Visibility = ViewStates.Visible;
            _primaryBtn.Enabled = !busy;
            _primaryBtn.Text = GetString(
                ShouldReloadPortal()
                    ? ResourceConstant.String.launch_reload_chat
                    : ResourceConstant.String.home_action_open_chat);
            return;
        }

        if (_primaryAction == HomeAction.OnlineInstall)
        {
            _primaryBtn.Visibility = ViewStates.Visible;
            _primaryBtn.Enabled = !busy && !_bridge.Runtime.LayerMaintenanceBlocked;
            _primaryBtn.Text = GetString(ResourceConstant.String.home_action_online_setup);
        }
        else if (_primaryAction == HomeAction.Start)
        {
            _primaryBtn.Visibility = ViewStates.Visible;
            _primaryBtn.Enabled = !busy;
            _primaryBtn.Text = GetString(ResourceConstant.String.home_action_start);
            _primaryBtn.SetIconResource(ResourceConstant.Drawable.ic_play);
        }
        else if (_primaryAction == HomeAction.OpenChat)
        {
            _primaryBtn.Visibility = ViewStates.Visible;
            _primaryBtn.Enabled = !busy;
            _primaryBtn.Text = GetString(ResourceConstant.String.home_action_open_chat);
        }
    }

    private void HandlePrimaryClick()
    {
        var status = _bridge.Status;
        if (status.Phase == HomePhase.Ready)
        {
            if (ShouldReloadPortal())
                OpenOfficialChat(reload: true);
            else
                OpenOfficialChat();
            return;
        }

        if (_primaryAction == HomeAction.OnlineInstall)
            _ = CheckLaunchUpdatesAsync(onlineSetup: true);
        else if (_primaryAction == HomeAction.Start)
            _ = StartDshWithLanGateAsync();
    }

    private bool CanCheckLaunchUpdates(HomeStatus status) =>
        !_selectingBackend && !_stoppingInProgress && !_bridge.IsBusy && !IsBusy(status);

    private async Task CheckLaunchUpdatesAsync(bool onlineSetup)
    {
        if (!CanCheckLaunchUpdates(_bridge.Status) || (onlineSetup && _bridge.Runtime.LayerMaintenanceBlocked)) return;
        var channel = UiPrefs.UpdateChannel(this);
        try
        {
            var check = await _bridge.RunUpdateCheckForResultAsync(channel).ConfigureAwait(false);
            var snapshot = check is { Ok: true } ? _bridge.Updates.ReadCurrent(channel) : null;
            RunOnUiThread(() =>
            {
                if (ForegroundActivity != this || SupportFragmentManager.IsStateSaved ||
                    _launchOverlay.Visibility != ViewStates.Visible || channel != UiPrefs.UpdateChannel(this) ||
                    !CanCheckLaunchUpdates(_bridge.Status)) return;

                if (snapshot?.Plan is not { } plan)
                {
                    var failure = check is { Ok: false } ? check : snapshot?.Check;
                    UpdateUi.ShowCheckFailure(this, channel, failure?.Code ?? "UPDATE_CHECK_FAILED");
                    return;
                }

                // 首次配置且有可用运行层时才直达确认。若需要先升级应用，也要给用户明确入口。
                if (onlineSetup && plan.HasLayerWork)
                    UpdateUi.ShowConfirmInstallDialog(this, _bridge, snapshot);
                else
                    UpdateUi.ShowCheckResult(this, _bridge, snapshot);
            });
        }
        catch
        {
            ShowToastOnUi(OperationNames.Error("UPDATE_CHECK_FAILED", null));
        }
    }

    private async Task StartDshWithLanGateAsync()
    {
        var decision = LocalNetworkDecision.NotRequired;
        if (!UiPrefs.LanPermissionAsked(this))
        {
            UiPrefs.SetLanPermissionAsked(this, true);
            try
            {
                decision = await LocalNetworkAccess.EnsureAsync(this).ConfigureAwait(true);
            }
            catch (Exception e)
            {
                Log.Warn("DshMobile", "lan permission gate failed: " + e.GetType().Name);
            }
        }

        if (decision == LocalNetworkDecision.NeedsPermission)
            Toast.MakeText(this, GetString(ResourceConstant.String.lan_denied_toast), ToastLength.Long)?.Show();

        try
        {
            // 用户主动点击启动：标记本轮显式进入意愿，启动就绪后自动平滑进入受限门户。
            _portalEntry.Set(true);
            await _bridge.RunStartAsync().ConfigureAwait(true);
        }
        catch
        {
            _portalEntry.Set(false);
            ShowSafToast(ResourceConstant.String.launch_saf_failed);
        }
    }

    private bool IsDownloading(HomeStatus status)
        => status.Operation == HomeStatus.UpdateInstallOperation
            && _bridge.Progress?.Step == UpdatePhases.Downloading;

    private static bool CanStop(HomeStatus status)
        => status.Phase is HomePhase.Starting or HomePhase.WaitingForDsh or HomePhase.Ready
            || status.Secondary == HomeAction.Stop;

    private void RenderCancelOrStopButton(HomeStatus status)
    {
        if (IsDownloading(status))
        {
            _cancelOrStopBtn.Visibility = ViewStates.Visible;
            _cancelOrStopBtn.Enabled = true;
            _cancelOrStopBtn.Text = GetString(ResourceConstant.String.update_cancel);
            return;
        }

        if (_stoppingInProgress)
        {
            _cancelOrStopBtn.Visibility = ViewStates.Visible;
            _cancelOrStopBtn.Enabled = false;
            _cancelOrStopBtn.Text = "正在停止…";
            return;
        }

        if (CanStop(status))
        {
            _cancelOrStopBtn.Visibility = ViewStates.Visible;
            _cancelOrStopBtn.Enabled = true;
            _cancelOrStopBtn.Text = GetString(ResourceConstant.String.home_action_stop);
            return;
        }

        _cancelOrStopBtn.Visibility = ViewStates.Gone;
        _cancelOrStopBtn.Enabled = false;
    }

    private void HandleCancelOrStopClick()
    {
        var status = _bridge.Status;
        if (IsDownloading(status))
        {
            _bridge.CancelUpdate();
            return;
        }

        if (!CanStop(status) || _stoppingInProgress) return;

        // 点击停止：立即取消进入门户意愿并锁定按钮提示，随后异步执行可取消启动的停机流程。
        _portalEntry.Set(false);
        _stoppingInProgress = true;
        RenderLaunchOverlay();
        _ = RunStopFlowAsync();
    }

    private async Task RunStopFlowAsync()
    {
        try
        {
            await _bridge.RunStopAsync().ConfigureAwait(true);
        }
        catch
        {
            // 停机异常由 BridgeHost 记录并上报，界面在 finally 中恢复按钮与门户挂载状态。
        }
        finally
        {
            _stoppingInProgress = false;
            if (!IsFinishing && !IsDestroyed)
            {
                SyncPortalAttachment();
                RenderLaunchOverlay();
            }
        }
    }

    private int? BackendBlockReason(HomeStatus status)
    {
        if (_selectingBackend || _stoppingInProgress || IsBusy(status) || _bridge.IsBusy)
            return ResourceConstant.String.launch_backend_busy_hint;
        if (CanStop(status) || _bridge.Runtime.HostOwnsProcesses || _bridge.Runtime.Terminals.Count > 0)
            return ResourceConstant.String.launch_backend_active_hint;
        return null;
    }

    private void RenderBackend(HomeStatus status)
    {
        var blocked = BackendBlockReason(status);
        var backend = _bridge.Runtime.Backend;
        var (selected, label) = backend switch
        {
            GuestBackend.Chroot => (ResourceConstant.Id.launch_btn_backend_chroot, ResourceConstant.String.launch_backend_chroot_hint),
            GuestBackend.Droidspaces => (ResourceConstant.Id.launch_btn_backend_droidspaces, ResourceConstant.String.launch_backend_droidspaces_hint),
            _ => (ResourceConstant.Id.launch_btn_backend_proot, ResourceConstant.String.launch_backend_proot_hint)
        };
        _terminalBtn.Enabled = !_selectingBackend && backend == GuestBackend.PRoot;
        if (_backendGroup.CheckedButtonId != selected)
        {
            // MaterialButton ignores checked-state changes while disabled.
            EnableBackendButtons(true);
            _backendGroup.Check(selected);
        }
        EnableBackendButtons(blocked is null);
        var hint = GetString(label);
        if (blocked is { } reason && (backend != GuestBackend.Droidspaces || reason == ResourceConstant.String.launch_backend_busy_hint))
            hint = GetString(reason);
        if (_backendError == "DROIDSPACES_KERNEL_UNSUPPORTED")
            hint = GetString(ResourceConstant.String.launch_backend_kernel_unsupported);
        else if (_backendError is { } code)
            hint += "\n" + Rows.Fmt(this, ResourceConstant.String.launch_backend_error, code);
        else if (backend == GuestBackend.Chroot && blocked is null)
        {
            var failure = status.FailedOperation?.Code ?? status.ErrorCode;
            if (failure is "CHROOT_ROOT_REQUIRED" or "CHROOT_PAIR_FAILED")
                hint = GetString(ResourceConstant.String.launch_backend_chroot_pair);
            else if (failure == "CHROOT_ROOT_DENIED")
                hint = GetString(ResourceConstant.String.launch_backend_chroot_denied);
        }
        _backendHint.Text = hint;
    }

    // Reflow the whole group if the current font and window leave too little room
    // for the three names. MaterialButtonToggleGroup makes each label single-line.
    internal static void FitBackendButtons(MaterialButtonToggleGroup group)
    {
        if (group.Width <= 0) return;
        var needed = group.PaddingLeft + group.PaddingRight;
        for (var i = 0; i < group.ChildCount; i++)
        {
            if (group.GetChildAt(i) is not TextView button || button.Paint is not { } paint) return;
            needed += (int)Math.Ceiling(paint.MeasureText(button.Text ?? "")) +
                button.CompoundPaddingLeft + button.CompoundPaddingRight + 2;
        }

        var stack = needed > group.Width;
        var orientation = stack ? Orientation.Vertical : Orientation.Horizontal;
        if (group.Orientation == orientation) return;
        group.Orientation = orientation;
        for (var i = 0; i < group.ChildCount; i++)
        {
            var child = group.GetChildAt(i)!;
            if (child.LayoutParameters is not LinearLayout.LayoutParams lp) continue;
            lp.Width = stack ? ViewGroup.LayoutParams.MatchParent : ViewGroup.LayoutParams.WrapContent;
            lp.Weight = stack ? 0 : 1;
            child.LayoutParameters = lp;
        }
    }

    private void EnableBackendButtons(bool enabled)
    {
        _backendGroup.Enabled = _backendPRootBtn.Enabled = _backendChrootBtn.Enabled = _backendDroidspacesBtn.Enabled = enabled;
    }

    private void HandleBackendSelected(GuestBackend backend)
    {
        // Material toggles before Click. Keep the effective selection until the coordinator accepts a change.
        _backendError = null;
        RenderBackend(_bridge.Status);
        if (IsFinishing || IsDestroyed || SupportFragmentManager.IsStateSaved ||
            backend == _bridge.Runtime.Backend || BackendBlockReason(_bridge.Status) is not null) return;

        if (backend == GuestBackend.PRoot)
        {
            _ = SelectBackendAsync(backend);
            return;
        }

        var builder = new MaterialAlertDialogBuilder(this);
        var chroot = backend == GuestBackend.Chroot;
        builder.SetTitle(chroot ? ResourceConstant.String.launch_backend_chroot_title : ResourceConstant.String.launch_backend_confirm_title);
        builder.SetMessage(chroot ? ResourceConstant.String.launch_backend_chroot_message : ResourceConstant.String.launch_backend_confirm_message);
        builder.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { });
        builder.SetPositiveButton(ResourceConstant.String.launch_backend_confirm_action, (_, _) =>
            _ = SelectBackendAsync(backend));
        var dialog = builder.Create();
        dialog.Show();
        dialog.Window?.DecorView.FilterTouchesWhenObscured = true;
    }

    private async Task SelectBackendAsync(GuestBackend backend)
    {
        if (IsFinishing || IsDestroyed || BackendBlockReason(_bridge.Status) is not null) return;
        _selectingBackend = true;
        RenderLaunchOverlay();
        try
        {
            // Changing the execution backend never starts DSH or bypasses the existing installation flow.
            _backendError = await _bridge.Runtime.SelectBackendAsync(backend);
        }
        catch (Exception)
        {
            _backendError = "GUEST_BACKEND_SELECTION_FAILED";
        }
        finally
        {
            _selectingBackend = false;
            if (!IsFinishing && !IsDestroyed) RenderLaunchOverlay();
        }
    }

    private void RenderTools(HomeStatus status)
    {
        // Droidspaces 限制运行层写入。通道选择、只读检查和应用升级仍可用。
        var canCheck = CanCheckLaunchUpdates(status);
        var importsBlocked = _selectingBackend || _bridge.Runtime.LayerMaintenanceBlocked ||
            status.Phase is HomePhase.Stopping or HomePhase.Busy || status.Operation == HomeStatus.UpdateInstallOperation;
        _checkUpdatesBtn.Enabled = canCheck;
        _checkUpdatesBtn.Text = GetString(status.Operation == HomeStatus.UpdateCheckOperation
            ? ResourceConstant.String.launch_update_checking
            : ResourceConstant.String.update_check);
        _rollbackBtn.Enabled = !importsBlocked;
        _importRuntimeBtn.Enabled = !importsBlocked;
        _importDshBtn.Enabled = !importsBlocked;
        _channelGroup.Enabled = canCheck;
        _channelStableBtn.Enabled = canCheck;
        _channelPreviewBtn.Enabled = canCheck;
        SyncChannelSelection();

        _rollbackBtn.Visibility = _facts?.RuntimeInstalled == true
            ? ViewStates.Visible
            : ViewStates.Gone;
    }

    /// <summary>切换更新通道。只保存选择，检查由用户单独触发。</summary>
    private void HandleChannelSelected(string selectedChannel)
    {
        if (!CanCheckLaunchUpdates(_bridge.Status))
        {
            SyncChannelSelection();
            return;
        }

        if (selectedChannel == UiPrefs.UpdateChannel(this))
        {
            SyncChannelSelection();
            return;
        }

        UiPrefs.SetUpdateChannel(this, selectedChannel);
        RenderLaunchOverlay();
        Toast.MakeText
            (
             this,
             selectedChannel == ReleaseChannels.Preview
                 ? ResourceConstant.String.launch_channel_switched_preview
                 : ResourceConstant.String.launch_channel_switched_stable,
             ToastLength.Short
            )?.Show();
    }

    /// <summary>将通道切换组的选中态同步为当前生效通道（Check 不触发按钮 Click，不会重复回调）。</summary>
    private void SyncChannelSelection()
    {
        var channel = UiPrefs.UpdateChannel(this);
        var targetId = channel == ReleaseChannels.Preview
            ? ResourceConstant.Id.launch_btn_channel_preview
            : ResourceConstant.Id.launch_btn_channel_stable;
        if (_channelGroup.CheckedButtonId != targetId)
            _channelGroup.Check(targetId);
    }

    private void RunImportWithStopPrompt(int requestCode, Func<Intent> createIntent)
    {
        if (IsFinishing || IsDestroyed || SupportFragmentManager.IsStateSaved) return;

        var phase = _bridge.Status.Phase;
        var needsStop = phase is HomePhase.Ready or HomePhase.Starting or HomePhase.WaitingForDsh;
        if (!needsStop)
        {
            StartPicker(requestCode, createIntent);
            return;
        }

        new MaterialAlertDialogBuilder(this)
            .SetTitle(ResourceConstant.String.home_action_stop)!
            .SetMessage("当前服务正在运行，是否先停止再继续导入？")!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton(ResourceConstant.String.home_action_stop, (_, _) =>
            {
                _ = StopThenStartImportAsync(requestCode, createIntent);
            })
            .Show();
    }

    private async Task StopThenStartImportAsync(int requestCode, Func<Intent> createIntent)
    {
        try
        {
            await _bridge.RunStopAsync().ConfigureAwait(true);
        }
        catch
        {
            // 停止失败时仍尝试打开选择器，由后续导入流程校验状态。
        }

        StartPicker(requestCode, createIntent);
    }

    private void StartPicker(int requestCode, Func<Intent> createIntent)
    {
        try
        {
            var intent = createIntent();
            if (intent is null)
            {
                ShowSafToast(ResourceConstant.String.launch_saf_failed);
                return;
            }

            #pragma warning disable CS0618
            StartActivityForResult(intent, requestCode);
            #pragma warning restore CS0618
        }
        catch (ActivityNotFoundException)
        {
            ShowSafToast(ResourceConstant.String.launch_saf_failed);
        }
        catch
        {
            ShowSafToast(ResourceConstant.String.launch_saf_failed);
        }
    }

    private void ShowSafToast(int messageResId) => ShowToastOnUi(GetString(messageResId));

    private void ConfirmRollback()
    {
        new MaterialAlertDialogBuilder(this)
            .SetTitle(ResourceConstant.String.runtime_rollback_confirm_title)!
            .SetMessage(ResourceConstant.String.runtime_rollback_confirm)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton(ResourceConstant.String.runtime_rollback_action, (_, _) =>
            {
                _ = _bridge.RunRollbackAsync();
            })
            .Show();
    }

    private void ToggleLogs()
    {
        _logsExpanded = !_logsExpanded;
        RenderLogs();
    }

    private void RenderLogs()
    {
        var redacted = LogRedactor.Redact(_bridge.LogText);
        _logsText.Text = string.IsNullOrWhiteSpace(redacted)
            ? GetString(ResourceConstant.String.launch_logs_empty)
            : redacted;
        _logsContainer.Visibility = _logsExpanded ? ViewStates.Visible : ViewStates.Gone;
        _toggleLogsBtn.Text = GetString(_logsExpanded
            ? ResourceConstant.String.launch_logs_hide
            : ResourceConstant.String.launch_logs_show);
    }

    private void CopyRedactedLogs()
    {
        var redacted = LogRedactor.Redact(_bridge.LogText);
        var clipboard = GetSystemService(Context.ClipboardService) as ClipboardManager;
        if (clipboard is not null) clipboard.PrimaryClip = ClipData.NewPlainText("DSH Logs", redacted);
        Toast.MakeText(this, ResourceConstant.String.developer_log_copied, ToastLength.Short)?.Show();
    }
}
