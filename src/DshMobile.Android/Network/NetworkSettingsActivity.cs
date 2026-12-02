#region

using _Microsoft.Android.Resource.Designer;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using AndroidX.Core.Content;
using DshMobile.App.Ui;
using DshMobile.Application.Network;
using DshMobile.Core.Network;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;

#endregion

namespace DshMobile.App.Network;

/// <summary>
///     ADR-0040 settings page (all XML): auto-probe switch, per-kind winner + latency, per-source rows (enable / pin),
///     add-custom-source sheet and the optional proxy. It only renders the coordinator's immutable state; every action
///     goes
///     through the coordinator, so the page never mutates files or probes directly.
/// </summary>
[Activity
    (
        Label = "@string/network_title",
        Exported = false,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
                             | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
        WindowSoftInputMode = SoftInput.AdjustResize
    )]
public sealed class NetworkSettingsActivity : DshActivity, CustomSourceBottomSheet.IHost
{
    private MaterialSwitch _auto = null!;
    private TextView _githubEmpty = null!;
    private TextView _githubLatency = null!;
    private LinearLayout _githubList = null!;
    private TextView _githubWinner = null!;
    private TextView _npmEmpty = null!;
    private TextView _npmHint = null!;
    private TextView _npmLatency = null!;
    private LinearLayout _npmList = null!;
    private TextView _npmWinner = null!;
    private LinearProgressIndicator _progress = null!;
    private MaterialSwitch _proxySwitch = null!;
    private TextInputEditText _proxyUrl = null!;
    private int _renderPosted;
    private bool _rendering;

    private static NetworkSettingsCoordinator Network => DshMobileApplication.Current.Bridge.Network;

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

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_network_settings, ResourceConstant.String.network_title);
        _auto = FindViewById<MaterialSwitch>(ResourceConstant.Id.network_auto_switch)!;
        _githubWinner = FindViewById<TextView>(ResourceConstant.Id.network_github_winner)!;
        _npmWinner = FindViewById<TextView>(ResourceConstant.Id.network_npm_winner)!;
        _githubLatency = FindViewById<TextView>(ResourceConstant.Id.network_github_latency)!;
        _npmLatency = FindViewById<TextView>(ResourceConstant.Id.network_npm_latency)!;
        _npmHint = FindViewById<TextView>(ResourceConstant.Id.network_npm_hint)!;
        _githubList = FindViewById<LinearLayout>(ResourceConstant.Id.network_github_list)!;
        _npmList = FindViewById<LinearLayout>(ResourceConstant.Id.network_npm_list)!;
        _githubEmpty = FindViewById<TextView>(ResourceConstant.Id.network_github_empty)!;
        _npmEmpty = FindViewById<TextView>(ResourceConstant.Id.network_npm_empty)!;
        _progress = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.network_progress)!;
        _proxySwitch = FindViewById<MaterialSwitch>(ResourceConstant.Id.network_proxy_switch)!;
        _proxyUrl = FindViewById<TextInputEditText>(ResourceConstant.Id.network_proxy_url)!;
        var refresh = FindViewById<ImageButton>(ResourceConstant.Id.network_refresh)!;
        var add = FindViewById<MaterialButton>(ResourceConstant.Id.network_add_source)!;
        var proxySave = FindViewById<MaterialButton>(ResourceConstant.Id.network_proxy_save)!;

        refresh.Click += (_, _) => _ = RefreshAsync(true);
        add.Click += (_, _) => ShowCustomSourceSheet();
        proxySave.Click += (_, _) => _ = SaveProxyAsync();
        _auto.CheckedChange += (_, e) =>
        {
            if (_rendering) return;
            _ = SetAutoProbeAsync(e.IsChecked);
        };
        Render();
    }

    protected override void OnStart()
    {
        base.OnStart();
        Network.Changed += OnNetworkChanged;
        ScheduleRender();
    }

    protected override void OnStop()
    {
        Network.Changed -= OnNetworkChanged;
        base.OnStop();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) != 0) return;
        RunOnUiThread
            (() =>
             {
                 Volatile.Write(ref _renderPosted, 0);
                 Render();
             }
            );
    }

    private void Render()
    {
        var state = Network.State;
        _rendering = true;
        try
        {
            _auto.Checked = state.AutoProbe;
            _progress.Visibility = state.Probing ? ViewStates.Visible : ViewStates.Gone;
            _githubWinner.Text = state.GitHubWinner?.Name ??
                                 (state.Probing
                                      ? GetString(ResourceConstant.String.network_probing)
                                      : GetString(ResourceConstant.String.network_no_sources));
            _npmWinner.Text = state.NpmWinner?.Name ??
                              (state.Probing
                                   ? GetString(ResourceConstant.String.network_probing)
                                   : GetString(ResourceConstant.String.network_no_sources));
            BindLatency(_githubLatency, state.GitHubWinner);
            BindLatency(_npmLatency, state.NpmWinner);
            _npmHint.SetText
                (
                 Network.Environment?.UserNpmrcPresent == true
                     ? ResourceConstant.String.network_npm_hint_user_config
                     : ResourceConstant.String.network_npm_hint
                );
            RenderSources(_githubList, state.GitHub);
            RenderSources(_npmList, state.Npm);
            _githubEmpty.Visibility = state.GitHub.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
            _npmEmpty.Visibility = state.Npm.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
            _proxySwitch.Checked = state.Proxy?.Enabled ?? false;
            if (!_proxyUrl.HasFocus) _proxyUrl.Text = state.Proxy?.Url;
        }
        finally
        {
            _rendering = false;
        }
    }

    private void RenderSources(LinearLayout container, IReadOnlyList<NetworkSourceView> sources)
    {
        container.RemoveAllViews();
        var inflater = LayoutInflater.From(this)!;
        foreach (var source in sources)
        {
            var row = inflater.Inflate(ResourceConstant.Layout.item_network_source, container, false)!;
            row.FindViewById<TextView>(ResourceConstant.Id.source_name)!.Text = source.Name;
            row.FindViewById<TextView>(ResourceConstant.Id.source_meta)!.Text = MetaOf(source);
            BindLatency(row.FindViewById<TextView>(ResourceConstant.Id.source_latency)!, source);
            var toggle = row.FindViewById<MaterialSwitch>(ResourceConstant.Id.source_switch)!;
            toggle.Checked = source.Enabled;
            // The official source is the fallback baseline: ADR-0040 rejects both removing and disabling it
            // (SOURCE_OFFICIAL_PROTECTED), so the page must not offer a switch that can only fail.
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
            container.AddView(row);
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
        var argb = ContextCompat.GetColor(this, textColor);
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

    private async Task RefreshAsync(bool force)
    {
        try
        {
            await Network.RefreshAsync(force, "settings").ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ShowToast(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(e.GetType().Name)));
        }
        finally
        {
            ScheduleRender();
        }
    }

    private async Task SetAutoProbeAsync(bool enabled)
    {
        var code = await Network.SetAutoProbeAsync(enabled).ConfigureAwait(false);
        if (code is not null) ShowToast(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code ?? "ERROR")));
        ScheduleRender();
    }

    private async Task SetEnabledAsync(string id, bool enabled)
    {
        var code = await Network.SetEndpointEnabledAsync(id, enabled).ConfigureAwait(false);
        if (code is not null) ShowToast(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code ?? "ERROR")));
        ScheduleRender();
    }

    private async Task PinAsync(SourceKind kind, string id)
    {
        var code = await Network.SetPinnedSourceAsync(kind, id).ConfigureAwait(false);
        if (code is not null) ShowToast(GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code ?? "ERROR")));
        ScheduleRender();
    }

    /// <summary>
    ///     Deleting removes the source from the list, the ranking and the guest-managed files (ADR-0040 §11). Only the
    ///     official baseline is protected; the row hides this button for it.
    /// </summary>
    private void ConfirmDelete(string id, string name)
    {
        var builder = new MaterialAlertDialogBuilder(this);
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
        ShowToast
            (
             code switch
             {
                 null => GetString(ResourceConstant.String.network_deleted_fmt, new Java.Lang.String(name)),
                 NetworkCoordinatorCodes.OfficialProtected => GetString
                     (ResourceConstant.String.network_official_protected),
                 _ => GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code))
             }
            );
        ScheduleRender();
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
        ShowToast
            (
             code is null
                 ? GetString(ResourceConstant.String.network_proxy_saved)
                 : GetString(ResourceConstant.String.network_save_failed, new Java.Lang.String(code ?? "ERROR"))
            );
        ScheduleRender();
    }

    private void ShowCustomSourceSheet()
    {
        if (SupportFragmentManager.FindFragmentByTag(CustomSourceBottomSheet.SheetTag) is not null) return;
        new CustomSourceBottomSheet().Show(SupportFragmentManager, CustomSourceBottomSheet.SheetTag);
    }

    private void ShowToast(string text)
    {
        RunOnUiThread(() => Toast.MakeText(this, text, ToastLength.Short)?.Show());
    }
}
