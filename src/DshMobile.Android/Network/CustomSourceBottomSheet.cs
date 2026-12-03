#region

using _Microsoft.Android.Resource.Designer;
using Android.Views;
using DshMobile.Core.Network;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;

#endregion

namespace DshMobile.App.Network;

/// <summary>
///     Add / replace a custom source (ADR-0040 decision 8): name, kind, route and URL, then a single-source probe before
///     it
///     is saved. The activity owns validation, probing and persistence through <see cref="IHost" />; the sheet only
///     collects
///     input and renders the stable error code, never a fake success.
/// </summary>
public sealed class CustomSourceBottomSheet : BottomSheetDialogFragment
{
    public const string SheetTag = "dsh.network.custom_source";
    private MaterialSwitch _auth = null!;
    private TextView _error = null!;
    private IHost? _host;

    private RadioGroup _kind = null!;
    private RadioGroup _mode = null!;
    private TextInputEditText _name = null!;
    private MaterialButton _save = null!;
    private TextInputEditText _url = null!;

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        return inflater.Inflate(ResourceConstant.Layout.sheet_custom_source, container, false)!;
    }

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        _host = ParentFragment as IHost ?? Activity as IHost;
        _kind = view.FindViewById<RadioGroup>(ResourceConstant.Id.sheet_kind)!;
        _mode = view.FindViewById<RadioGroup>(ResourceConstant.Id.sheet_mode)!;
        _name = view.FindViewById<TextInputEditText>(ResourceConstant.Id.sheet_name)!;
        _url = view.FindViewById<TextInputEditText>(ResourceConstant.Id.sheet_url)!;
        _auth = view.FindViewById<MaterialSwitch>(ResourceConstant.Id.sheet_auth)!;
        _error = view.FindViewById<TextView>(ResourceConstant.Id.sheet_error)!;
        _save = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_save)!;
        view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_cancel)!.Click +=
            (_, _) => DismissAllowingStateLoss();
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
            ShowError(GetString(ResourceConstant.String.network_custom_invalid));
            return;
        }

        var kind = _kind.CheckedRadioButtonId == ResourceConstant.Id.sheet_kind_npm
                       ? SourceKind.Npm
                       : SourceKind.GitHub;
        var mode = _mode.CheckedRadioButtonId switch
                   {
                       ResourceConstant.Id.sheet_mode_direct => SourceRouteMode.Direct,
                       ResourceConstant.Id.sheet_mode_mirror => SourceRouteMode.MirrorBase,
                       _                                     => SourceRouteMode.PrefixProxy
                   };
        var endpoint = new SourceEndpoint
            (
             string.Empty,
             name,
             kind,
             url,
             mode,
             false,
             false,
             true,
             _auth.Checked
            );

        _error.Visibility = ViewStates.Gone;
        _save.Enabled = false;
        _save.Text = GetString(ResourceConstant.String.network_custom_probing);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var (ok, error) = await _host.SaveAsync(endpoint, cts.Token).ConfigureAwait(false);
            if (ok)
            {
                DismissAllowingStateLoss();
                return;
            }

            ShowError(GetString(ResourceConstant.String.network_custom_probe_failed, new Java.Lang.String(error ?? "ERROR")));
        }
        catch (OperationCanceledException)
        {
            ShowError(GetString(ResourceConstant.String.network_custom_probe_failed, new Java.Lang.String(ProbeCodes.Timeout)));
        }
        finally
        {
            _save.Text = GetString(ResourceConstant.String.network_custom_save);
            _save.Enabled = true;
        }
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = ViewStates.Visible;
    }

    /// <summary>Host contract (the settings activity): validate → probe → persist, returning a stable error code.</summary>
    public interface IHost
    {
        Task<(bool Ok, string? Error)> SaveAsync(SourceEndpoint endpoint, CancellationToken ct);
    }
}
