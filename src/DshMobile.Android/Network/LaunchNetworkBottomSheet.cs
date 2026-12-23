#region

using _Microsoft.Android.Resource.Designer;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using AndroidX.Core.Content;
using DshMobile.Application.Network;
using DshMobile.Core.Network;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;

#endregion

namespace DshMobile.App.Network;

/// <summary>
///     R3 装前「镜像与代理」极简设置抽屉：全 XML <c>sheet_launch_network.xml</c>，
///     承载自动测速、GitHub 源列表、自定义源入口与 HTTP 代理保存；所有动作均经 <see cref="NetworkSettingsCoordinator" />
///     持久化与测速，失败只展示稳定错误码或 Toast，绝不伪造成功。
/// </summary>
public sealed class LaunchNetworkBottomSheet : BottomSheetDialogFragment, CustomSourceBottomSheet.IHost
{
    public const string SheetTag = "dsh.launch.network";

    private MaterialSwitch _autoProbeSwitch = null!;
    private MaterialButton _probeButton = null!;
    private LinearProgressIndicator _progress = null!;
    private TextView _githubWinner = null!;
    private TextView _githubLatency = null!;
    private LinearLayout _githubList = null!;
    private MaterialButton _addSourceButton = null!;
    private MaterialSwitch _proxySwitch = null!;
    private TextInputEditText _proxyUrl = null!;
    private TextView _error = null!;
    private MaterialButton _proxySaveButton = null!;
    private int _renderPosted;
    private bool _rendering;
    private bool _subscribed;

    private static NetworkSettingsCoordinator Network => DshMobileApplication.Current.Bridge.Network;

    /// <summary>以 tag 去重打开抽屉，避免启动页重复点击弹出双份。</summary>
    public static void Show(AndroidX.Fragment.App.FragmentManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is not null) return;
        new LaunchNetworkBottomSheet().Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        return inflater.Inflate(ResourceConstant.Layout.sheet_launch_network, container, false)!;
    }

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        _autoProbeSwitch = view.FindViewById<MaterialSwitch>(ResourceConstant.Id.launch_net_auto_probe)!;
        _githubWinner = view.FindViewById<TextView>(ResourceConstant.Id.launch_net_github_winner)!;
        _githubLatency = view.FindViewById<TextView>(ResourceConstant.Id.launch_net_github_latency)!;
        _probeButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.launch_net_probe_btn)!;
        _githubList = view.FindViewById<LinearLayout>(ResourceConstant.Id.launch_net_github_list)!;
        _addSourceButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.launch_net_add_source_btn)!;
        _proxySwitch = view.FindViewById<MaterialSwitch>(ResourceConstant.Id.launch_net_proxy_switch)!;
        _proxyUrl = view.FindViewById<TextInputEditText>(ResourceConstant.Id.launch_net_proxy_url)!;
        _error = view.FindViewById<TextView>(ResourceConstant.Id.launch_net_error)!;
        _proxySaveButton = view.FindViewById<MaterialButton>(ResourceConstant.Id.launch_net_proxy_save_btn)!;
        _progress = view.FindViewById<LinearProgressIndicator>(ResourceConstant.Id.launch_net_progress)!;

        _probeButton.Click += (_, _) => _ = RefreshAsync();
        _addSourceButton.Click += (_, _) => ShowCustomSourceSheet();
        _proxySaveButton.Click += (_, _) => _ = SaveProxyAsync();
        _autoProbeSwitch.CheckedChange += (_, e) =>
        {
            if (_rendering) return;
            _ = SetAutoProbeAsync(e.IsChecked);
        };
        Render();
    }

    public override void OnStart()
    {
        base.OnStart();
        if (!_subscribed)
        {
            Network.Changed += OnNetworkChanged;
            _subscribed = true;
        }
        ScheduleRender();
    }

    public override void OnStop()
    {
        if (_subscribed)
        {
            Network.Changed -= OnNetworkChanged;
            _subscribed = false;
        }
        base.OnStop();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) != 0) return;
        Activity?.RunOnUiThread
            (() =>
             {
                 Volatile.Write(ref _renderPosted, 0);
                 Render();
             }
            );
    }

    private void Render()
    {
        if (View is null) return;
        var state = Network.State;
        _rendering = true;
        try
        {
            _autoProbeSwitch.Checked = state.AutoProbe;
            _progress.Visibility = state.Probing ? ViewStates.Visible : ViewStates.Gone;
            _githubWinner.Text = state.GitHubWinner?.Name ??
                                 (state.Probing
                                      ? GetString(ResourceConstant.String.network_probing)
                                      : GetString(ResourceConstant.String.network_no_sources));
            BindLatency(_githubLatency, state.GitHubWinner);
            RenderSources(state.GitHub);
            _proxySwitch.Checked = state.Proxy?.Enabled ?? false;
            if (!_proxyUrl.HasFocus) _proxyUrl.Text = state.Proxy?.Url;
        }
        finally
        {
            _rendering = false;
        }
    }

    private void RenderSources(IReadOnlyList<NetworkSourceView> sources)
    {
        _githubList.RemoveAllViews();
        var inflater = LayoutInflater.From(RequireContext())!;
        foreach (var source in sources)
        {
            var row = inflater.Inflate(ResourceConstant.Layout.item_network_source, _githubList, false)!;
            row.FindViewById<TextView>(ResourceConstant.Id.source_name)!.Text = source.Name;
            row.FindViewById<TextView>(ResourceConstant.Id.source_meta)!.Text = MetaOf(source);
            BindLatency(row.FindViewById<TextView>(ResourceConstant.Id.source_latency)!, source);
            var toggle = row.FindViewById<MaterialSwitch>(ResourceConstant.Id.source_switch)!;
            toggle.Checked = source.Enabled;
            // 官方源是回退基线，ADR-0040 拒绝删除与停用，因此不提供必然失败的开关。
            toggle.Enabled = !source.Official;
            if (source.Official)
                toggle.ContentDescription = GetString(ResourceConstant.String.network_official_protected);
            var delete = row.FindViewById<ImageButton>(ResourceConstant.Id.source_delete)!;
            delete.Visibility = source.Official ? ViewStates.Gone : ViewStates.Visible;
            var id = source.Id;
            var name = source.Name;
            var enabled = source.Enabled;
            toggle.CheckedChange += (_, e) =>
            {
                if (_rendering || e.IsChecked == enabled) return;
                _ = SetEnabledAsync(id, e.IsChecked);
            };
            delete.Click += (_, _) =>
            {
                if (!_rendering) ConfirmDelete(id, name);
            };
            row.Click += (_, _) =>
            {
                if (!_rendering) _ = PinAsync(source.Kind, id);
            };
            _githubList.AddView(row);
        }
    }

    private string MetaOf(NetworkSourceView source)
    {
        var parts = new List<string> { RouteLabel(source.Mode) };
        if (source.Official) parts.Add(GetString(ResourceConstant.String.network_official));
        if (source.Pinned) parts.Add(GetString(ResourceConstant.String.network_pinned));
        if (!source.Enabled) parts.Add(GetString(ResourceConstant.String.network_disabled));
        return string.Join(" · ", parts);
    }

    private string RouteLabel(SourceRouteMode mode)
    {
        return mode switch
               {
                   SourceRouteMode.PrefixProxy => GetString(ResourceConstant.String.network_route_prefix),
                   SourceRouteMode.MirrorBase  => GetString(ResourceConstant.String.network_route_mirror),
                   _                           => GetString(ResourceConstant.String.network_route_direct)
               };
    }

    private void BindLatency(TextView view, NetworkSourceView? source)
    {
        if (source is null || source.LatencyMs is null)
        {
            view.Text = GetString(ResourceConstant.String.network_latency_unmeasured);
            SetPill
                (
                 view, ResourceConstant.Drawable.bg_latency_pill_unknown,
                 ResourceConstant.Color.dshm_latency_unknown_text
                );
            return;
        }

        if (!source.Reachable)
        {
            view.Text = GetString(ResourceConstant.String.network_latency_timeout);
            SetPill
                (view, ResourceConstant.Drawable.bg_latency_pill_slow, ResourceConstant.Color.dshm_latency_slow_text);
            return;
        }

        var ms = source.LatencyMs.Value;
        view.Text = GetString(ResourceConstant.String.network_latency_fmt, ms);
        if (ms < 200)
            SetPill
                (view, ResourceConstant.Drawable.bg_latency_pill_fast, ResourceConstant.Color.dshm_latency_fast_text);
        else if (ms <= 800)
            SetPill
                (
                 view, ResourceConstant.Drawable.bg_latency_pill_medium, ResourceConstant.Color.dshm_latency_medium_text
                );
        else
            SetPill
                (view, ResourceConstant.Drawable.bg_latency_pill_slow, ResourceConstant.Color.dshm_latency_slow_text);
    }

    private void SetPill(TextView view, int background, int textColor)
    {
        view.SetBackgroundResource(background);
        var argb = ContextCompat.GetColor(RequireContext(), textColor);
        view.SetTextColor
            (
             ColorStateList.ValueOf
                 (
                  Color.Rgb
                      (
                       Color.GetRedComponent(argb),
                       Color.GetGreenComponent(argb),
                       Color.GetBlueComponent(argb)
                      )
                 )
            );
    }

    async Task<(bool Ok, string? Error)> CustomSourceBottomSheet.IHost.SaveAsync
        (SourceEndpoint endpoint, CancellationToken ct)
    {
        var validation = SourceRoutingPolicy.ValidateCustomEndpoint(endpoint.BaseUrl);
        if (!validation.Ok) return (false, validation.Code);
        try
        {
            var probe = await Network.ProbeAsync(endpoint, ct).ConfigureAwait(false);
            if (!probe.IsReachable) return (false, probe.ErrorCode ?? ProbeCodes.Connect);
        }
        catch (OperationCanceledException)
        {
            return (false, ProbeCodes.Timeout);
        }

        var code = await Network.AddOrUpdateSourceAsync(endpoint).ConfigureAwait(false);
        return code is null ? (true, null) : (false, code);
    }

    private async Task RefreshAsync()
    {
        try
        {
            await Network.RefreshAsync(true, "launch_sheet").ConfigureAwait(false);
            ShowError(null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ShowError(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(e.GetType().Name)));
        }
        finally
        {
            ScheduleRender();
        }
    }

    private async Task SetAutoProbeAsync(bool enabled)
    {
        var code = await Network.SetAutoProbeAsync(enabled).ConfigureAwait(false);
        ShowCodeResult(code);
        ScheduleRender();
    }

    private async Task SetEnabledAsync(string id, bool enabled)
    {
        var code = await Network.SetEndpointEnabledAsync(id, enabled).ConfigureAwait(false);
        ShowCodeResult(code);
        ScheduleRender();
    }

    private async Task PinAsync(SourceKind kind, string id)
    {
        var code = await Network.SetPinnedSourceAsync(kind, id).ConfigureAwait(false);
        ShowCodeResult(code);
        ScheduleRender();
    }

    private void ConfirmDelete(string id, string name)
    {
        var builder = new MaterialAlertDialogBuilder(RequireContext());
        builder.SetIcon(ResourceConstant.Drawable.ic_delete);
        builder.SetTitle(GetString(ResourceConstant.String.network_delete_title, new Java.Lang.String(name)));
        builder.SetMessage(GetString(ResourceConstant.String.network_delete_message));
        builder.SetPositiveButton(ResourceConstant.String.network_delete_action, (_, _) => _ = DeleteAsync(id, name));
        builder.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { });
        builder.Show();
    }

    private async Task DeleteAsync(string id, string name)
    {
        var code = await Network.RemoveSourceAsync(id).ConfigureAwait(false);
        if (code is null)
        {
            ShowError(null);
            ShowToast(GetString(ResourceConstant.String.network_deleted_fmt, new Java.Lang.String(name)));
        }
        else if (code == NetworkCoordinatorCodes.OfficialProtected)
        {
            ShowError(GetString(ResourceConstant.String.network_official_protected));
        }
        else
        {
            ShowError(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code)));
        }
        ScheduleRender();
    }

    private void ShowCustomSourceSheet()
    {
        var manager = ChildFragmentManager;
        if (manager.FindFragmentByTag(CustomSourceBottomSheet.SheetTag) is not null) return;
        new CustomSourceBottomSheet().Show(manager, CustomSourceBottomSheet.SheetTag);
    }

    private async Task SaveProxyAsync()
    {
        var url = _proxyUrl.Text?.Trim();
        var code = await Network.SetProxyAsync
                       (
                        new NetworkProxyConfig
                            (
                             _proxySwitch.Checked,
                             string.IsNullOrWhiteSpace(url) ? null : url
                            )
                       ).ConfigureAwait(false);
        if (code is null)
        {
            ShowError(null);
            ShowToast(GetString(ResourceConstant.String.network_proxy_saved));
        }
        else
        {
            ShowError(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code)));
        }
        ScheduleRender();
    }

    /// <summary>把稳定错误码真实展示到弹窗错误区；成功时仅在本次动作确认成功后清空旧错误。</summary>
    private void ShowCodeResult(string? code)
    {
        ShowError
            (
             code is null
                 ? null
                 : GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code))
            );
    }

    private void ShowError(string? text)
    {
        Activity?.RunOnUiThread
            (() =>
             {
                 if (_error is null) return;
                 _error.Text = text;
                 _error.Visibility = string.IsNullOrEmpty(text) ? ViewStates.Gone : ViewStates.Visible;
             }
            );
    }

    private void ShowToast(string text)
    {
        Activity?.RunOnUiThread(() => Toast.MakeText(RequireContext(), text, ToastLength.Short)?.Show());
    }
}
