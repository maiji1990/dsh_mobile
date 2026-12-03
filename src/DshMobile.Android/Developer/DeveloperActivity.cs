#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Util;
using Android.Views;
using DshMobile.App.Bridge;
using DshMobile.App.Terminal;
using DshMobile.App.Ui;
using DshMobile.Runtime.Updates;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;

#endregion

namespace DshMobile.App.Developer;

/// <summary>
///     开发者选项页（ADR-0021 / UI Slice 4）：
///     全 XML 化布局（<c>activity_developer.xml</c>），诊断工具分组、日志卡片头部就近集成复制/清空/全屏查看、
///     底部固定危险色「关闭开发者选项」动作卡，不再使用代码拼装卡片或被超长日志挤出视野。
/// </summary>
[Activity(Label = "@string/developer_title", Exported = false)]
public sealed class DeveloperActivity : DshActivity
{
    private readonly List<View> _tools = [];
    private BridgeHost _bridge = null!;
    private TextView _log = null!;
    private LinearProgressIndicator _progress = null!;
    private int _renderPosted;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_developer, ResourceConstant.String.developer_title);
        _bridge = DshMobileApplication.Current.Bridge;
        _progress = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.developer_progress)!;
        _log = FindViewById<TextView>(ResourceConstant.Id.dev_log_text)!;

        BindTool
            (
             ResourceConstant.Id.dev_row_info, ResourceConstant.Drawable.ic_info, ResourceConstant.String.dev_info,
             ResourceConstant.String.dev_info_sub, () => _ = _bridge.RunInfoAsync()
            );
        BindTool
            (
             ResourceConstant.Id.dev_row_diag, ResourceConstant.Drawable.ic_build, ResourceConstant.String.dev_diag,
             ResourceConstant.String.dev_diag_sub, () => _ = _bridge.RunDiagnosticsAsync()
            );
        BindTool
            (
             ResourceConstant.Id.dev_row_probe, ResourceConstant.Drawable.ic_code, ResourceConstant.String.dev_probe,
             ResourceConstant.String.dev_probe_sub, () => _ = _bridge.RunProbesAsync()
            );
        BindTool
            (
             ResourceConstant.Id.dev_row_pty, ResourceConstant.Drawable.ic_terminal, ResourceConstant.String.dev_pty,
             ResourceConstant.String.dev_pty_sub, ConfirmPtyProbe
            );

        // 实验开关：对话页插件槽（ADR-0046）。原生面板已转正（ADR-0048），不再有面板开关。
        // 只写入 UI 偏好，不触碰权限或安全门禁。
        var chatSlotsRow = FindViewById(ResourceConstant.Id.dev_row_exp_chat_slots)!;
        Rows.BindSwitchRow
            (
             chatSlotsRow,
             ResourceConstant.Drawable.ic_extension,
             GetString(ResourceConstant.String.dev_exp_chat_slots),
             GetString(ResourceConstant.String.dev_exp_chat_slots_sub),
             UiPrefs.ChatPluginSlotsEnabled(this),
             enabled =>
             {
                 UiPrefs.SetChatPluginSlotsEnabled(this, enabled);
                 // 切换后立即按新偏好刷新对话页插件槽，避免必须重新进入对话页才生效。
                 _ = _bridge.Agent.RefreshChatPluginSlotsAsync(true);
             }
            );
        _tools.Add(chatSlotsRow);

        #if DSH_DIAGNOSTICS
        var expRow = FindViewById(Resource.Id.dev_row_experiments)!;
        FindViewById(Resource.Id.dev_experiments_divider)!.Visibility = ViewStates.Visible;
        expRow.Visibility = ViewStates.Visible;
        Rows.BindNavRow
            (
             expRow, Resource.Drawable.ic_code, GetString(Resource.String.dev_experiments),
             GetString(Resource.String.dev_experiments_sub), () =>
             {
                 if (!_bridge.IsBusy)
                 {
                     StartActivity(new Intent(this, typeof(StartupExperimentActivity)));
                 }
             }
            );
        _tools.Add(expRow);
        #endif
        BindTool
            (
             ResourceConstant.Id.dev_row_update, ResourceConstant.Drawable.ic_info, ResourceConstant.String.dev_update,
             ResourceConstant.String.dev_update_sub, ChooseUpdateChannel
            );

        FindViewById<MaterialButton>(ResourceConstant.Id.dev_log_fullscreen_btn)!.Click += (_, _) =>
        {
            var text = _bridge.LogText;
            Rows.ShowScrollableTextDialog
                (
                 this, ResourceConstant.String.developer_section_log,
                 text.Length == 0 ? GetString(ResourceConstant.String.developer_log_empty) : text
                );
        };
        FindViewById<MaterialButton>(ResourceConstant.Id.dev_log_copy_btn)!.Click += (_, _) =>
        {
            var cm = (ClipboardManager)GetSystemService(ClipboardService)!;
            cm.PrimaryClip = ClipData.NewPlainText("dshmobile log", _bridge.LogText);
            Toast.MakeText(this, ResourceConstant.String.developer_log_copied, ToastLength.Short)!.Show();
        };
        FindViewById<MaterialButton>(ResourceConstant.Id.dev_log_clear_btn)!.Click += (_, _) => _bridge.ClearLog();

        // S1 spike (ADR-0041 N-TERM4-01): prove XML inflation of the [Register] custom View in a trimmed Release build.
        var spikeStatus = FindViewById<TextView>(ResourceConstant.Id.dev_terminal_spike_status)!;
        FindViewById<MaterialButton>(ResourceConstant.Id.dev_terminal_spike_btn)!.Click += (_, _) =>
        {
            try
            {
                var inflated = LayoutInflater.From(this)!.Inflate(ResourceConstant.Layout.view_terminal_spike, null);
                var ok = inflated is TerminalSpikeView;
                var message = (ok ? "OK " : "FAIL ") + inflated?.GetType().FullName;
                spikeStatus.Text = message;
                Log.Info("DshTerminalSpike", message);
            }
            catch (Exception e)
            {
                spikeStatus.Text = "FAIL " + e.GetType().Name;
                Log.Error("DshTerminalSpike", e.ToString());
            }
        };

        Rows.BindActionRow
            (
             FindViewById(ResourceConstant.Id.dev_row_disable)!,
             ResourceConstant.Drawable.ic_close,
             GetString(ResourceConstant.String.developer_disable),
             GetString(ResourceConstant.String.developer_disable_sub),
             () =>
             {
                 UiPrefs.SetDeveloperEnabled(this, false);
                 Finish();
             },
             true
            );
    }

    protected override void OnStart()
    {
        base.OnStart();
        _bridge.Changed += OnBridgeChanged;
        Render();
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
                     if (!IsDestroyed) Render();
                 }
                );
    }

    private void Render()
    {
        var busy = _bridge.IsBusy;
        _progress.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;
        foreach (var t in _tools) Rows.SetRowEnabled(t, !busy);
        var log = _bridge.LogText;
        _log.Text = log.Length == 0 ? GetString(ResourceConstant.String.developer_log_empty) : log;
    }

    private void BindTool(int rowId, int icon, int title, int subtitle, Action run)
    {
        var row = FindViewById(rowId)!;
        Rows.BindActionRow
            (
             row, icon, GetString(title), GetString(subtitle), () =>
             {
                 if (!_bridge.IsBusy) run();
             }
            );
        _tools.Add(row);
    }

    private void ChooseUpdateChannel()
    {
        var channels = ReleaseEndpoints.Channels.ToArray();
        new MaterialAlertDialogBuilder(this)
           .SetTitle(ResourceConstant.String.dev_update_choose)!
           .SetItems(channels, (_, e) =>  _bridge.RunUpdateCheckAsync(channels[e.Which]))
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private void ConfirmPtyProbe()
    {
        new MaterialAlertDialogBuilder(this)
           .SetTitle(ResourceConstant.String.dev_pty_confirm_title)!
           .SetMessage(ResourceConstant.String.dev_pty_confirm)!
           .SetPositiveButton(ResourceConstant.String.dev_pty_start, (_, _) => _ = _bridge.RunPtyProbeAsync())
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }
}
