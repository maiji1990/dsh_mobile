#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.OS;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Files;
using DshMobile.App.Governance;
using DshMobile.App.LocalNetwork;
using DshMobile.App.Network;
using DshMobile.App.Ui;
using DshMobile.App.Updates;
using DshMobile.Application;
using DshMobile.Application.LocalNetwork;
using DshMobile.Application.Network;
using DshMobile.Application.Runtime;
using DshMobile.Application.Ui;
using DshMobile.Application.Updates;
using DshMobile.Core.Contracts;
using DshMobile.Core.Diagnostics;
using DshMobile.Core.Files;
using DshMobile.Native;
using DshMobile.Runtime;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Network;
using DshMobile.Runtime.Supervision;
using DshMobile.Runtime.Updates;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Globalization;
using Environment = System.Environment;
using Log = Android.Util.Log;
using OperationCanceledException = System.OperationCanceledException;

#endregion

namespace DshMobile.App.Bridge;

/// <summary>
///     Application-scoped owner of the C# runtime (<see cref="RuntimeCoordinator" />) and of the operation log. Survives
///     Activity recreation (rotation, background/foreground) so in-flight work is not lost. Everything is C# since PR-10
///     (ADR-0018): the DSHBox bridge, its facade and the legacy fallbacks were removed.
/// </summary>
public sealed partial class BridgeHost : IDisposable, IDiagnosticsLog
{
    public const string LogTag = "DshMobile";
    private const int MaxLogLines = 400;

    /// <summary>代理最近仍在使用本机 WebUI 的判定窗口（ADR-0036）；窗口内不触发空闲自动停机。</summary>
    private static readonly TimeSpan PortalIdleProtectionWindow = TimeSpan.FromMinutes(3);

    private readonly Context _context;

    /// <summary>Large artifact downloads: no overall timeout (each download is cancellable), no auth headers.</summary>
    private readonly HttpClient _downloadHttp = NetworkHttpClientFactory.CreateClient
        (NetworkHttpClientFactory.CreateDownloadHandler());

    /// <summary>Anonymous https client for the two release-manifest files (no auth headers; ADR-0022).</summary>
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>本机回环一次性票据代理（ADR-0036）：启动令牌与 Cookie 只驻留内存，绝不进入 URL。</summary>
    private readonly LoopbackPortalProxy _localPortalProxy;

    // 复用同一个宿主桥接实例，使最近一次沙箱探测缓存能在门户重建时保持可用。
    private AndroidPortalHostBridge? _portalHostBridge;

    private readonly LinkedList<string> _log = new();
    private readonly object _logGate = new();

    private readonly AndroidNetworkMonitor _networkMonitor;

    private readonly ServiceProvider _services;

    /// <summary>5B：启动请求单飞汇流；后台预热进行中时，用户点击启动会附着复用同一次启动而不是被吞掉。</summary>
    private readonly SingleFlightStartCoordinator<RuntimeStartResult> _startFlights = new();

    /// <summary>启动控制门：保护当前启动的取消令牌与任务句柄，供停机时取消并等待启动退出。</summary>
    private readonly Lock _startControlGate = new();

    private CancellationTokenSource? _startCts;
    private Task<RuntimeStartResult>? _activeStartTask;
    private int _stopRequested;

    private int _autoCheckRunning;

    private int _busy;
    private CancellationTokenSource? _idleStopCts;

    private CheckSnapshot? _lastCheck;
    private OperationOutcome? _lastOutcome;
    private string? _operation;
    private RuntimeProgress? _progress;

    private CancellationTokenSource? _updateCts;
    private int _userStopped;

    private int _warmup;
    private int _hostBridgeStaged;

    /// <summary>本代 DSH 进程是否已成功挂载 <c>dshmobile-host-bridge</c> 插件（供主壳决定是否交由页面消费顶部安全区）。</summary>
    public bool HostBridgeStaged => Volatile.Read(ref _hostBridgeStaged) != 0;

    public BridgeHost(Context context)
    {
        _context = context.ApplicationContext ?? context;
        // 恢复用户显式停机偏好：进程重启后在用户显式启动前仍停留在原生启动页。
        _userStopped = UiPrefs.IsUserStoppedExplicit(_context) ? 1 : 0;
        Layout = new RuntimeLayout
            (
             _context.FilesDir!.AbsolutePath, _context.CacheDir?.AbsolutePath,
             _context.ApplicationInfo!.NativeLibraryDir!
            );
        var runtimeOptions = new RuntimeOptions();
        AppInstaller = new AndroidAppPackageInstaller(_context);
        _services = new ServiceCollection()
                   .AddSingleton<IForegroundServiceController>(new AndroidForegroundService(_context))
                   .AddSingleton<IBundledAssets>(new AndroidBundledAssets(_context.Assets!))
                   .AddSingleton<IDiagnosticsLog>(this)
                   .AddSingleton<IAppPackageInstaller>(AppInstaller)
                   .AddDshMobileApplication(Layout, runtimeOptions)
                   .AddDshMobileNetwork(LanDenial)
                   .AddDshMobileUpdateCheck
                       (new UpdateCheckOptions(AppVersion(_context), DeviceAbi(), AppVersionCode(_context)), _http)
                   .AddDshMobileUpdateInstall(_downloadHttp, lanDenial: LanDenial)
                   .BuildServiceProvider();
        Runtime = _services.GetRequiredService<RuntimeCoordinator>();
        Network = _services.GetRequiredService<NetworkSettingsCoordinator>();
        _networkMonitor = new AndroidNetworkMonitor(_context, () => _ = Network.RefreshAsync(true, "network-change"));
        _networkMonitor.Start();
        _localPortalProxy = new LoopbackPortalProxy
            (
             () => Runtime.Host?.Port,
             Runtime.HostTokenSource,
             () => CanOpenLocalWebUiPortal,
             log: Append,
             generation: () => Runtime.Host?.Web.Key ?? default,
             authenticated: key => Runtime.Host?.ReportPortal(key, false)
            ) { RootServed = PageServed, AcquireUpload = AcquireUploadLease };
        Updates = _services.GetRequiredService<UpdateChecker>();
        UpdateInstaller = _services.GetRequiredService<UpdateCoordinator>();
        Governance = new SystemGovernanceMonitor(_context, Append);
        Runtime.Terminals.Changed += TrackTerminalWork;
        // 生产宿主默认启用受控裁剪：只禁用浏览器前端插件行，保留全部后端控制器与 ui_* 工具（ADR-0033）；
        // 当用户显式开启「完整 WebUI 兼容模式」时（ADR-0034），按需动态切换为非精简模式并在下次启动/重启时生效。
        runtimeOptions.HostOptions = new DshMobile.Runtime.Hosting.DshHostOptions(
            TrimmedWeb: true,
            ProtocolHandshakeAsync: null,
            ShouldUseTrimmedWeb)
            {
                GuestNetworkProvider = () => Network.Environment,
                UseWebPrimary = () => RequestedMode == WebUiMode.Browser,
                UseWebTouch = () => UiPrefs.WebTouch(_context),
                TouchStatus = status => Append(status),
                HostBridgeStatus = status =>
                {
                    var staged = string.Equals(status, "HOST_BRIDGE_STAGED", StringComparison.Ordinal) ? 1 : 0;
                    var previous = Interlocked.Exchange(ref _hostBridgeStaged, staged);
                    Append(status);
                    if (previous != staged) Changed?.Invoke(this, EventArgs.Empty);
                }
            };
        // An update the previous process did not finish is reported once (its layer was already restored by recovery).
        if (UpdateInstaller.SettleInterrupted() is { } interrupted)
            Append
                (
                 $"update: the previous update of {interrupted.Kind} {interrupted.Version} was interrupted ({interrupted.Message})"
                );
        // ADR-0010: the guest-facing C# Relay stops with the sandbox and the ui_* layer is removed.
        Runtime.SandboxStopping += () =>
        {
            Interlocked.Exchange(ref _hostBridgeStaged, 0);
            if (CsRelay.GuestFacing)
            {
                var removed = CsRelay.StopGuest(Layout.UserDataDir);
                Append
                    (
                     $"c# relay (guest) stopped with the sandbox; ui_* layer {(removed ? "removed" : "left (not ours)")}"
                    );
            }
        };
        // The status line follows the journal and, while starting, the host's real milestone (ADR-0031).
        Runtime.State.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Runtime.HostPhaseChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Runtime.PortalChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        var s = Runtime.State.Current;
        Append
            (
             $"runtime coordinator: impl={RuntimeCoordinator.Implementation} journal={s.State}/{s.Harness} gen={s.Generation}{(s.ErrorCode is null ? "" : " last error " + s.ErrorCode)}"
            );
        // The journal may still say what the previous process saw; align it with the disk.
        _ = Task.Run
            (async () =>
             {
                 var now = await Runtime.RefreshStateAsync(CancellationToken.None).ConfigureAwait(false);
                 Append($"runtime (C#): journal={now.State}/{now.Harness}");
             }
            );
    }

    /// <summary>Read-only release discovery (vNext PR-02). Built-in trust is empty until the release key is pinned.</summary>
    public UpdateChecker Updates { get; }

    /// <summary>Online DSH layer update (vNext PR-05 / PR-06).</summary>
    public UpdateCoordinator UpdateInstaller { get; }

    /// <summary>ADR-0049：Android PackageInstaller 安装器，同时以 <see cref="IAppPackageInstaller" /> 注册到 DI。</summary>
    public AndroidAppPackageInstaller AppInstaller { get; }

    /// <summary>Android 系统治理与进程预算桥接（PR-08: N-08-02 / N-08-03 / N-08-04）。</summary>
    public SystemGovernanceMonitor Governance { get; }

    /// <summary>The last update check of this process and its channel (the update UI's rows); null before the first check.</summary>
    public ReleaseDiscoveryResult? LastCheck => Volatile.Read(ref _lastCheck)?.Result;

    public string? LastCheckChannel => Volatile.Read(ref _lastCheck)?.Channel;

    public RuntimeLayout Layout { get; }

    /// <summary>宿主上下文（供内部桥接启动原生页面使用）。</summary>
    internal Context HostContext => _context;

    /// <summary>当前安装的 App 版本号。</summary>
    internal string CurrentAppVersion => AppVersion(_context);

    /// <summary>获取可复用的 Android 宿主桥接处理器实例。</summary>
    internal IPortalHostBridgeHandler CreatePortalHostBridge() => _portalHostBridge ??= new AndroidPortalHostBridge(this);

    public RuntimeCoordinator Runtime { get; }

    /// <summary>ADR-0040: multi-source selection, settings state and the managed guest config (UI + start paths use it).</summary>
    public NetworkSettingsCoordinator Network { get; }

    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>The user-started operation running now (<c>start</c>, <c>runtime.import</c>, …), or null.</summary>
    public string? CurrentOperation => Volatile.Read(ref _operation);

    /// <summary>How the last operation ended, for the UI (ADR-0021); the log keeps the details.</summary>
    public OperationOutcome? LastOutcome => Volatile.Read(ref _lastOutcome);

    /// <summary>Progress of a running import (step and bytes), or null.</summary>
    public RuntimeProgress? Progress => Volatile.Read(ref _progress);

    /// <summary>What the home screen shows: the journal, the running operation and the last outcome.</summary>
    public HomeStatus Status => HomeStatus.From(Runtime.State.Current, CurrentOperation, LastOutcome);

    /// <summary>ADR-0031: the C# host's live start/stop milestone (null when no host exists yet).</summary>
    public DshHostPhase? HostPhase => Runtime.HostPhase;

    /// <summary>当前已就绪的 DSH 进程是否正以「完整 WebUI 兼容模式」运行（ADR-0034）。</summary>
    public bool IsFullWebUiCompatActive => Runtime.IsFullWebUiActive;

    /// <summary>
    ///     当前是否具备安全打开本机完整 WebUI 的条件（ADR-0036）：完整 WebUI 兼容模式已生效、宿主就绪、
    ///     端口合法且内存中持有启动令牌。不签发任何票据，仅用于按钮可用性判断。
    /// </summary>
    public bool CanOpenLocalWebUiPortal
    {
        get
        {
            var host = Runtime.Host;
            return IsFullWebUiCompatActive &&
                   host is { State: DshHostState.Ready, Port: > 0 and <= 65535, Web.CanIssue: true } &&
                   !string.IsNullOrWhiteSpace(host.Token);
        }
    }

    /// <summary>True while the eager warmup is starting DSH without the user's tap.</summary>
    public bool IsWarmingUp => Volatile.Read(ref _warmup) != 0;

    /// <summary>The journal, with the C# host's state while it owns the processes (ADR-0015).</summary>
    public string RuntimeState
    {
        get
        {
            var s = Runtime.State.Current;
            if (Runtime.HostOwnsProcesses)
                return
                    $"C# host={Runtime.HostState} · runtime={s.State} · dsh={s.Harness}{(s.ErrorCode is null ? "" : " · " + s.ErrorCode)}";
            return
                $"runtime={s.State} · dsh={s.Harness}{(s.DshVersion is { } v ? " · " + v : "")}{(s.ErrorCode is null ? "" : " · " + s.ErrorCode)}";
        }
    }

    public string LogText
    {
        get
        {
            lock (_logGate)
            {
                return string.Join('\n', _log);
            }
        }
    }

    /// <summary>Logs a host-side step (e.g. copying a picked file).</summary>
    public void Note(string line)
    {
        Append(line);
    }

    public void Dispose()
    {
        OnAppBackgroundChanged(false);
        Runtime.Terminals.Changed -= TrackTerminalWork;
        lock (_terminalSync)
        {
            _terminalClosed = true;
            _terminalLease?.Dispose();
            _terminalLease = null;
        }
        CloseDiagnosticPortal();
        _localPortalProxy.Dispose();
        Governance.Dispose();
        _services.Dispose();
        _http.Dispose();
        _networkMonitor.Dispose();
        _downloadHttp.Dispose();
    }

    /// <summary>
    ///     ADR-0032: a private-address source is refused with a stable <c>LAN_PERMISSION_DENIED</c> code when Android 17's
    ///     local-network grant is missing, instead of surfacing an indistinguishable timeout.
    /// </summary>
    private string? LanDenial(Uri uri)
    {
        return LocalNetworkAccess.IsLanHost(uri) && !LocalNetworkAccess.IsGranted(_context)
                   ? LocalNetworkCodes.PermissionDenied
                   : null;
    }

    /// <summary>创建只读工作区 Git 与 Diff 服务（N-06-01），复用工作区安全路径校验并通过 PRoot guest 运行 git。</summary>
    public WorkspaceGitService? CreateWorkspaceGitService()
    {
        if (!Directory.Exists(Layout.UserDataDir)) return null;
        var fs = new WorkspaceFileSystem(Layout.UserDataDir);
        var executor = new ProotGitCommandExecutor
            (
             new ProotGuestProcess(Layout)
            );
        return new WorkspaceGitService(fs, executor);
    }

    /// <summary>
    ///     签发一次性回环票据，返回浏览器可直接打开的代理地址（不含启动令牌）；条件不满足时返回 <c>null</c>。
    ///     严禁将返回值或票据写入日志、剪贴板或持久化存储。
    /// </summary>
    public Uri? TryIssueLocalWebUiPortalUri()
    {
        lock (_diagnosticGate)
        {
            if (_diagnosticPortal != null) return null;
            return CanOpenLocalWebUiPortal ? _localPortalProxy.TryIssueLaunchUri() : null;
        }
    }

    /// <summary>立即吊销全部一次性票据与代理会话（停止 / 重启 / 关闭兼容模式时调用）。</summary>
    public void RevokeLocalWebUiPortal()
    {
        CloseDiagnosticPortal();
        _localPortalProxy.RevokeAll();
    }

    /// <summary>浏览器是否仍在（或刚在窗口内）使用本机回环代理，用于保护空闲自动停机。</summary>
    private bool IsLocalWebUiPortalBusy()
    {
        if (Volatile.Read(ref _diagnosticPortal) != null) return true;
        return IsFullWebUiCompatActive && _localPortalProxy.HasActiveOrRecentClients(PortalIdleProtectionWindow);
    }

    private bool ShouldUseTrimmedWeb()
    {
        var selection = new WebUiChoice(RequestedMode);
        return selection.LocalProfile == WebUiProfile.Trimmed;
    }

    /// <summary>同步前后台状态到后台通知通道与 <see cref="SystemGovernanceMonitor" /> 空闲优雅停机循环（N-06-04 / N-08-02）。</summary>
    public void OnAppBackgroundChanged(bool inBackground)
    {
        Governance.SetAppInBackground(inBackground);
        CancellationTokenSource? oldCts;
        CancellationTokenSource? newCts = null;
        lock (_logGate)
        {
            oldCts = _idleStopCts;
            _idleStopCts = null;
            if (inBackground)
            {
                newCts = new CancellationTokenSource();
                _idleStopCts = newCts;
            }
        }

        oldCts?.Cancel();
        oldCts?.Dispose();
        if (newCts is not null)
        {
            var token = newCts.Token;
            _ = Task.Run(() => IdleStopMonitorLoopAsync(token), token);
        }
    }

    private readonly Lock _terminalSync = new();
    private IDisposable? _terminalLease;
    private bool _terminalClosed;

    private IDisposable AcquireUploadLease() => Governance.Leases.Acquire(WorkLeaseKind.Upload, "portal.upload");

    private void TrackTerminalWork()
    {
        lock (_terminalSync)
        {
            if (_terminalClosed) return;
            if (Runtime.Terminals.Count > 0)
                _terminalLease ??= Governance.Leases.Acquire(WorkLeaseKind.Terminal, "terminal");
            else
            {
                _terminalLease?.Dispose();
                _terminalLease = null;
            }
        }
    }

    private bool WorkIdle() => IdleStopPolicy.WorkIdle(
        null,
        IsLocalWebUiPortalBusy(), Runtime.Terminals.Count);

    private async Task IdleStopMonitorLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var hostRunning = Runtime.Host is { State: DshHostState.Ready } or { OwnsProcesses: true };
                var decision = Governance.EvaluateIdleStop
                    (hostRunning, WorkIdle());
                if (decision == IdleStopDecision.Stop)
                    // 瞬态 busy 等失败不应让空闲回收永久退出：只有真正停机成功才结束循环，否则下一 tick 重试。
                    if (await RunIdleStopAsync().ConfigureAwait(false))
                        return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<bool> RunIdleStopAsync()
    {
        var stopped = false;
        await RunExclusive
            (
             "stop", async () =>
             {
                 // 空闲自动停机不置位 _userStopped，以便下次回到前台仍按 WarmupPolicy 自动预热（5C 闭环）。
                 var decision = Governance.EvaluateIdleStop
                     (
                      Runtime.Host is { State: DshHostState.Ready } or { OwnsProcesses: true },
                      WorkIdle()
                     );
                 if (decision != IdleStopDecision.Stop)
                 {
                     Append($"idle-stop: skipped ({decision})");
                     return;
                 }

                 RevokeLocalWebUiPortal();
                 var r = await Runtime.StopAsync(CancellationToken.None).ConfigureAwait(false);
                 stopped = r.Ok;
                 Append
                     (
                      r.Ok ? $"idle-stop: graceful ok ({r.Snapshot.State})" : $"idle-stop FAILED {r.Code}: {r.Message}"
                     );
             }
            ).ConfigureAwait(false);
        return stopped;
    }

    /// <summary>
    ///     ADR-0031 eager warmup: start DSH in the background so a later tap lands on a READY host. Silent by design - a
    ///     failure only reaches the log. Returns false when <see cref="WarmupPolicy" /> says no or another start already won.
    /// </summary>
    public async Task<bool> TryWarmupAsync(bool enabled, bool lowBattery, bool powerSave)
    {
        if (Runtime.Backend == DshMobile.Runtime.Guest.GuestBackend.Droidspaces) return false;
        var journal = Runtime.State.Current;
        var idle = WarmupPolicy.LayersReady(
            journal is { State: DshMobile.Runtime.RuntimeState.Ready, Harness: HarnessState.Stopped },
            journal.DshVersion);
        var heat = Governance.CurrentHeatGovernance();
        var decision = WarmupPolicy.Decide
            (
             enabled, Volatile.Read(ref _userStopped) != 0, IsBusy, idle, lowBattery, powerSave, heat.Tier
            );
        if (decision != WarmupDecision.Start)
        {
            Append($"warmup: skipped ({decision}, heat={heat.Tier})");
            return false;
        }

        if (Interlocked.CompareExchange(ref _warmup, 1, 0) != 0) return false;
        Append("warmup: starting DSH in the background (ADR-0031)");
        try
        {
            await RunStartAsync(true).ConfigureAwait(false);
            return true;
        }
        finally
        {
            Volatile.Write(ref _warmup, 0);
        }
    }

    /// <summary>Raised on an arbitrary thread whenever the log or busy state changes.</summary>
    public event EventHandler? Changed;

    public void ClearLog()
    {
        lock (_logGate)
        {
            _log.Clear();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Device / runtime facts: Android APIs, the native library, the runtime on disk.</summary>
    public Task RunInfoAsync()
    {
        return RunExclusive
            (
             "info", async () =>
             {
                 var app = _context.PackageManager!.GetPackageInfo(_context.PackageName!, 0);
                 Append
                     (
                      $"app {_context.PackageName} {app?.VersionName ?? "?"} · .NET {Environment.Version} · runtime impl={RuntimeCoordinator.Implementation}"
                     );
                 Append
                     (
                      $"device sdk={(int)Build.VERSION.SdkInt} abis=[{string.Join(",", Build.SupportedAbis ?? [])}] model={Build.Model}"
                     );
                 var native = DshNativeLibrary.Probe();
                 Append($"native={(native.Ok ? "abi " + native.Value : native.Code)} journal={Layout.JournalFile}");
                 if (await Runtime.ReadFactsAsync(CancellationToken.None).ConfigureAwait(false) is { } f)
                     Append
                         (
                          "runtime (C#): " + f.Describe
                              (
                               Runtime.State.Current.State.ToString(), Runtime.State.Current.Harness.ToString(),
                               Runtime.Host?.TokenRevision is not null
                              )
                         );
             }
            );
    }

    /// <summary>Copies a selected document to private cache and imports it under the same operation lock.</summary>
    public Task RunPickedImportAsync(Android.Net.Uri uri, bool dsh)
    {
        var operation = dsh ? HomeStatus.ImportDshOperation : HomeStatus.ImportOperation;
        return RunExclusive
            (
             operation, () => Task.Run
                 (async () =>
                  {
                      DirectoryInfo? staging = null;
                      try
                      {
                          string path;
                          try
                          {
                              var resolver = _context.ContentResolver!;
                              var name = WorkspaceFileSystem.SanitizeFileName
                                  (DocumentPicker.DisplayName(resolver, uri));
                              if (dsh && DshLayerInstaller.VersionFromFileName(name) is null)
                              {
                                  Report
                                      (
                                       false, RuntimeErrorCodes.BadRequest,
                                       $"expected <version>.tar.zst or <version>.tar.gz: {name}"
                                      );
                                  return;
                              }

                              staging = Directory.CreateDirectory
                                  (
                                   Path.Combine
                                       (_context.CacheDir!.AbsolutePath, "runtime-import", Guid.NewGuid().ToString("N"))
                                  );
                              path = Path.Combine(staging.FullName, name);
                              Append($"import: copying {name} from picker ...");
                              await using var input = resolver.OpenInputStream
                                                          (uri) ?? throw new IOException("cannot open picked file");
                              await using var output = File.Create(path);
                              await input.CopyToAsync(output).ConfigureAwait(false);
                          }
                          catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                                                     or Java.Lang.Exception)
                          {
                              Report(false, RuntimeErrorCodes.BundleUnreadable, $"{e.GetType().Name}: {e.Message}");
                              Append($"import: copy failed: {e.Message}");
                              return;
                          }

                          if (dsh)
                              await ImportDshAsync(path).ConfigureAwait(false);
                          else
                              await ImportRuntimeAsync(path).ConfigureAwait(false);
                      }
                      finally
                      {
                          try
                          {
                              staging?.Delete(true);
                          }
                          catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                          {
                              Append($"import: could not remove the cache copy: {e.Message}");
                          }
                      }
                  }
                 ), true
            );
    }

    private async Task ImportRuntimeAsync(string path)
    {
        var progress = new Progress<RuntimeProgress>
            (p =>
             {
                 Volatile.Write(ref _progress, p);
                 Changed?.Invoke(this, EventArgs.Empty);
             }
            );
        var r = await Runtime.InstallAsync(new RuntimePackage(path), progress, CancellationToken.None).ConfigureAwait
                    (false);
        Report(r.Ok, r.Code, r.Message);
        Append
            (
             r.Ok
                 ? "import: ok"
                 : $"import FAILED {r.Code}{(r.UpstreamCode is null ? "" : "/" + r.UpstreamCode)}: {r.Message}"
            );
        await LogStatusAsync("status").ConfigureAwait(false);
    }

    private async Task ImportDshAsync(string path)
    {
        var r = await Runtime.InstallDshFromFileAsync(path, CancellationToken.None).ConfigureAwait(false);
        var detail = r.Ok
                         ? Rows.Fmt
                             (
                              _context,
                              r.Changed
                                  ? ResourceConstant.String.runtime_dsh_import_installed
                                  : ResourceConstant.String.runtime_dsh_import_kept, r.Version ?? "?"
                             )
                         : r.Message;
        Report(r.Ok, r.Code, detail);
        Append
            (
             r.Ok
                 ? $"dsh import: {(r.Changed ? $"installed {r.Version}" : $"kept {r.Version}")}"
                 : $"dsh import FAILED {r.Code}: {r.Message}"
            );
        await LogStatusAsync("status").ConfigureAwait(false);
    }

    /// <summary>MIGRATION row 18: the C# rollback to the previous runtime body (refused while anything runs).</summary>
    public Task RunRollbackAsync()
    {
        return RunExclusive
            (
             "runtime.rollback", async () =>
             {
                 var r = await Runtime.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                 Report(r.Ok, r.Code, r.Message);
                 Append(r.Ok ? $"rollback: ok ({r.Message})" : $"rollback FAILED {r.Code}: {r.Message}");
                 await LogStatusAsync("status").ConfigureAwait(false);
             }
            );
    }

    /// <summary>A host-side step of <paramref name="operation" /> that failed before the operation itself could run.</summary>
    public void Fail(string operation, string code, string message)
    {
        Volatile.Write(ref _lastOutcome, new OperationOutcome(operation, false, code, message, DateTimeOffset.Now));
        Append($"{operation} FAILED {code}: {message}");
    }

    /// <summary>
    ///     启动 DSH。5B：同一时刻只执行一次启动；后台预热进行中时用户点击启动会附着到同一次启动并等待结果
    ///     （不吞点击、不并发起第二个 DSH）。显式用户启动会先清除“用户已停止”锁存与持久化标记；静默预热不触碰它。
    /// </summary>
    /// <summary>ADR-0040: probe (force on cold start, TTL otherwise) without blocking the caller.</summary>
    public Task RefreshNetworkAsync(bool force, string trigger)
    {
        return Network.RefreshAsync(force, trigger);
    }

    public async Task RunStartAsync(bool silent = false)
    {
        var userInitiated = !silent;
        if (userInitiated)
        {
            // 显式用户启动立即解除“已停止”锁存并同步落盘，允许后续预热与门户进入。
            Volatile.Write(ref _userStopped, 0);
            Volatile.Write(ref _stopRequested, 0);
            UiPrefs.SetUserStoppedExplicit(_context, false);
        }

        // 仅用于观测（docs/STARTUP_PERF.md）：开启详细诊断时把启动性能记录写入 Logcat；
        // 应用内操作日志与所有既有消息保持不变。
        var trace = UiPrefs.StartupTraceEnabled
                        (_context)
                        ? StartupTrace.Start(line => Log.Info(LogTag, line))
                        : StartupTrace.Disabled;
        var clicked = trace.Mark();

        var candidateCts = new CancellationTokenSource();
        var flight = _startFlights.Start(ct => StartExclusiveAsync(trace, clicked, ct), candidateCts.Token);
        if (flight.IsOwner)
        {
            var cancelImmediately = false;
            lock (_startControlGate)
            {
                _startCts = candidateCts;
                _activeStartTask = flight.Task;
                // 若停机请求恰好在登记前到达，则立即取消这次启动，避免其继续占用互斥锁。
                cancelImmediately = Volatile.Read(ref _stopRequested) != 0;
            }

            if (cancelImmediately)
            {
                try
                {
                    candidateCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 启动刚结束并已释放令牌，忽略。
                }
            }
        }
        else
        {
            // 附着到已有启动时不需要独立的取消令牌，立即释放。
            candidateCts.Dispose();
        }

        RuntimeStartResult result;
        try
        {
            try
            {
                result = await flight.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = new RuntimeStartResult
                    (false, RuntimeErrorCodes.InvalidTransition, "start was canceled", Runtime.State.Current);
            }
            catch (Exception e)
            {
                result = new RuntimeStartResult
                    (false, "EXCEPTION", $"{e.GetType().Name}: {e.Message}", Runtime.State.Current);
            }
        }
        finally
        {
            if (flight.IsOwner)
            {
                // 仅当登记项仍指向本次启动时才清理，防止误清后续启动的状态；候选令牌由本次启动负责释放。
                lock (_startControlGate)
                {
                    if (ReferenceEquals(_startCts, candidateCts)) _startCts = null;
                    if (ReferenceEquals(_activeStartTask, flight.Task)) _activeStartTask = null;
                }

                candidateCts.Dispose();
            }
        }

        if (!userInitiated)
            // 静默预热失败只写操作日志（由 StartExclusiveAsync 完成），不弹错误卡片、不写 LastOutcome。
            return;

        // 用户显式等待的结果必须上报（包括“附着到预热后失败”的情况），不能静默丢弃。
        Volatile.Write
            (
             ref _lastOutcome, new OperationOutcome("start", result.Ok, result.Code, result.Message, DateTimeOffset.Now)
            );
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>单飞启动的实际执行体：只有拿到单写者锁的那一次会真正启动 DSH。</summary>
    private async Task<RuntimeStartResult> StartExclusiveAsync(StartupTrace trace, double clicked, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            Append("start: skipped, another operation is running");
            return new RuntimeStartResult
                (false, RuntimeErrorCodes.InvalidTransition, "another operation is running", Runtime.State.Current);
        }

        Volatile.Write(ref _operation, "start");
        Volatile.Write(ref _progress, null);
        Changed?.Invoke(this, EventArgs.Empty);
        using var lease = AcquireOperationLease("start");
        try
        {
            trace.EmitSpan("ui.click_to_bridge", clicked);
            // ADR-0040: pick a source (≤1.5 s) and refresh the managed guest files before DSH reads them.
            await Network.EnsureReadyAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
            var r = await Runtime.StartAsync(DshProfile.Web, ct, trace).ConfigureAwait(false);
            var s = r.Snapshot;
            Append
                (
                 r.Ok
                     ? $"start: ok sandbox={s.State} dsh={s.Harness} version={s.DshVersion ?? "-"} gen={s.Generation}"
                     : $"start FAILED {r.Code}{(r.UpstreamCode is null ? "" : "/" + r.UpstreamCode)}: {r.Message} (state={s.State} dsh={s.Harness})"
                );
            trace.EmitSpan
                (
                 "bridge.complete", clicked, r.Ok ? StartupTrace.Ok : StartupTrace.Failed,
                 r.Ok ? null : new Dictionary<string, object?> { ["code"] = r.Code }
                );
            return r;
        }
        catch (Exception e)
        {
            Append($"start: EXCEPTION {e.GetType().Name}: {e.Message}");
            Log.Error(LogTag, e.ToString());
            trace.EmitSpan
                (
                 "bridge.complete", clicked, StartupTrace.Failed,
                 new Dictionary<string, object?> { ["code"] = "EXCEPTION" }
                );
            return new RuntimeStartResult
                (false, "EXCEPTION", $"{e.GetType().Name}: {e.Message}", Runtime.State.Current);
        }
        finally
        {
            Volatile.Write(ref _operation, null);
            Volatile.Write(ref _progress, null);
            Volatile.Write(ref _busy, 0);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RunStopAsync()
    {
        // 显式停机立即置位并持久化，阻止新的后台预热与自动进入门户。
        Volatile.Write(ref _stopRequested, 1);
        Volatile.Write(ref _userStopped, 1);
        UiPrefs.SetUserStoppedExplicit(_context, true);
        RevokeLocalWebUiPortal();
        Changed?.Invoke(this, EventArgs.Empty);

        CancellationTokenSource? startCts;
        Task<RuntimeStartResult>? activeStart;
        lock (_startControlGate)
        {
            startCts = _startCts;
            activeStart = _activeStartTask;
        }

        try
        {
            startCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 启动刚结束并已释放令牌，忽略。
        }

        if (activeStart is { IsCompleted: false })
        {
            // 在 _busy 互斥锁外等待启动体退出并释放互斥锁；取消、超时与启动失败均属预期。
            try
            {
                await activeStart.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        try
        {
            await RunExclusive
                (
                 "stop", async () =>
                 {
                     RevokeLocalWebUiPortal();
                     var r = await Runtime.StopAsync(CancellationToken.None).ConfigureAwait(false);
                     Report(r.Ok, r.Code, r.Message);
                     Append
                         (
                          r.Ok
                              ? $"stop: ok ({r.Snapshot.State})"
                              : $"stop FAILED {r.Code}: {r.Message} (state={r.Snapshot.State})"
                         );
                 }
                ).ConfigureAwait(false);
        }
        finally
        {
            // 即使极端情况下独占执行被跳过也复位停机请求，避免后续显式启动被阻止。
            Volatile.Write(ref _stopRequested, 0);
        }
    }

    /// <summary>PR-07（N-07-02）：在操作互斥锁内重启 DSH 宿主，使已保存的插件安装/卸载/启停变更生效。</summary>
    public async Task<RuntimeStartResult> RunRestartForPluginsAsync(CancellationToken ct)
    {
        RuntimeStartResult? result = null;
        await RunExclusive
            (
             "restart", async () =>
             {
                 RevokeLocalWebUiPortal();
                 var r = await Runtime.RestartWebHostAsync(ct).ConfigureAwait(false);
                 result = r;
                 Report(r.Ok, r.Code, r.Message);
                 if (r.Ok)
                 {
                     // 成功重启后 DSH 已在运行，清除“已停止”锁存与持久化标记。
                     Volatile.Write(ref _userStopped, 0);
                     UiPrefs.SetUserStoppedExplicit(_context, false);
                 }

                 var s = r.Snapshot;
                 Append
                     (
                      r.Ok
                          ? $"restart: ok sandbox={s.State} dsh={s.Harness} version={s.DshVersion ?? "-"} gen={s.Generation}"
                          : $"restart FAILED {r.Code}: {r.Message}"
                     );
             }, true
            ).ConfigureAwait(false);

        return result ?? new RuntimeStartResult
                   (
                    false,
                    RuntimeErrorCodes.InvalidTransition,
                    "another operation is running",
                    Runtime.State.Current
                   );
    }

    /// <summary>
    ///     Runtime state, health, the host's own view, then the fixed guest diagnostics (uname/debian/node/dsh
    ///     --version).
    /// </summary>
    public Task RunDiagnosticsAsync()
    {
        return RunExclusive
            (
             "diagnostics", async () =>
             {
                 await LogStatusAsync("status").ConfigureAwait(false);
                 var h = await HttpHealthProbe.CheckAsync().ConfigureAwait(false);
                 Append
                     (
                      $"health: port={h.PortOpen} webUi={h.WebUiReady} http={h.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-"}{(h.Error is null ? "" : " error=" + h.Error)}"
                     );
                 foreach (var line in await Runtime.DescribeHostAsync(CancellationToken.None).ConfigureAwait(false))
                     Append(line);

                 // Each command in its own PRoot, independent of the host.
                 foreach (var (key, r) in await Runtime.RunGuestDiagnosticsAsync(CancellationToken.None).ConfigureAwait
                                              (false))
                 {
                     var output = r.Output.Trim();
                     Append
                         (
                          $"diag {key}: {(r.Ok ? output : "FAILED " + (r.Error ?? $"exit={r.ExitCode}") + (output.Length > 0 ? " | " + output[..Math.Min(output.Length, 400)] : ""))}"
                         );
                 }
             }
            );
    }

    /// <summary>
    ///     vNext PR-02 (read-only): fetches and verifies the channel's signed release manifest and logs what could be
    ///     updated. Installs nothing. Without a pinned release key this reports UPDATE_NO_TRUSTED_KEYS and does not go online.
    /// </summary>
    public Task RunUpdateCheckAsync(string channel)
    {
        return RunUpdateCheckForResultAsync(channel);
    }

    /// <summary>执行一次前景更新检查并返回验证结果（供首页在线初始化确认弹窗使用）。</summary>
    public async Task<ReleaseDiscoveryResult?> RunUpdateCheckForResultAsync(string channel)
    {
        ReleaseDiscoveryResult? result = null;
        await RunExclusive
            (
             HomeStatus.UpdateCheckOperation, async () =>
             {
                 using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                 var r = await Updates.CheckAsync(channel, cts.Token).ConfigureAwait(false);
                 Volatile.Write(ref _lastCheck, new CheckSnapshot(channel, r));
                 result = r;
                 Report(r.Ok, r.Code, r.Message);
                 foreach (var line in UpdateChecker.Describe(channel, r)) Append(line);
             }
            ).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    ///     ADR-0029: 启动或回到前台时的静默只读检查。不占用前景操作锁、不弹出失败卡片、不下载制品；
    ///     仅当内置公钥已配置且清单验签通过时刷新 <see cref="LastCheck" /> 以在首页提示新版本。
    /// </summary>
    public async Task RunAutoUpdateCheckAsync(string channel, Action? onCompleted = null)
    {
        if (ReleaseTrust.BuiltIn.IsEmpty || IsBusy) return;
        if (Interlocked.CompareExchange(ref _autoCheckRunning, 1, 0) != 0) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var r = await Updates.CheckAsync(channel, cts.Token).ConfigureAwait(false);
            if (r.Ok)
            {
                Volatile.Write(ref _lastCheck, new CheckSnapshot(channel, r));
                onCompleted?.Invoke();
                foreach (var line in UpdateChecker.Describe(channel, r)) Append($"auto-{line}");
                Changed?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Append($"auto-update check ({channel}) skipped/failed {r.Code}: {r.Message}");
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException)
        {
            Append($"auto-update check ({channel}) failed: {e.Message}");
        }
        finally
        {
            Volatile.Write(ref _autoCheckRunning, 0);
        }
    }

    /// <summary>
    ///     vNext PR-05 / PR-06 / ADR-0029: 按 <see cref="LastCheck" /> 下载、校验并在线安装 Runtime 和/或 DSH 更新，
    ///     经健康探测通过后提交，失败自动恢复旧层。仅下载阶段可取消（<see cref="CancelUpdate" />）。
    /// </summary>
    public Task RunUpdateInstallAsync(bool stopConfirmed)
    {
        return RunExclusive
            (
             HomeStatus.UpdateInstallOperation, async () =>
             {
                 if (Volatile.Read(ref _lastCheck) is not { } snapshot)
                 {
                     Report
                         (
                          false, UpdateTransactionCodes.NothingToInstall,
                          "check for updates first"
                         );
                     return;
                 }

                 var (channel, check) = snapshot;
                 using var cts = new CancellationTokenSource();
                 Volatile.Write(ref _updateCts, cts);
                 try
                 {
                     var progress = new Progress<UpdateProgress>
                         (p =>
                          {
                              Volatile.Write(ref _progress, new RuntimeProgress(p.Phase, p.Received, p.Total));
                              Changed?.Invoke(this, EventArgs.Empty);
                          }
                         );
                     var r = await UpdateInstaller.InstallPlanAsync
                                 (check, channel, stopConfirmed, progress, cts.Token).ConfigureAwait(false);
                     Report(r.Ok, r.Code, r.Message);
                     Append
                         (
                          r.Ok
                              ? $"update: {r.Message} (installed {r.InstalledVersion ?? "-"})"
                              : $"update FAILED {r.Code} at {r.Phase}: {r.Message} (installed {r.InstalledVersion ?? "-"})"
                         );
                     if (r.Ok && check.Ok && check.Manifest is { } manifest)
                     {
                         var installedNow = InstalledVersionsReader.Read
                             (Layout, AppVersion(_context), AppVersionCode(_context));
                         var updatedChoices = ReleaseCatalog.Evaluate
                             (manifest, installedNow, DeviceAbi());
                         Volatile.Write
                             (ref _lastCheck, new CheckSnapshot(channel, check with { Choices = updatedChoices }));
                     }

                     await LogStatusAsync("status").ConfigureAwait(false);
                 }
                 finally
                 {
                     Volatile.Write(ref _updateCts, null);
                 }
             }
            );
    }

    /// <summary>兼容旧调用点，转发到 <see cref="RunUpdateInstallAsync" />。</summary>
    public Task RunDshUpdateAsync(bool stopConfirmed)
    {
        return RunUpdateInstallAsync(stopConfirmed);
    }

    /// <summary>
    ///     ADR-0049：按 <see cref="LastCheck" /> 下载、校验并移交 App APK 给 Android 系统安装器。
    ///     只在下载阶段可取消（<see cref="CancelUpdate" />）；系统接管后本进程会被重启。
    /// </summary>
    public Task RunAppUpdateInstallAsync()
    {
        return RunExclusive
            (
             HomeStatus.UpdateInstallOperation, async () =>
             {
                 if (Volatile.Read(ref _lastCheck) is not { } snapshot)
                 {
                     Report(false, UpdateTransactionCodes.NothingToInstall, "check for updates first");
                     return;
                 }

                 var (channel, check) = snapshot;
                 using var cts = new CancellationTokenSource();
                 Volatile.Write(ref _updateCts, cts);
                 try
                 {
                     var progress = new Progress<UpdateProgress>
                         (p =>
                          {
                              Volatile.Write(ref _progress, new RuntimeProgress(p.Phase, p.Received, p.Total));
                              Changed?.Invoke(this, EventArgs.Empty);
                          }
                         );
                     var r = await UpdateInstaller.InstallAppAsync(check, channel, progress, cts.Token).ConfigureAwait
                                 (false);
                     Report(r.Ok, r.Code, r.Message);
                     Append
                         (
                          r.Ok
                              ? $"app update: {r.Message} (handed off {r.InstalledVersion ?? "-"})"
                              : $"app update FAILED {r.Code} at {r.Phase}: {r.Message}"
                         );
                 }
                 finally
                 {
                     Volatile.Write(ref _updateCts, null);
                 }
             }
            );
    }

    /// <summary>Cancels a running update download (later phases are not cancellable and ignore this).</summary>
    public void CancelUpdate()
    {
        try
        {
            Volatile.Read(ref _updateCts)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the download just ended
        }
    }

    /// <summary>Copyable text: the last check, the planner's notes and the last update record (no secrets).</summary>
    public string UpdateDiagnostics()
    {
        var lines = new List<string>
        {
            $"app {AppVersion(_context)} ({AppVersionCode(_context)}) abi {DeviceAbi()}"
        };
        if (LastCheck is { } c && LastCheckChannel is { } ch)
        {
            lines.AddRange(UpdateChecker.Describe(ch, c));
            if (c.Ok) lines.AddRange(UpdatePlanner.Plan(c.Choices).Notes.Select(n => "  note: " + n));
        }
        else
        {
            lines.Add("update check: not run in this session");
        }

        if (UpdateInstaller.LastState is { } s)
            lines.Add
                (
                 $"last update: {s.Kind} {s.Version} {s.Phase}{(s.Code is null ? "" : " " + s.Code)} at {s.UpdatedAt:O}{(s.Message is null ? "" : " — " + s.Message)}"
                );
        return string.Join('\n', lines);
    }

    private static string AppVersion(Context context)
    {
        return context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.VersionName is { Length: > 0 } v
                   ? v
                   : "0.0.0";
    }

    /// <summary>当前已安装 APK 的 versionCode（ADR-0049 拒绝降级用）；读取失败时返回 0。</summary>
    private static long AppVersionCode(Context context)
    {
        return context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.LongVersionCode ?? 0;
    }

    /// <summary>The release-manifest ABI of this device: <c>arm64</c> for arm64-v8a, else the Android ABI name.</summary>
    private static string DeviceAbi()
    {
        return Build.SupportedAbis is { Count: > 0 } abis
                   ? abis[0] == "arm64-v8a" ? "arm64" : abis[0]
                   : "unknown";
    }

    /// <summary>
    ///     PR-06 developer acceptance: the guest login shell on a C#-owned PTY (libdshmobile_native), driven by PtyProbe.
    ///     The steps (prompt, tty, resize, ^C, exit, no orphans) are logged.
    /// </summary>
    public Task RunPtyProbeAsync()
    {
        return RunExclusive
            (
             PtyProbe.Slice, async () =>
             {
                 var native = DshNativeLibrary.Probe();
                 Append
                     (
                      native.Ok
                          ? $"native: libdshmobile_native ABI {native.Value}"
                          : $"native: {native.Code}: {native.Message}"
                     );
                 using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                 var r = await Runtime.ProbePtyAsync(cts.Token).ConfigureAwait(false);
                 foreach (var step in r.Steps)
                     Append($"pty {step.Name}: {(step.Ok ? "ok" : "FAILED")} ({step.Detail}, {step.Ms} ms)");
             }
            );
    }

    /// <summary>
    ///     TASK-005: runs the guest probe for every shipped profile, in order, and logs each check (MIGRATION row 24: the C#
    ///     PRoot launcher, <see cref="RuntimeCoordinator.ProbeProfileAsync" />).
    /// </summary>
    public Task RunProbesAsync()
    {
        return RunExclusive
            (
             "dsh.probe", async () =>
             {
                 var summary = new List<string>();
                 foreach (var profile in DshProfiles.All)
                 {
                     var sw = Stopwatch.StartNew();
                     var o = await Runtime.ProbeProfileAsync(profile, CancellationToken.None).ConfigureAwait(false);
                     if (o.Result is not { } r)
                     {
                         Append($"probe {profile} FAILED {o.ErrorCode}: {o.Error}");
                         summary.Add($"{profile}=ERROR");
                         continue;
                     }

                     Append
                         (
                          $"probe {profile}: {r.Status.ToUpperInvariant()} shim={r.Shim} ({sw.Elapsed.TotalSeconds:F1} s)"
                         );
                     foreach (var c in r.Checks)
                         Append
                             (
                              $"  {(c.Ok ? "ok  " : "FAIL")} {c.Name}{(c.Ms is { } ms ? $" {ms} ms" : "")}: {c.Detail}"
                             );

                     summary.Add($"{profile}={r.Status}");
                 }

                 Append("probe summary: " + string.Join(" ", summary));
             }
            );
    }

    /// <summary>The status line, from what C# reads on disk.</summary>
    private async Task LogStatusAsync(string what)
    {
        if (await Runtime.ReadFactsAsync(CancellationToken.None).ConfigureAwait(false) is not { } f)
        {
            Append($"{what}: no runtime layout");
            return;
        }

        var s = Runtime.State.Current;
        Append
            (
             $"{what}: " + f.Describe(s.State.ToString(), s.Harness.ToString(), Runtime.Host?.TokenRevision is not null)
            );
    }

    private async Task RunExclusive
        (string name, Func<Task> body, bool reportBusy = false, StartupTrace? startupTrace = null)
    {
        var started = startupTrace?.Mark();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            if (reportBusy)
                Fail
                    (
                     name, RuntimeErrorCodes.InvalidTransition,
                     "another operation is running; retry the import after it completes"
                    );
            else
                Append($"{name}: skipped, another operation is running");
            if (startupTrace is not null && started is { } busyMark)
                startupTrace.EmitSpan("bridge.complete", busyMark, StartupTrace.Busy);
            return;
        }

        Volatile.Write(ref _operation, name);
        Volatile.Write(ref _progress, null);
        Changed?.Invoke(this, EventArgs.Empty);
        using var lease = AcquireOperationLease(name);
        try
        {
            await body().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Report(false, "EXCEPTION", $"{e.GetType().Name}: {e.Message}");
            Append($"{name}: EXCEPTION {e.GetType().Name}: {e.Message}");
            Log.Error(LogTag, e.ToString());
            if (startupTrace is not null && started is { } failedMark)
                startupTrace.EmitSpan
                    (
                     "bridge.complete", failedMark, StartupTrace.Failed,
                     new Dictionary<string, object?> { ["code"] = "EXCEPTION" }
                    );
        }
        finally
        {
            Volatile.Write(ref _operation, null);
            Volatile.Write(ref _progress, null);
            Volatile.Write(ref _busy, 0);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Records how the running operation ended (<see cref="LastOutcome" />).</summary>
    private void Report(bool ok, string code, string? message)
    {
        if (CurrentOperation is { } op)
            Volatile.Write(ref _lastOutcome, new OperationOutcome(op, ok, code, message, DateTimeOffset.Now));
    }

    private void Append(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss.fff} {line}";
        Log.Info(LogTag, stamped);
        lock (_logGate)
        {
            _log.AddLast(stamped);
            while (_log.Count > MaxLogLines) _log.RemoveFirst();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private IDisposable? AcquireOperationLease(string operation)
    {
        return operation switch
               {
                   HomeStatus.UpdateInstallOperation => Governance.Leases.Acquire(WorkLeaseKind.Update, operation),
                   HomeStatus.ImportOperation or HomeStatus.ImportDshOperation or "runtime.rollback"
                    or "runtime.prepare" =>
                       Governance.Leases.Acquire(WorkLeaseKind.Setup, operation),
                   _ => null
               };
    }

    /// <summary>本进程最近一次更新检查的结果与通道，原子读写以避免跨线程撕裂。</summary>
    private sealed record CheckSnapshot(string Channel, ReleaseDiscoveryResult Result);
}
