using Android.Content;
using Android.Net;
using Android.OS;
using AndroidNetwork = Android.Net.Network;
using DshMobile.Application.Network;
using Log = Android.Util.Log;

namespace DshMobile.App.Network;

/// <summary>
/// Watches the default network (Wi-Fi ↔ cellular, VPN, SSID changes) and asks the coordinator to re-probe after a
/// 1.5 s debounce (ADR-0040 decision 4). It is application-scoped: no foreground service, no wake lock.
/// </summary>
public sealed class AndroidNetworkMonitor : IDisposable
{
    public const string LogTag = "DshMobile";

    private readonly ConnectivityManager? _connectivity;
    private readonly Action _onChange;
    private readonly NetworkChangeCoalescer _coalescer = new(NetworkChangeCoalescer.DefaultDebounce);
    private readonly Handler _handler = new(Looper.MainLooper!);
    private readonly Callback _callback;
    private bool _registered;

    public AndroidNetworkMonitor(Context context, Action onChange)
    {
        ArgumentNullException.ThrowIfNull(context);
        _onChange = onChange ?? throw new ArgumentNullException(nameof(onChange));
        _connectivity = (ConnectivityManager?)context.ApplicationContext?.GetSystemService(Context.ConnectivityService);
        _callback = new Callback(this);
    }

    /// <summary>Registers the callback; a SecurityException (permission not granted) is logged, never fatal.</summary>
    public void Start()
    {
        if (_connectivity is null)
        {
            return;
        }
        try
        {
            _connectivity.RegisterDefaultNetworkCallback(_callback, _handler);
            _registered = true;
        }
        catch (Exception e) when (e is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException)
        {
            Log.Warn(LogTag, "network-monitor: register failed " + e.GetType().Name);
        }
    }

    public void Dispose()
    {
        if (!_registered)
        {
            return;
        }
        _registered = false;
        try
        {
            _connectivity?.UnregisterNetworkCallback(_callback);
        }
        catch (Exception e) when (e is Java.Lang.IllegalArgumentException)
        {
        }
        _handler.Dispose();
    }

    private void OnNetworkChanged()
    {
        if (!_coalescer.Offer())
        {
            return;
        }
        _handler.PostDelayed(new Java.Lang.Runnable(() =>
        {
            _coalescer.Reset();
            _onChange();
        }), (long)NetworkChangeCoalescer.DefaultDebounce.TotalMilliseconds);
    }

    private sealed class Callback(AndroidNetworkMonitor owner) : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(AndroidNetwork network) => owner.OnNetworkChanged();

        public override void OnLost(AndroidNetwork network) => owner.OnNetworkChanged();

        public override void OnCapabilitiesChanged(AndroidNetwork network, NetworkCapabilities capabilities)
        {
            if (capabilities.HasCapability(NetCapability.Internet))
            {
                owner.OnNetworkChanged();
            }
        }
    }
}
