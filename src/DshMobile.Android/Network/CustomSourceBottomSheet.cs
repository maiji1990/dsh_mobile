using Android.OS;
using Android.Views;
using Android.Widget;
using DshMobile.Core.Network;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;

namespace DshMobile.App.Network;

/// <summary>
/// Add / replace a custom source (ADR-0040 decision 8): name, kind, route and URL, then a single-source probe before it
/// is saved. The activity owns validation, probing and persistence through <see cref="IHost"/>; the sheet only collects
/// input and renders the stable error code, never a fake success.
/// </summary>
public sealed class CustomSourceBottomSheet : BottomSheetDialogFragment
{
    public const string SheetTag = "dsh.network.custom_source";

    /// <summary>Host contract (the settings activity): validate → probe → persist, returning a stable error code.</summary>
    public interface IHost
    {
        Task<(bool Ok, string? Error)> SaveAsync(SourceEndpoint endpoint, CancellationToken ct);
    }

    private RadioGroup _kind = null!;
    private RadioGroup _mode = null!;
    private TextInputEditText _name = null!;
    private TextInputEditText _url = null!;
    private MaterialSwitch _auth = null!;
    private TextView _error = null!;
    private MaterialButton _save = null!;
    private IHost? _host;

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState) =>
        inflater.Inflate(Resource.Layout.sheet_custom_source, container, false)!;

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        _host = ParentFragment as IHost ?? Activity as IHost;
        _kind = view.FindViewById<RadioGroup>(Resource.Id.sheet_kind)!;
        _mode = view.FindViewById<RadioGroup>(Resource.Id.sheet_mode)!;
        _name = view.FindViewById<TextInputEditText>(Resource.Id.sheet_name)!;
        _url = view.FindViewById<TextInputEditText>(Resource.Id.sheet_url)!;
        _auth = view.FindViewById<MaterialSwitch>(Resource.Id.sheet_auth)!;
        _error = view.FindViewById<TextView>(Resource.Id.sheet_error)!;
        _save = view.FindViewById<MaterialButton>(Resource.Id.sheet_save)!;
        view.FindViewById<MaterialButton>(Resource.Id.sheet_cancel)!.Click += (_, _) => DismissAllowingStateLoss();
        _save.Click += (_, _) => _ = SaveAsync();
    }

    private async Task SaveAsync()
    {
        if (_host is null)
        {
            DismissAllowingStateLoss();
            return;
        }
        var name = _name.Text?.Trim();
        var url = _url.Text?.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url))
        {
            ShowError(GetString(Resource.String.network_custom_invalid));
            return;
        }
        var kind = _kind.CheckedRadioButtonId == Resource.Id.sheet_kind_npm ? SourceKind.Npm : SourceKind.GitHub;
        var mode = _mode.CheckedRadioButtonId switch
        {
            Resource.Id.sheet_mode_direct => SourceRouteMode.Direct,
            Resource.Id.sheet_mode_mirror => SourceRouteMode.MirrorBase,
            _ => SourceRouteMode.PrefixProxy,
        };
        var endpoint = new SourceEndpoint(
            Id: string.Empty,
            Name: name,
            Kind: kind,
            BaseUrl: url,
            Mode: mode,
            IsOfficial: false,
            IsBuiltIn: false,
            Enabled: true,
            RequiresAuthentication: _auth.Checked);

        _error.Visibility = ViewStates.Gone;
        _save.Enabled = false;
        _save.Text = GetString(Resource.String.network_custom_probing);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var (ok, error) = await _host.SaveAsync(endpoint, cts.Token).ConfigureAwait(false);
            if (ok)
            {
                DismissAllowingStateLoss();
                return;
            }
            ShowError(GetString(Resource.String.network_custom_probe_failed, error ?? "ERROR"));
        }
        catch (System.OperationCanceledException)
        {
            ShowError(GetString(Resource.String.network_custom_probe_failed, ProbeCodes.Timeout));
        }
        finally
        {
            _save.Text = GetString(Resource.String.network_custom_save);
            _save.Enabled = true;
        }
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = ViewStates.Visible;
    }
}
