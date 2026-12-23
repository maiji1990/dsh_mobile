#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using DshMobile.Runtime;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Exec.Direct;
using DshMobile.Runtime.Automation.Relay.Logging;
using DshMobile.Runtime.Automation.Relay.Shizuku;
using DshMobile.Runtime.Automation.Relay.Storage;
using Java.Lang;
using Exception = System.Exception;
using Process = Android.OS.Process;

#endregion

namespace DshMobile.App.Automation.Relay;

public static class CsRelay
{
    private static readonly Lock Gate = new();
    private static Timer? _ticker;
    private static (bool Running, bool Granted)? _lastShizuku;
    private static AndroidShizukuPlatform? _shizuku;
    private static Action? _unhook;
    private static AndroidOverlayApproval? _overlay;
    private static volatile bool _pageCardShown;

    private static readonly string[] Permissions =
    [
        "android.permission.READ_CONTACTS", "android.permission.WRITE_CONTACTS", "android.permission.READ_CALENDAR",
        "android.permission.WRITE_CALENDAR", "android.permission.ACCESS_FINE_LOCATION",
        "android.permission.ACCESS_COARSE_LOCATION",
        "android.permission.READ_MEDIA_IMAGES", "android.permission.READ_MEDIA_VIDEO",
        "android.permission.READ_MEDIA_AUDIO",
        "android.permission.RECORD_AUDIO", "android.permission.REQUEST_INSTALL_PACKAGES",
        "android.permission.POST_NOTIFICATIONS"
    ];

    /// <summary>
    ///     Upstream <c>surfaces.uiInForeground()</c>: the 手机操控 page is resumed and renders the in-page approval card
    ///     (ADR-0011). Set by that page; every change re-decides where a pending question is shown.
    /// </summary>
    public static bool PageCardShown
    {
        get => _pageCardShown;
        set
        {
            if (_pageCardShown == value) return;
            _pageCardShown = value;
            // Rerouting reads the trusted-display state (a Shizuku binder call): never on the page's main thread.
            if (Host is { } host) _ = Task.Run(host.OnForegroundChanged);
        }
    }

    /// <summary>The process-wide window the C# notification listener feeds.</summary>
    public static NotificationWindow NotificationFeed { get; } =
        new(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    public static RelayHost? Host { get; private set; }

    /// <summary>
    ///     S3（ChatFragment / ChatPermissionPresetSheet）订阅点：Host 启停、PhaseChanged 与 PolicyChanged 任一变化。
    ///     事件可能在后台线程触发，订阅方需自行切回主线程刷新界面。
    /// </summary>
    public static event Action? StateChanged;

    public static RelayRuntimePhase Phase => Host?.Phase ?? RelayRuntimePhase.Stopped;

    /// <summary>The C# host is up on the guest's mailbox.</summary>
    public static bool GuestFacing => Phase is not RelayRuntimePhase.Stopped;

    /// <summary>会话切换 / 关闭时安全回收全部临时授权（保留当前策略模式）。</summary>
    public static void RevokeSessionGrantsOnBoundary()
    {
        Host?.RevokeSessionGrants();
    }

    private static void Start(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var app = context.ApplicationContext ?? context;
        lock (Gate)
        {
            Host ??= Build(app, RelayPathPolicy.DshMobile);
            Host.Start();
            // 停止后再次开启走同一 Host：Build 只发生一次，重新绑定原位审批协调器。
            ForegroundApprovalCoordinator.Bind(Host);
            _ticker ??= new Timer(_ => Tick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        }
    }

    private static void StopLocked()
    {
        _ticker?.Dispose();
        _ticker = null;
        _lastShizuku = null;
        // S2：先解绑原位审批协调器，避免 host.Stop 的撤下路由事件把弹窗重新拉起来。
        ForegroundApprovalCoordinator.Unbind();
        // No floating card left behind for a channel that no longer answers.
        _overlay?.Withdraw();
        Host?.Stop();
        StateChanged?.Invoke();
    }

    /// <summary>
    ///     ADR-0010: the C# host takes the guest's mailbox, the ui_* guest scripts are staged, then the <c>ui_*</c> layer is
    ///     written (as DSHBox <c>relay.start</c> does after <c>MobileAutomation.start</c>). If the scripts cannot be written
    ///     the layer is not registered (DSH would load a facade that is not there). False when the layer path holds someone
    ///     else's file (nothing overwritten; the host still serves the CLI).
    /// </summary>
    public static (bool Registered, string? StageError) StartGuest(Context context, RuntimeLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Start(context);
        try
        {
            UiFacadeAssets.Stage(layout.GuestCacheDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, $"{UiFacadeAssets.NotStaged}: {e.Message}");
        }

        return (UiToolsRegistration.Register(layout.UserDataDir), null);
    }

    /// <summary>DSHBox's <c>relay.stop</c> / <c>sandbox.stop</c> pair: stop the host, then remove our layer.</summary>
    public static bool StopGuest(string userDataDir)
    {
        lock (Gate)
        {
            if (Host is null) return true;
            StopLocked();
        }

        return UiToolsRegistration.Unregister(userDataDir);
    }

    /// <summary>
    ///     Stands in for upstream's Shizuku listeners (no C# binding for them): a change of (running, granted) is reported
    ///     to the host, which binds the shell service once both hold.
    /// </summary>
    private static void Tick()
    {
        if (Host is not { } host || _shizuku is not { } shizuku) return;
        try
        {
            var now = (shizuku.ServerAvailable, shizuku.Granted);
            if (_lastShizuku != now)
            {
                _lastShizuku = now;
                host.OnShizukuStateChanged(now.Item1, now.Item2);
            }

            host.OnHeartbeat();
        }
#pragma warning disable CA1031 // a timer callback must not throw into the thread pool
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private static RelayHost Build(Context app, RelayPathPolicy policy)
    {
        var paths = new RelayPaths(app.FilesDir!.AbsolutePath, policy);
        var shizuku = new AndroidShizukuPlatform(app, paths);
        _shizuku = shizuku;
        var notifications = new RelayApprovalNotifications(app);
        _overlay ??= new AndroidOverlayApproval
            (
             app, (cap, cause, at) =>
                 Host?.RunLog.Warn
                     (LogSubsystem.Gate, LogEvent.OverlayUnavailable, ("cap", cap), ("cause", cause), ("at", at))
            );
        var host = new RelayHost
            (
             new RelayHostPlatform
             {
                 FilesDir = app.FilesDir!.AbsolutePath,
                 RequireSingleApproval = () => DshMobileApplication.Current.Bridge.RequiresSingleRelayApproval,
                 AcquireApprovalLease = () => DshMobileApplication.Current.Bridge.Governance.Leases.Acquire(
                     DshMobile.Application.Runtime.WorkLeaseKind.Approval, "relay.approval"),
                 PathPolicy = policy,
                 SelfPackage = app.PackageName!,
                 SdkInt = (int)Android.OS.Build.VERSION.SdkInt,
                 Prefs = new AndroidRelayPrefs(app),
                 A11y = new AndroidA11yPlatform(app),
                 Direct = new AndroidDirectPlatform(app, paths),
                 Audio = new AndroidAudioRecorder(),
                 Projection = new AndroidProjectionPlatform(app, () => AppInForeground(app)),
                 Shizuku = shizuku,
                 DeviceFacts = () => DeviceFacts(app),
                 // ADR-0011 / S2：手机操控页内卡片在场，或任意本 App Activity 可承载原位审批弹窗时，都算前台可展示。
                 UiInForeground = () => _pageCardShown || ForegroundApprovalCoordinator.CanShowInForeground,
                 Overlay = _overlay,
                 AppInForeground = () => AppInForeground(app),
                 DeviceInteractive = ()
                     => (app.GetSystemService(Context.PowerService) as PowerManager)?.IsInteractive != false,
                 Notifications = notifications,
                 NotificationFeed = NotificationFeed,
                 CharCount = n => app.GetString(ResourceConstant.String.relay_cs_char_count, n),
                 UidResolver = pkg =>
                 {
                     try
                     {
                         return app.PackageManager!.GetPackageInfo(pkg, 0)?.ApplicationInfo?.Uid;
                     }
                     catch (Throwable)
                     {
                         return null;
                     }
                 },
                 StartChannelService = () => RelayCsChannelService.Start(app),
                 StopChannelService = () => RelayCsChannelService.Stop(app),
                 ShizukuState = () =>
                 {
                     var probe = ShizukuClient.Probe();
                     var alive = ShizukuConnection.Alive(probe);
                     return new ShizukuSnapshot
                         (alive, alive && probe.PermissionGranted, alive ? probe.Uid : -1, alive ? probe.Version : -1);
                 }
             }
            );
        shizuku.Backend = host.Shizuku;
        RelayApprovalReceiver.Resolve = host.ResolveApproval;
        // S2 / S3：状态变化统一从 StateChanged 转发；原位审批协调器在第一次启动后即绑定到该 Host。
        host.PhaseChanged += _ => StateChanged?.Invoke();
        host.PolicyChanged += _ => StateChanged?.Invoke();
        ForegroundApprovalCoordinator.Bind(host);
        var bound = host.OnAccessibilityBoundChanged;
        DshAccessibilityService.BoundChanged += bound;
        _unhook = () => DshAccessibilityService.BoundChanged -= bound;
        return host;
    }

    /// <summary>Upstream <c>SystemStateProbe</c>'s facts: bound service first, the Settings key only as a fallback.</summary>
    private static RelaySystemFacts DeviceFacts(Context app)
    {
        var granted = Permissions.Where(p => app.CheckSelfPermission(p) == Permission.Granted).ToHashSet
            (StringComparer.Ordinal);
        return new RelaySystemFacts
            (
             (int)Android.OS.Build.VERSION.SdkInt,
             RelayA11yTreeSource.Current() is not null,
             SettingsKeyNamesSelf(app, "enabled_accessibility_services"),
             false,
             false,
             NotificationFeed.IsConnected || SettingsKeyNamesSelf(app, "enabled_notification_listeners"),
             granted,
             MicrophoneBlocked(app)
            );
    }

    private static bool SettingsKeyNamesSelf(Context app, string key)
    {
        try
        {
            var value = Settings.Secure.GetString(app.ContentResolver, key);
            return (value ?? "").Split(':').Any(c => c.Contains(app.PackageName!, StringComparison.OrdinalIgnoreCase));
        }
        catch (Throwable)
        {
            return false;
        }
    }

    private static bool MicrophoneBlocked(Context app)
    {
        try
        {
            var ops = (AppOpsManager?)app.GetSystemService(Context.AppOpsService);
#pragma warning disable CA1422 // upstream uses the same deprecated form on every level
            return ops?.UnsafeCheckOpNoThrow
                       (AppOpsManager.OpstrRecordAudio, Process.MyUid(), app.PackageName!) == AppOpsManagerMode.Ignored;
#pragma warning restore CA1422
        }
        catch (Throwable)
        {
            return false;
        }
    }

    private static bool AppInForeground(Context app)
    {
        try
        {
            var am = (ActivityManager?)app.GetSystemService(Context.ActivityService);
            return am?.RunningAppProcesses?.Any
                       (p => p.ProcessName == app.PackageName
                          && p.Importance <= Importance.Foreground
                       ) == true;
        }
        catch (Throwable)
        {
            return false;
        }
    }
}

/// <summary>A page's subscription to the host's phase changes, dropped when the page pauses.</summary>
internal sealed class RelayHostWatch : IDisposable
{
    private readonly Action<RelayRuntimePhase> _handler;
    private readonly RelayHost _host;

    public RelayHostWatch(RelayHost host, Action changed)
    {
        _host = host;
        _handler = _ => changed();
        host.PhaseChanged += _handler;
    }

    public void Dispose()
    {
        _host.PhaseChanged -= _handler;
    }
}

/// <summary>Upstream <c>RelayPrefs.Default</c>: SharedPreferences by file name (the same files DSHBox's Relay used).</summary>
internal sealed class AndroidRelayPrefs(Context context) : IRelayPrefs
{
    private readonly Context _app = context.ApplicationContext ?? context;

    public string? GetString(string file, string key)
    {
        try
        {
            return Prefs(file).GetString(key, null);
        }
        catch (Throwable)
        {
            return null;
        }
    }

    public void PutString(string file, string key, string value)
    {
        try
        {
            Prefs(file).Edit()!.PutString(key, value)!.Apply();
        }
        catch (Throwable)
        {
        }
    }

    public bool GetBoolean(string file, string key, bool defValue)
    {
        try
        {
            return Prefs(file).GetBoolean(key, defValue);
        }
        catch (Throwable)
        {
            return defValue;
        }
    }

    private ISharedPreferences Prefs(string file)
    {
        return _app.GetSharedPreferences(file, FileCreationMode.Private)!;
    }
}
