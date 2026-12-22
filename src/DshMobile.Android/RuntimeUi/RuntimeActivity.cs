#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Graphics;
using Android.Views;
using AndroidX.Core.Widget;
using DshMobile.App.Bridge;
using DshMobile.App.Files;
using DshMobile.App.Governance;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Application.Ui;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Supervision;
using DshMobile.Runtime.Updates;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Object = Java.Lang.Object;

#endregion

namespace DshMobile.App.RuntimeUi;

/// <summary>
///     运行环境页（ADR-0021 / UI Slice 4）：
///     全面迁入 <c>activity_runtime.xml</c> 4 张结构化功能卡，局部增量更新不再销毁重建整页；
///     保留 DSH 运行前导入防呆引导、Ed25519/SHA-256 在线更新事务安装/取消与系统治理指标。
/// </summary>
[Activity(Label = "@string/more_runtime", Exported = false)]
public sealed class RuntimeActivity : DshActivity
{
    /// <summary>从“更多 → 应用更新”或首页横幅进入时定位到在线更新卡片。</summary>
    public const string ExtraFocusUpdates = "runtime.extra.focus_updates";

    private MaterialSwitch _autoCheckSwitch = null!;
    private BridgeHost _bridge = null!;
    private MaterialButton _cancelBtn = null!;
    private View _cancelRow = null!;
    private MaterialButton _checkUpdateBtn = null!;
    private MaterialButton _copyUpdateBtn = null!;
    private TextView _dshVersion = null!;
    private TextView _exitValue = null!;

    private RuntimeFacts? _facts;
    private bool _focusUpdatesRequested;
    private TextView _heatValue = null!;
    private View _installBox = null!;
    private MaterialButton _installBtn = null!;
    private TextView _installSummary = null!;
    private string? _lastRenderedOffersSignature;
    private TextView _leasesValue = null!;
    private LinearLayout _offersContainer = null!;
    private TextView _opDetail = null!;
    private LinearProgressIndicator _phantomBar = null!;
    private PhantomProcessReport? _phantomBudget;
    private TextView _phantomDesc = null!;
    private MaterialButton _phantomDevBtn = null!;
    private TextView _appUpdateSummary = null!;
    private MaterialButton _appUpdateBtn = null!;
    private View _appUpdateBox = null!;
    private NestedScrollView _scroll = null!;
    private View _updatesSection = null!;

    private TextView _phantomRatio = null!;
    private TextView _phaseBadge = null!;
    private TextView _phaseDetail = null!;
    private LinearProgressIndicator _progress = null!;
    private int _renderPosted;

    private View _rowChannel = null!;

    private View _rowImportBundle = null!;
    private View _rowImportDsh = null!;
    private View _rowRollback = null!;
    private MaterialButton _startStopBtn = null!;
    private bool _suppressAutoCheckEvent;
    private View _tileFree = null!;
    private View _tileLastOp = null!;
    private View _tileLayers = null!;
    private View _tileShim = null!;
    private TextView _updateStatusText = null!;
    private bool _wasBusy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_runtime, ResourceConstant.String.more_runtime);
        _bridge = DshMobileApplication.Current.Bridge;
        _focusUpdatesRequested = Intent?.GetBooleanExtra(ExtraFocusUpdates, false) == true;
        _scroll = FindViewById<NestedScrollView>(ResourceConstant.Id.runtime_scroll)!;
        _updatesSection = FindViewById(ResourceConstant.Id.runtime_updates_section)!;

        _progress = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.runtime_progress)!;
        _phaseBadge = FindViewById<TextView>(ResourceConstant.Id.runtime_phase_badge)!;
        _dshVersion = FindViewById<TextView>(ResourceConstant.Id.runtime_dsh_version)!;
        _phaseDetail = FindViewById<TextView>(ResourceConstant.Id.runtime_phase_detail)!;
        _startStopBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_start_stop_btn)!;
        _startStopBtn.Click += (_, _) =>
        {
            if (_bridge.IsBusy) return;
            var s = _bridge.Status;
            if (s.Primary == HomeAction.Start)
                _ = _bridge.RunStartAsync();
            else if (s.Secondary == HomeAction.Stop) _ = _bridge.RunStopAsync();
        };

        _tileLayers = FindViewById(ResourceConstant.Id.runtime_tile_layers)!;
        _tileShim = FindViewById(ResourceConstant.Id.runtime_tile_shim)!;
        _tileFree = FindViewById(ResourceConstant.Id.runtime_tile_free)!;
        _tileLastOp = FindViewById(ResourceConstant.Id.runtime_tile_last_op)!;
        _opDetail = FindViewById<TextView>(ResourceConstant.Id.runtime_op_detail)!;

        _rowImportBundle = FindViewById(ResourceConstant.Id.runtime_row_import_bundle)!;
        Rows.BindNavRow
            (
             _rowImportBundle, ResourceConstant.Drawable.ic_folder, GetString(ResourceConstant.String.runtime_import),
             GetString(ResourceConstant.String.runtime_import_sub),
             () => RunImportWithStopPrompt(RuntimeImportFlow.PickIntent(), RuntimeImportFlow.RequestCode)
            );

        _rowImportDsh = FindViewById(ResourceConstant.Id.runtime_row_import_dsh)!;
        Rows.BindNavRow
            (
             _rowImportDsh, ResourceConstant.Drawable.ic_folder, GetString(ResourceConstant.String.runtime_import_dsh),
             GetString(ResourceConstant.String.runtime_import_dsh_sub),
             () => RunImportWithStopPrompt(RuntimeImportFlow.PickDshIntent(), RuntimeImportFlow.DshRequestCode)
            );

        _rowRollback = FindViewById(ResourceConstant.Id.runtime_row_rollback)!;
        Rows.BindNavRow
            (
             _rowRollback, ResourceConstant.Drawable.ic_history, GetString(ResourceConstant.String.runtime_rollback),
             GetString(ResourceConstant.String.runtime_rollback_sub), ConfirmRollback
            );

        _rowChannel = FindViewById(ResourceConstant.Id.runtime_row_channel)!;
        Rows.BindNavRow
            (
             _rowChannel, ResourceConstant.Drawable.ic_cloud, GetString(ResourceConstant.String.update_channel),
             null, ChooseChannel
            );

        var autoCheckRow = FindViewById(ResourceConstant.Id.runtime_row_auto_check)!;
        _autoCheckSwitch = Rows.BindSwitchRow
            (
             autoCheckRow, ResourceConstant.Drawable.ic_refresh, GetString(ResourceConstant.String.update_auto_check),
             null, UiPrefs.AutoCheckUpdatesEnabled(this), enabled =>
             {
                 if (_suppressAutoCheckEvent) return;
                 UiPrefs.SetAutoCheckUpdatesEnabled(this, enabled);
                 Render();
             }
            );

        _offersContainer = FindViewById<LinearLayout>(ResourceConstant.Id.runtime_update_offers_container)!;
        _installBox = FindViewById(ResourceConstant.Id.runtime_update_install_box)!;
        _installSummary = FindViewById<TextView>(ResourceConstant.Id.runtime_update_install_summary)!;
        _installBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_update_install_btn)!;
        _appUpdateBox = FindViewById(ResourceConstant.Id.runtime_app_update_box)!;
        _appUpdateSummary = FindViewById<TextView>(ResourceConstant.Id.runtime_app_update_summary)!;
        _appUpdateBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_app_update_btn)!;
        _cancelRow = FindViewById(ResourceConstant.Id.runtime_update_cancel_row)!;
        _cancelBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_update_cancel_btn)!;
        _cancelBtn.Click += (_, _) => _bridge.CancelUpdate();
        _updateStatusText = FindViewById<TextView>(ResourceConstant.Id.runtime_update_status_text)!;

        _copyUpdateBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_update_copy_btn)!;
        _copyUpdateBtn.Click += (_, _) =>
        {
            var cm = (ClipboardManager)GetSystemService(ClipboardService)!;
            cm.PrimaryClip = ClipData.NewPlainText("dshmobile update", _bridge.UpdateDiagnostics());
            Toast.MakeText(this, ResourceConstant.String.developer_log_copied, ToastLength.Short)!.Show();
        };
        _checkUpdateBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_update_check_btn)!;
        _checkUpdateBtn.Click += (_, _) =>
        {
            if (!_bridge.IsBusy) _ = _bridge.RunUpdateCheckAsync(UiPrefs.UpdateChannel(this));
        };

        _phantomRatio = FindViewById<TextView>(ResourceConstant.Id.runtime_gov_phantom_ratio)!;
        _phantomBar = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.runtime_gov_phantom_bar)!;
        _phantomDesc = FindViewById<TextView>(ResourceConstant.Id.runtime_gov_phantom_desc)!;
        _phantomDevBtn = FindViewById<MaterialButton>(ResourceConstant.Id.runtime_gov_dev_btn)!;
        _phantomDevBtn.Click += (_, _) => SystemGovernanceMonitor.OpenDeveloperOptionsForPhantomLimit(this);
        _heatValue = FindViewById<TextView>(ResourceConstant.Id.runtime_gov_heat_value)!;
        _leasesValue = FindViewById<TextView>(ResourceConstant.Id.runtime_gov_leases_value)!;
        _exitValue = FindViewById<TextView>(ResourceConstant.Id.runtime_gov_exit_value)!;
    }

    protected override void OnStart()
    {
        base.OnStart();
        _bridge.Changed += OnBridgeChanged;
        _ = ReadFactsAsync();
        Render();
        ScrollToUpdatesIfRequested();
    }

    protected override void OnStop()
    {
        _bridge.Changed -= OnBridgeChanged;
        base.OnStop();
    }

    private void OnBridgeChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) == 0)
            RunOnUiThread
                (() =>
                 {
                     Volatile.Write(ref _renderPosted, 0);
                     if (IsDestroyed) return;
                     if (_wasBusy && !_bridge.IsBusy) _ = ReadFactsAsync();
                     Render();
                 }
                );
    }

    private async Task ReadFactsAsync()
    {
        _facts = await _bridge.Runtime.ReadFactsAsync(CancellationToken.None);
        _phantomBudget = await Task.Run(SystemGovernanceMonitor.ObservePhantomProcessBudget);
        if (!IsDestroyed) Render();
    }

    private void Render()
    {
        var busy = _bridge.IsBusy;
        _wasBusy = busy;
        var status = _bridge.Status;
        _progress.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;

        var (phaseLabel, tone) = PhaseBadge(status);
        Rows.SetBadge(_phaseBadge, phaseLabel, tone);

        var version = _facts?.DshVersion ?? status.DshVersion;
        _dshVersion.Text = string.IsNullOrWhiteSpace
                               (version)
                               ? GetString(ResourceConstant.String.runtime_none)
                               : $"DSH {version}";
        if (status.Phase == HomePhase.Failed && status.ErrorCode is not null)
        {
            _phaseDetail.Visibility = ViewStates.Visible;
            _phaseDetail.Text = OperationNames.Error(status.ErrorCode, status.ErrorMessage);
        }
        else
        {
            _phaseDetail.Visibility = ViewStates.Gone;
        }

        if (status.Primary == HomeAction.Start)
        {
            _startStopBtn.Visibility = ViewStates.Visible;
            _startStopBtn.SetText(ResourceConstant.String.home_action_stop);
            _startStopBtn.SetText(ResourceConstant.String.op_start);
            _startStopBtn.Enabled = !busy;
        }
        else if (status.Secondary == HomeAction.Stop)
        {
            _startStopBtn.Visibility = ViewStates.Visible;
            _startStopBtn.SetText(ResourceConstant.String.op_stop);
            _startStopBtn.Enabled = !busy;
        }
        else
        {
            _startStopBtn.Visibility = ViewStates.Gone;
        }

        var f = _facts;
        Rows.BindMetricTile
            (
             _tileLayers, ResourceConstant.Drawable.ic_storage,
             GetString(ResourceConstant.String.runtime_tile_layers_label),
             f is null ? "…" :
             f.RuntimeInstalled ? GetString(ResourceConstant.String.runtime_installed) : GetString
                 (ResourceConstant.String.runtime_none)
            );
        Rows.BindMetricTile
            (
             _tileShim, ResourceConstant.Drawable.ic_link, GetString(ResourceConstant.String.runtime_tile_shim_label),
             f is null
                 ? "…"
                 : GetString(f.LinkShim ? ResourceConstant.String.runtime_ok : ResourceConstant.String.runtime_missing)
            );
        Rows.BindMetricTile
            (
             _tileFree, ResourceConstant.Drawable.ic_folder, GetString(ResourceConstant.String.runtime_tile_free_label),
             f is null ? "…" : f.FreeBytes < 0 ? "?" : FilesFragment.FormatSize(f.FreeBytes)
            );

        var lastOutcome = _bridge.LastOutcome is { } last
                       && last.Operation is HomeStatus.ImportOperation or HomeStatus.ImportDshOperation
                                                                       or "runtime.rollback"
                                                                       or HomeStatus.UpdateCheckOperation
                                                                       or HomeStatus.UpdateInstallOperation
                              ? last
                              : null;
        Rows.BindMetricTile
            (
             _tileLastOp,
             lastOutcome is null ? ResourceConstant.Drawable.ic_info :
             lastOutcome.Ok ? ResourceConstant.Drawable.ic_check_circle : ResourceConstant.Drawable.ic_error,
             GetString(ResourceConstant.String.runtime_tile_last_op_label),
             lastOutcome is null
                 ? GetString(ResourceConstant.String.runtime_tile_last_none)
                 : OperationNames.Label(this, lastOutcome.Operation)
            );

        if (busy && _bridge.CurrentOperation is { } op)
        {
            var progress = _bridge.Progress is { } p
                               ? p.Total > 0
                                     ? Rows.Fmt
                                         (
                                          this, ResourceConstant.String.home_detail_progress, p.Step,
                                          (int)Math.Clamp(p.Done * 100 / p.Total, 0, 100)
                                         )
                                     : p.Step
                               : "";
            _opDetail.Visibility = ViewStates.Visible;
            _opDetail.Text = Rows.Fmt(this, ResourceConstant.String.home_title_busy, OperationNames.Label(this, op))
                           + (string.IsNullOrEmpty(progress) ? "" : " · " + progress);
        }
        else if (lastOutcome is not null && (!lastOutcome.Ok || !string.IsNullOrWhiteSpace(lastOutcome.Message)))
        {
            _opDetail.Visibility = ViewStates.Visible;
            _opDetail.Text = lastOutcome.Ok
                                 ? Rows.Fmt
                                       (
                                        this, ResourceConstant.String.runtime_last_ok,
                                        OperationNames.Label(this, lastOutcome.Operation)
                                       ) + " · " + lastOutcome.Message
                                 : Rows.Fmt
                                       (
                                        this, ResourceConstant.String.runtime_last_failed,
                                        OperationNames.Label(this, lastOutcome.Operation)
                                       ) + " · " + OperationNames.Error(lastOutcome.Code, lastOutcome.Message);
        }
        else
        {
            _opDetail.Visibility = ViewStates.Gone;
        }

        Rows.SetRowEnabled(_rowImportBundle, !busy);
        Rows.SetRowEnabled(_rowImportDsh, !busy);
        Rows.SetRowEnabled(_rowRollback, !busy);

        RenderUpdates(busy);
        RenderGovernance();
    }

    private void RunImportWithStopPrompt(Intent pickerIntent, int requestCode)
    {
        if (_bridge.IsBusy) return;
        var phase = _bridge.Status.Phase;
        if (phase is HomePhase.Ready or HomePhase.Starting or HomePhase.WaitingForDsh)
        {
            new MaterialAlertDialogBuilder(this)
               .SetTitle(ResourceConstant.String.runtime_stop_before_import_title)!
               .SetMessage(ResourceConstant.String.runtime_stop_before_import_msg)!
               .SetPositiveButton
                    (
                     ResourceConstant.String.runtime_stop_before_import_action,
                     (_, _) => _ = StopAndPickAsync(pickerIntent, requestCode)
                    )
               .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
               .Show();
            return;
        }
#pragma warning disable CS0618
        StartActivityForResult(pickerIntent, requestCode);
#pragma warning restore CS0618
    }

    private async Task StopAndPickAsync(Intent pickerIntent, int requestCode)
    {
        await _bridge.RunStopAsync();
        if (!IsDestroyed && _bridge.Status.Phase is HomePhase.Stopped or HomePhase.NotInstalled)
        {
#pragma warning disable CS0618
            StartActivityForResult(pickerIntent, requestCode);
#pragma warning restore CS0618
        }
    }

    private void RenderUpdates(bool busy)
    {
        var channel = UiPrefs.UpdateChannel(this);
        Rows.SetBadge
            (
             _rowChannel.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!,
             GetString
                 (
                  channel == "preview"
                      ? ResourceConstant.String.runtime_channel_preview_short
                      : ResourceConstant.String.runtime_channel_stable_short
                 ),
             channel == "preview" ? Rows.BadgeTone.Warning : Rows.BadgeTone.Primary
            );
        Rows.SetRowSubtitle
            (
             _rowChannel,
             GetString
                 (
                  channel == "preview"
                      ? ResourceConstant.String.update_channel_preview
                      : ResourceConstant.String.update_channel_stable
                 )
            );
        Rows.SetRowEnabled(_rowChannel, !busy);

        var autoCheck = UiPrefs.AutoCheckUpdatesEnabled(this);
        _suppressAutoCheckEvent = true;
        _autoCheckSwitch.Checked = autoCheck;
        _autoCheckSwitch.Enabled = !busy;
        _suppressAutoCheckEvent = false;
        Rows.SetRowSubtitle
            (
             FindViewById(ResourceConstant.Id.runtime_row_auto_check)!,
             GetString
                 (
                  autoCheck
                      ? ResourceConstant.String.update_auto_check_on
                      : ResourceConstant.String.update_auto_check_off
                 )
            );

        _checkUpdateBtn.Enabled = !busy;
        _copyUpdateBtn.Enabled = true;

        var downloading = busy
                       && _bridge.CurrentOperation == HomeStatus.UpdateInstallOperation
                       && _bridge.Progress is { Step: UpdatePhases.Downloading };
        _cancelRow.Visibility = downloading ? ViewStates.Visible : ViewStates.Gone;

        var sig = _bridge.LastCheck is { Ok: true } check && _bridge.LastCheckChannel == channel
                      ? $"ok:{channel}:{string.Join(';', check.Choices.Select(c => $"{c.Kind}={c.Installed}:{string.Join(',', c.Offers.Take(3).Select(o => o.Artifact.Version + o.BlockedBy))}"))}:{_facts?.DshVersion}"
                      : _bridge.LastCheck is { Ok: false } fail && _bridge.LastCheckChannel == channel
                          ? $"err:{channel}:{fail.Code}:{fail.Message}"
                          : "none";

        if (!string.Equals(sig, _lastRenderedOffersSignature, StringComparison.Ordinal))
        {
            _lastRenderedOffersSignature = sig;
            _offersContainer.RemoveAllViews();
            if (_bridge.LastCheck is { Ok: true } okCheck && _bridge.LastCheckChannel == channel)
            {
                _offersContainer.Visibility = ViewStates.Visible;
                var plan = UpdatePlanner.Plan(okCheck.Choices);
                foreach (var c in okCheck.Choices)
                {
                    var offered = c.Offers.Count == 0
                                      ? GetString(ResourceConstant.String.update_none_offered)
                                      : string.Join
                                          (
                                           ", ",
                                           c.Offers.Take(3).Select
                                               (o => o.Artifact.Version + (o.BlockedBy is null ? "" : " ✕"))
                                          );
                    var detail = Rows.Fmt
                        (
                         this, ResourceConstant.String.update_row_detail,
                         c.Installed ?? GetString(ResourceConstant.String.runtime_none), offered
                        );
                    var note = plan.Notes.FirstOrDefault(n => n.StartsWith(c.Kind + " ", StringComparison.Ordinal));
                    var item = LayoutInflater.Inflate
                        (ResourceConstant.Layout.item_runtime_update_offer, _offersContainer, false)!;
                    item.FindViewById<ImageView>(ResourceConstant.Id.offer_icon)!.SetImageResource(KindIcon(c.Kind));
                    item.FindViewById<TextView>(ResourceConstant.Id.offer_title)!.Text = KindTitle(c.Kind);
                    item.FindViewById<TextView>(ResourceConstant.Id.offer_detail)!.Text =
                        note is null ? detail : detail + "\n" + note;
                    _offersContainer.AddView(item);
                }

                if (plan.HasLayerWork)
                {
                    _installBox.Visibility = ViewStates.Visible;
                    var titleId = plan.Runtime is not null && plan.Dsh is not null
                                      ? ResourceConstant.String.update_install_combined
                                      : plan.Runtime is not null
                                          ? ResourceConstant.String.update_install_runtime
                                          : ResourceConstant.String.update_install_dsh;
                    _installBtn.SetText(titleId);
                    _installSummary.Text = Rows.Fmt
                        (
                         this, ResourceConstant.String.update_install_plan_sub, UpdateUi.LayerDigestHint(plan),
                         UpdateUi.LayerMiB(plan)
                        );
                    _installBtn.SetOnClickListener
                        (
                         new ActionClickListener
                             (() =>
                              {
                                  if (!_bridge.IsBusy) UpdateUi.ShowConfirmInstallDialog(this, _bridge, plan);
                              }
                             )
                        );
                }
                else
                {
                    _installBox.Visibility = ViewStates.Gone;
                }

                if (plan.App is { } appArtifact)
                {
                    _appUpdateBox.Visibility = ViewStates.Visible;
                    _appUpdateSummary.Text = Rows.Fmt
                        (
                         this, ResourceConstant.String.update_app_install_summary, appArtifact.Version,
                         UpdateUi.ArtifactMiB(appArtifact), UpdateUi.DigestPrefix(appArtifact.Sha256)
                        );
                    _appUpdateBtn.SetText(ResourceConstant.String.update_app_install_action);
                    _appUpdateBtn.SetOnClickListener
                        (
                         new ActionClickListener
                             (() =>
                              {
                                  if (!_bridge.IsBusy)
                                      UpdateUi.ShowConfirmAppUpdateDialog(this, _bridge, appArtifact);
                              }
                             )
                        );
                }
                else
                {
                    _appUpdateBox.Visibility = ViewStates.Gone;
                }
            }
            else if (_bridge.LastCheck is { Ok: false } errCheck && _bridge.LastCheckChannel == channel)
            {
                _offersContainer.Visibility = ViewStates.Visible;
                _installBox.Visibility = ViewStates.Gone;
                _appUpdateBox.Visibility = ViewStates.Gone;
                var item = LayoutInflater.Inflate
                    (ResourceConstant.Layout.item_runtime_update_offer, _offersContainer, false)!;
                item.FindViewById<ImageView>(ResourceConstant.Id.offer_icon)!.SetImageResource
                    (ResourceConstant.Drawable.ic_error);
                item.FindViewById<TextView>(ResourceConstant.Id.offer_title)!.SetText
                    (ResourceConstant.String.update_check_failed);
                item.FindViewById<TextView>(ResourceConstant.Id.offer_detail)!.Text = OperationNames.Error
                    (errCheck.Code, errCheck.Message);
                _offersContainer.AddView(item);
            }
            else
            {
                _offersContainer.Visibility = ViewStates.Gone;
                _installBox.Visibility = ViewStates.Gone;
                _appUpdateBox.Visibility = ViewStates.Gone;
            }
        }

        _installBtn.Enabled = !busy;
        _appUpdateBtn.Enabled = !busy;

        if (_bridge.UpdateInstaller.LastState is { } lastUpdate)
        {
            _updateStatusText.Visibility = ViewStates.Visible;
            var detail = lastUpdate.Code is null
                             ? lastUpdate.Message
                             : OperationNames.Error(lastUpdate.Code, lastUpdate.Message);
            _updateStatusText.Text = Rows.Fmt
                                         (
                                          this, ResourceConstant.String.update_last, lastUpdate.Kind,
                                          lastUpdate.Version, lastUpdate.Phase
                                         )
                                   + (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + detail);
        }
        else
        {
            _updateStatusText.Visibility = ViewStates.Gone;
        }
    }

    /// <summary>“更多 → 应用更新”或首页横幅进入时，首次显示后平滑滚动到在线更新卡片。</summary>
    private void ScrollToUpdatesIfRequested()
    {
        if (!_focusUpdatesRequested) return;
        _focusUpdatesRequested = false;
        var offset = (int)(8 * (Resources?.DisplayMetrics?.Density ?? 1f));
        _scroll.Post
            (() =>
             {
                 if (IsDestroyed) return;
                 _scroll.SmoothScrollTo(0, Math.Max(0, _updatesSection.Top - offset));
             }
            );
    }

    private void RenderGovernance()
    {
        if (_phantomBudget is { Unsupported: false } budget)
        {
            _phantomRatio.Text = Rows.Fmt
                (this, ResourceConstant.String.runtime_phantom_ratio_fmt, budget.ChildProcessCount, budget.Limit);
            _phantomBar.Visibility = ViewStates.Visible;
            _phantomBar.Max = Math.Max(1, budget.Limit);
            _phantomBar.Progress = Math.Clamp(budget.ChildProcessCount, 0, Math.Max(1, budget.Limit));
            var indicatorColor = Rows.Color
                (
                 _phantomBar,
                 budget.NearLimit ? Android.Resource.Attribute.ColorError : ResourceConstant.Attribute.colorPrimary
                );
            _phantomBar.SetIndicatorColor(indicatorColor);
            _phantomDesc.Text = budget.NearLimit
                                    ? Rows.Fmt
                                        (
                                         this, ResourceConstant.String.governance_phantom_warn_fmt,
                                         budget.ChildProcessCount, budget.Limit
                                        )
                                    : Rows.Fmt
                                        (
                                         this, ResourceConstant.String.governance_phantom_fmt, budget.ChildProcessCount,
                                         budget.Limit
                                        );
            _phantomDesc.SetTextColor
                (
                 new Color
                     (
                      Rows.Color
                          (
                           _phantomDesc,
                           budget.NearLimit
                               ? Android.Resource.Attribute.ColorError
                               : ResourceConstant.Attribute.colorOnSurfaceVariant
                          )
                     )
                );
        }
        else
        {
            _phantomRatio.Text = "--";
            _phantomBar.Visibility = ViewStates.Gone;
            _phantomDesc.SetText(ResourceConstant.String.governance_phantom_unsupported);
            _phantomDesc.SetTextColor
                (new Color(Rows.Color(_phantomDesc, ResourceConstant.Attribute.colorOnSurfaceVariant)));
        }

        _phantomDevBtn.Visibility = OperatingSystem.IsAndroidVersionAtLeast(34) ? ViewStates.Visible : ViewStates.Gone;

        var heat = _bridge.Governance.CurrentHeatGovernance();
        var tierLabel = GetString
            (
             heat.Tier switch
             {
                 HeatTier.Moderate => ResourceConstant.String.governance_heat_moderate,
                 HeatTier.Severe   => ResourceConstant.String.governance_heat_severe,
                 HeatTier.Critical => ResourceConstant.String.governance_heat_critical,
                 _                 => ResourceConstant.String.governance_heat_nominal
             }
            );
        var warmupLabel = GetString
            (
             heat.AllowBackgroundWarmup
                 ? ResourceConstant.String.governance_heat_allow
                 : ResourceConstant.String.governance_heat_suppress
            );
        _heatValue.Text = Rows.Fmt
            (this, ResourceConstant.String.governance_heat_fmt, tierLabel, warmupLabel, heat.MaxBackgroundConcurrency);

        var leases = _bridge.Governance.Leases.Snapshot();
        var webMode = _bridge.Runtime.Host?.WebPrimary == true || _bridge.BrowserSelected;
        var idleLabel = webMode
                            ? ResourceConstant.String.governance_leases_web_unknown
                            : ResourceConstant.String.governance_leases_idle;
        _leasesValue.Text = leases.Count == 0
                                ? GetString(idleLabel)
                                : Rows.Fmt
                                    (
                                     this,
                                     webMode
                                         ? ResourceConstant.String.governance_leases_web_unknown_active_fmt
                                         : ResourceConstant.String.governance_leases_active_fmt,
                                     leases.Count,
                                     string.Join(", ", leases.Select(l => l.Kind.ToString()).Distinct())
                                    );

        var lastExit = _bridge.Governance.LastExitAssessment;
        var isMemLimited = lastExit.Kind == HistoricalExitKind.MemoryLimited;
        _exitValue.SetText
            (
             isMemLimited
                 ? ResourceConstant.String.governance_exit_memory_limited
                 : ResourceConstant.String.governance_exit_none
            );
        _exitValue.SetTextColor
            (
             new Color
                 (
                  Rows.Color
                      (
                       _exitValue,
                       isMemLimited ? Android.Resource.Attribute.ColorError : ResourceConstant.Attribute.colorOnSurface
                      )
                 )
            );
    }

    private (string Label, Rows.BadgeTone Tone) PhaseBadge(HomeStatus s)
    {
        return s.Phase switch
               {
                   HomePhase.NotInstalled => (GetString(ResourceConstant.String.home_label_not_installed),
                                              Rows.BadgeTone.Neutral),
                   HomePhase.Stopped => (GetString(ResourceConstant.String.home_label_stopped), Rows.BadgeTone.Neutral),
                   HomePhase.Starting or HomePhase.WaitingForDsh => (GetString
                                                                         (ResourceConstant.String.home_label_starting),
                                                                     Rows.BadgeTone.Warning),
                   HomePhase.Ready => (GetString(ResourceConstant.String.home_label_ready), Rows.BadgeTone.Success),
                   HomePhase.Stopping => (GetString(ResourceConstant.String.home_label_stopping),
                                          Rows.BadgeTone.Warning),
                   HomePhase.Busy => (GetString(ResourceConstant.String.home_label_busy), Rows.BadgeTone.Warning),
                   _              => (GetString(ResourceConstant.String.home_label_failed), Rows.BadgeTone.Error)
               };
    }

    private static int KindIcon(string kind)
    {
        return kind switch
               {
                   "runtime" => ResourceConstant.Drawable.ic_storage,
                   "node"    => ResourceConstant.Drawable.ic_code,
                   "dsh"     => ResourceConstant.Drawable.ic_terminal,
                   _         => ResourceConstant.Drawable.ic_phone
               };
    }

    private string KindTitle(string kind)
    {
        return GetString
            (
             kind switch
             {
                 "runtime" => ResourceConstant.String.update_kind_runtime,
                 "node"    => ResourceConstant.String.update_kind_node,
                 "dsh"     => ResourceConstant.String.update_kind_dsh,
                 _         => ResourceConstant.String.update_kind_app
             }
            );
    }

    private void ChooseChannel()
    {
        string[] values = ["stable", "preview"];
        string[] labels =
        [
            GetString(ResourceConstant.String.update_channel_stable),
            GetString(ResourceConstant.String.update_channel_preview)
        ];
        new MaterialAlertDialogBuilder(this)
           .SetTitle(ResourceConstant.String.update_channel)!
           .SetSingleChoiceItems
                (
                 labels, Array.IndexOf(values, UiPrefs.UpdateChannel(this)), (d, e) =>
                 {
                     UiPrefs.SetUpdateChannel(this, values[e.Which]);
                     (d as IDialogInterface)?.Dismiss();
                     _lastRenderedOffersSignature = null;
                     Render();
                 }
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    /// <summary>MIGRATION row 18: put the previous runtime body back (C#), after an explicit confirmation.</summary>
    private void ConfirmRollback()
    {
        new MaterialAlertDialogBuilder(this)
           .SetIcon(ResourceConstant.Drawable.ic_history)!
           .SetTitle(ResourceConstant.String.runtime_rollback_confirm_title)!
           .SetMessage(ResourceConstant.String.runtime_rollback_confirm)!
           .SetPositiveButton
                (ResourceConstant.String.runtime_rollback_action, (_, _) => _ = _bridge.RunRollbackAsync())
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data is not { } uri) return;
        if (requestCode == RuntimeImportFlow.RequestCode)
            _ = RuntimeImportFlow.ImportAsync(uri);
        else if (requestCode == RuntimeImportFlow.DshRequestCode) _ = RuntimeImportFlow.ImportDshAsync(uri);
    }

    private sealed class ActionClickListener(Action action) : Object, View.IOnClickListener
    {
        public void OnClick(View? v)
        {
            action();
        }
    }
}
