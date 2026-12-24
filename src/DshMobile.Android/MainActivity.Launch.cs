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
    private MaterialButtonToggleGroup _channelGroup = null!;
    private MaterialButton _channelStableBtn = null!;
    private MaterialButton _channelPreviewBtn = null!;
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
        _channelGroup = FindViewById<MaterialButtonToggleGroup>(ResourceConstant.Id.launch_channel_group)!;
        _channelStableBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_channel_stable)!;
        _channelPreviewBtn = FindViewById<MaterialButton>(ResourceConstant.Id.launch_btn_channel_preview)!;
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

        if (status.FailedOperation is { } failed)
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
        var busy = _bridge.IsBusy;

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
            _primaryBtn.Enabled = !busy;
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
            _ = StartOnlineInstallFlowAsync();
        else if (_primaryAction == HomeAction.Start)
            _ = StartDshWithLanGateAsync();
    }

    private async Task StartOnlineInstallFlowAsync()
    {
        try
        {
            var channel = UiPrefs.UpdateChannel(this);
            var check = await _bridge.RunUpdateCheckForResultAsync(channel).ConfigureAwait(false);
            RunOnUiThread(() =>
            {
                if (IsFinishing || IsDestroyed) return;
                if (check is { Ok: false })
                {
                    Toast.MakeText(
                        this,
                        OperationNames.Error(check.Code, check.Message),
                        ToastLength.Long)?.Show();
                    return;
                }

                if (check is not { Ok: true }) return;

                var plan = UpdatePlanner.Plan(check.Choices);
                if (!plan.HasWork)
                {
                    var detail = plan.Notes.Count > 0
                        ? string.Join('\n', plan.Notes)
                        : UpdateTransactionCodes.NothingToInstall;
                    new MaterialAlertDialogBuilder(this)
                        .SetIcon(ResourceConstant.Drawable.ic_info)!
                        .SetTitle(ResourceConstant.String.update_nothing_title)!
                        .SetMessage(detail)!
                        .SetPositiveButton(Android.Resource.String.Ok, (_, _) => { })
                        .Show();
                    return;
                }

                UpdateUi.ShowConfirmInstallDialog(this, _bridge, plan);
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
            _userRequestedEnterPortal = true;
            await _bridge.RunStartAsync().ConfigureAwait(true);
        }
        catch
        {
            _userRequestedEnterPortal = false;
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
        _userRequestedEnterPortal = false;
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

    private void RenderTools(HomeStatus status)
    {
        var importsBlocked = status.Phase is HomePhase.Stopping or HomePhase.Busy
            || status.Operation == HomeStatus.UpdateInstallOperation;
        _importRuntimeBtn.Enabled = !importsBlocked;
        _importDshBtn.Enabled = !importsBlocked;
        _channelGroup.Enabled = !importsBlocked;
        _channelStableBtn.Enabled = !importsBlocked;
        _channelPreviewBtn.Enabled = !importsBlocked;
        SyncChannelSelection();

        _rollbackBtn.Visibility = _facts?.RuntimeInstalled == true
            ? ViewStates.Visible
            : ViewStates.Gone;
    }

    /// <summary>处理用户在装前下载通道切换组上的勾选：忙碌时回退，否则持久化并刷新界面。</summary>
    private void HandleChannelSelected(string selectedChannel)
    {
        if (IsBusy(_bridge.Status) || _bridge.IsBusy)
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
