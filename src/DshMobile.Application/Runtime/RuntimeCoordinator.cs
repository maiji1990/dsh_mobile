#region

using DshMobile.Application.Shadow;
using DshMobile.Application.Terminal;
using DshMobile.Core.Contracts;
using DshMobile.Core.Diagnostics;
using DshMobile.Core.Terminal;
using DshMobile.Runtime;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Migration;
using DshMobile.Runtime.Plugins;
using DshMobile.Runtime.Supervision;
using DshMobile.Runtime.Terminal;
using DshMobile.Runtime.Updates;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

#endregion

namespace DshMobile.Application.Runtime;

/// <summary>
///     Supervises runtime operations, all in C# since PR-10 (ADR-0018): the <see cref="DshHost" /> starts and owns the
///     sandbox
///     and DSH processes, the runtime state is read from disk (<see cref="RuntimeStatusReader" />), imports of the runtime
///     body and of the DSH layer (ADR-0027), rollback, guest commands and probes go through the C#
///     layers. Keeps the PR-00 fix of the former bridge flow:
///     <list type="bullet">
///         <item>start fails -> whatever was started is gone, then the foreground service is released; state Failed.</item>
///         <item>DSH given up by the health loop -> sandbox kept for diagnostics, service kept; harness Failed.</item>
///         <item>stop fails -> foreground service is kept (processes may still be alive); state Failed.</item>
///     </list>
///     Every transition goes through <see cref="RuntimeStateMachine" /> (durable journal). Operations are serialized.
/// </summary>
public sealed class RuntimeCoordinator : IDisposable
{
    /// <summary>Implementation name in the journal and the diagnostics.</summary>
    public const string Implementation = "csharp";

    /// <summary>Journal error code for a C#-hosted DSH the health loop gave up on.</summary>
    public const string DshUnhealthy = "DSH_UNHEALTHY";

    private readonly IBundledAssets? _assets;
    private readonly IForegroundServiceController _foreground;
    private readonly Lock _hookLock = new();
    private readonly Func<RuntimeLayout, Action<string>, TimeProvider, IDshHost> _hostFactory;
    private readonly List<Func<CancellationToken, Task>> _hostStoppingHooks = [];

    /// <summary>面向浏览器回环代理的稳定令牌视图（宿主尚未创建时也能安全转发）。</summary>
    private readonly HostTokenSourceAdapter _hostTokenSource;

    private readonly IDiagnosticsLog _log;
    private readonly Lock _migration = new();
    private readonly SemaphoreSlim _op = new(1, 1);
    private readonly RuntimeOptions _options;
    private readonly IShadowReportSink _reports;

    private readonly TimeProvider _time;

    /// <summary>当前进程是否持有处于 <c>probing</c> 阶段的运行时主体安装（在线更新健康检查中）。</summary>
    private bool _bodyProbeHeld;

    /// <summary>
    ///     The last <see cref="SyncAsync" />'s settling of an interrupted body import; null when it did not run (host
    ///     owns processes).
    /// </summary>
    private RuntimeBodyRecovery? _bodyRecovery;

    /// <summary>This process holds a DSH layer install at <c>probing</c> (its update health check is running).</summary>
    private bool _dshProbeHeld;

    private IDshHost? _host;
    private Task<IReadOnlySet<string>>? _knownCommands;
    private bool _namesMigrated;

    public RuntimeCoordinator
    (
        RuntimeLayout layout,
        RuntimeStateMachine state,
        IForegroundServiceController foreground,
        IDiagnosticsLog log,
        IShadowReportSink reports,
        RuntimeOptions? options = null,
        TimeProvider? time = null,
        Func<RuntimeLayout, Action<string>, TimeProvider, IDshHost>? hostFactory = null,
        IBundledAssets? bundledAssets = null
    )
    {
        ArgumentNullException.ThrowIfNull(layout);
        Layout = layout;
        State = state;
        _foreground = foreground;
        _log = log;
        _reports = reports;
        _options = options ?? new RuntimeOptions();
        _time = time ?? TimeProvider.System;
        _assets = bundledAssets;
        _hostFactory = hostFactory ?? ((l, note, t) => new DshHost(l, note, t, null, null, _options.HostOptions));
        _hostTokenSource = new HostTokenSourceAdapter(this);
    }

    public RuntimeLayout Layout { get; }

    public GuestBackend Backend => Layout.Backends.Current;

    // Replacing a layer leaves the running container bound to the old directory. Finish/recovery
    // operations still need to settle any transaction that was already in progress.
    public bool LayerMaintenanceBlocked => Backend == GuestBackend.Droidspaces;
    public const string SwitchToPRoot = "DROIDSPACES_SWITCH_TO_PROOT";
    public const string SwitchToPRootHint = "请先停止 DSH 并切回 PRoot，再安装、更新或回滚运行层。维护完成后请重启 Droidspaces 容器以刷新挂载。";

    /// <summary>Native launch page only. Selecting a backend never runs a privileged command.</summary>
    public async Task<string?> SelectBackendAsync(GuestBackend backend, CancellationToken ct = default)
    {
        const string busy = "GUEST_BACKEND_BUSY";
        if (!Enum.IsDefined(backend)) return "GUEST_BACKEND_INVALID";
        if (!await _op.WaitAsync(0, ct).ConfigureAwait(false)) return busy;
        try
        {
            if (Backend == backend) return null;
            if (HostOwnsProcesses || Terminals.Count != 0 ||
                State.Current.State is RuntimeState.Starting or RuntimeState.Running or RuntimeState.Stopping or
                    RuntimeState.Staging or RuntimeState.Recovering)
                return busy;
            if (backend == GuestBackend.Droidspaces &&
                await Task.Run(GuestBackendSelection.CheckKernel, ct).ConfigureAwait(false) is { } unsupported)
                return unsupported;
            if (!Layout.Backends.TrySelect(backend)) return busy;
            // A stopped host captures its process launcher and cannot carry tokens into another backend.
            var previous = _host;
            _host = null;
            if (previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
            _log.Note($"runtime: selected local backend {backend}");
            return null;
        }
        finally
        {
            _op.Release();
        }
    }

    public RuntimeStateMachine State { get; }

    /// <summary>
    ///     ADR-0015 decision 4: awaited when the C# host stops (and when a failed start is cleaned up), right before
    ///     <see cref="SandboxStopping" />, for the platform's companions. A failure is logged and does not block the stop.
    /// </summary>
    public Func<CancellationToken, Task>? HostStopping { get; set; }

    /// <summary>The C# host (created on the first start); exposes the in-memory launch token to native clients.</summary>
    public DshHost? Host => _host as DshHost;

    /// <summary>
    ///     稳定的启动令牌来源（ADR-0036）：宿主尚未创建或已被替换时也返回同一个实例，
    ///     使本机回环一次性票据代理可以在 <see cref="Host" /> 就绪前完成订阅。
    /// </summary>
    public IDshTokenSource HostTokenSource => _hostTokenSource;

    /// <summary>State of the C# host, or null before its first start.</summary>
    public DshHostState? HostState => _host?.State;

    /// <summary>
    ///     True while the C# host owns the sandbox / DSH processes, including <see cref="DshHostState.Failed" /> (DSH given
    ///     up,
    ///     sandbox kept).
    /// </summary>
    public bool HostOwnsProcesses => _host is { OwnsProcesses: true };

    /// <summary>Whether the running DSH was spawned with the <c>ui_*</c> layer registered (null: unknown / not hosted).</summary>
    public bool? HostUiToolsAtStart => HostOwnsProcesses ? _host!.UiToolsAtStart : null;

    /// <summary>当前正在运行的 DSH 进程是否以精简裁剪模式启动（未运行或尚未创建宿主时为 null）。</summary>
    public bool? HostTrimmedWebAtStart => HostOwnsProcesses ? _host!.TrimmedWebAtStart : null;

    /// <summary>当前已就绪的 DSH 进程是否正以精简原生模式运行（未就绪或完整 WebUI 兼容模式下为 false）。</summary>
    public bool IsTrimmedWebActive => _host is { State: DshHostState.Ready, IsTrimmedWebActive: true };

    /// <summary>当前已就绪的 DSH 进程是否已启用「完整 WebUI 与页面插件兼容模式」（ADR-0034）。</summary>
    public bool IsFullWebUiActive => _host is { State: DshHostState.Ready, IsTrimmedWebActive: false };

    /// <summary>The open terminal sessions (ADR-0041 PR-TERM-3); the terminal UI observes this one instance.</summary>
    public TerminalSessions Terminals { get; } = new();

    /// <summary>ADR-0031: the C# host's current start/stop milestone, or null when this process never created a host.</summary>
    public DshHostPhase? HostPhase => (_host as DshHost)?.Phase;

    public void Dispose()
    {
        _op.Dispose();
    }

    /// <summary>
    ///     Raised right before the sandbox is stopped (normal stop, cleanup after a failed start): the C# guest-facing Relay
    ///     (ADR-0010) stops here and the ui_* layer is removed. Handlers run synchronously and must not throw.
    /// </summary>
    public event Action? SandboxStopping;

    /// <summary>
    ///     Registers an additional asynchronous drain hook awaited alongside <see cref="HostStopping" /> before the host
    ///     stops (used by the native agent data plane to reject new calls, fail pending waits cleanly, and close its
    ///     transport without taking <see cref="_op" />). Dispose the returned handle to unregister.
    /// </summary>
    public IDisposable AddHostStoppingHook(Func<CancellationToken, Task> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        lock (_hookLock)
        {
            _hostStoppingHooks.Add(hook);
        }

        return new HookRegistration(this, hook);
    }

    private void RemoveHostStoppingHook(Func<CancellationToken, Task> hook)
    {
        lock (_hookLock)
        {
            _hostStoppingHooks.Remove(hook);
        }
    }

    /// <summary>
    ///     受控获取本机回环完整 WebUI 的系统浏览器打开地址（ADR-0034）。
    ///     仅当宿主已就绪、处于完整 WebUI 兼容模式且内存中持有有效启动令牌时返回非空 URI；严禁日志记录或持久化返回值。
    /// </summary>
    public Uri? TryGetLocalWebUiBrowserUri()
    {
        return _host?.TryBuildBrowserLaunchUri();
    }

    private void NotifySandboxStopping()
    {
        try
        {
            SandboxStopping?.Invoke();
        }
#pragma warning disable CA1031 // a failing listener must not keep the sandbox running
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.Note($"sandbox stopping listener failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task NotifyHostStoppingAsync(CancellationToken ct)
    {
        if (HostStopping is { } hook)
            try
            {
                await hook(ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            // a failing companion cleanup must not keep the runtime running
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _log.Note($"host stopping hook failed: {ex.GetType().Name}: {ex.Message}");
            }

        Func<CancellationToken, Task>[] registered;
        lock (_hookLock)
        {
            if (_hostStoppingHooks.Count == 0) return;
            registered = [.. _hostStoppingHooks];
        }

        // Drain data-plane subscribers in reverse registration order before tearing down the sandbox/host processes.
        for (var i = registered.Length - 1; i >= 0; i--)
            try
            {
                await registered[i](ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            // a failing data-plane drain must not keep the runtime running
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _log.Note($"host stopping hook failed: {ex.GetType().Name}: {ex.Message}");
            }
    }

    /// <summary>The installed runtime as read from disk.</summary>
    public Task<RuntimeFacts> ReadFactsAsync(CancellationToken ct)
    {
        return Task.Run(() => RuntimeStatusReader.Read(Layout), ct);
    }

    /// <summary>
    ///     Stages the host files every guest path expects (link shim, probe / ui_* scripts, corepack cache, dsh / pnpm
    ///     wrappers). Failures are logged and do not stop the caller; they show up as the guest command's own failure.
    /// </summary>
    private async Task<GuestAssetReport> EnsureGuestAssetsAsync(CancellationToken ct, StartupTrace? trace = null)
    {
        MigrateNamesOnce();
        var r = await GuestAssetProvisioner.EnsureAsync(Layout, _assets, ct, trace).ConfigureAwait(false);
        if (r.Written.Count > 0 || !r.Ok) _log.Note($"guest assets: {r.Describe()}");
        return r;
    }

    /// <summary>
    ///     ADR-0019: moves DSHBox-era names (<c>dshbox</c>) to <c>dshmobile</c> once per process, before the first sync or
    ///     guest-asset staging, and only while no guest process is owned. A failed step is logged and retried next process.
    /// </summary>
    private void MigrateNamesOnce()
    {
        lock (_migration)
        {
            if (_namesMigrated || HostOwnsProcesses) return;
            _namesMigrated = true;
            var r = DshboxNameMigration.Run(Layout);
            if (r.Changed || !r.Ok) _log.Note($"name migration (ADR-0019): {r.Describe()}");
        }
    }

    /// <summary>
    ///     Aligns the journal with the runtime as it is now and returns it; used at app start so the status line does not
    ///     show what the previous process saw.
    /// </summary>
    public async Task<RuntimeSnapshot> RefreshStateAsync(CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SyncAsync(ct).ConfigureAwait(false);
            return State.Current;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     Aligns the journal with the disk before deciding a transition. While the host owns processes the journal follows
    ///     the host instead (its own transitions).
    /// </summary>
    private async Task SyncAsync(CancellationToken ct)
    {
        _bodyRecovery = null;
        if (HostOwnsProcesses) return;
        MigrateNamesOnce();
        // An import interrupted by process death leaves the old body aside: settle it before the disk is read, so the
        // state is that of a whole body (the old one, or the new one once it was committed).
        _bodyRecovery = RecoverRuntimeBody();
        // Same for the DSH layer: an update killed during its health check comes back as the old layer (PR-05).
        var dshRecovery = new DshLayerInstaller(Layout, _options.HostPathExists).Recover(_dshProbeHeld);
        if (dshRecovery.Action is not ("none" or "held"))
            _log.Note
                (
                 $"dsh layer: interrupted install {dshRecovery.Action}{(dshRecovery.Message is { } dm ? ": " + dm : "")}"
                );
        var facts = await ReadFactsAsync(ct).ConfigureAwait(false);
        var actual = RuntimeStatusReader.Idle(facts, _time.GetUtcNow());
        State.Observe(actual.State, actual.Harness, actual.DshVersion, Implementation);
    }

    /// <summary>
    ///     Starts the runtime with the C# <see cref="DshHost" /> (web profile only). A start whose preconditions fail returns
    ///     their error code.
    /// </summary>
    public async Task<RuntimeStartResult> StartAsync
        (DshProfile profile, CancellationToken ct, StartupTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var queued = trace?.Mark();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (trace is not null && queued is { } mark) trace.EmitSpan("coordinator.lock_wait", mark);
            await trace.TraceAsync("coordinator.sync", () => SyncAsync(ct)).ConfigureAwait(false);
            return await StartHostAsync(profile, ct, trace).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Caller holds the operation lock and has synchronized the runtime state.</summary>
    private async Task<RuntimeStartResult> StartHostAsync
        (DshProfile profile, CancellationToken ct, StartupTrace? trace = null)
    {
        if (profile.Name != RuntimeConstants.DshWebProfile)
            return Refused($"the host starts only the '{RuntimeConstants.DshWebProfile}' profile");
        if (_host is { State: DshHostState.Ready })
        {
            _log.Note("start: host already ready");
            return new RuntimeStartResult(true, RuntimeErrorCodes.Ok, "already running", State.Current);
        }

        // Only a host that still owns processes (health loop gave up, sandbox kept). A failed START also ends in
        // Failed but owns nothing.
        if (_host is { State: DshHostState.Failed, OwnsProcesses: true } failed)
        {
            // DSH was given up with the sandbox kept: restart the whole host; nothing of it can be reused safely.
            _log.Note("start: the host failed earlier (sandbox kept); stopping it before a fresh start");
            var stopped = await StopHostAsync(failed, ct).ConfigureAwait(false);
            if (!stopped.Ok) return stopped;
        }

        if (State.Current.State is RuntimeState.Running or RuntimeState.Starting)
            return Refused($"cannot start while the runtime is {State.Current.State}");
        // An install interrupted by process death leaves a journal: finish or undo it before DSH runs on the layer.
        var recovery = new DshLayerInstaller(Layout, _options.HostPathExists).Recover(_dshProbeHeld);
        if (recovery.Action is not ("none" or "held"))
            _log.Note
                (
                 $"start: interrupted DSH layer install {recovery.Action}{(recovery.Message is { } m ? ": " + m : "")}"
                );
        if (!recovery.Ok)
            return new RuntimeStartResult
                (
                 false, DshLayerErrorCodes.InstallFailed,
                 "the DSH layer is mid-install and could not be recovered: " + recovery.Message, State.Current
                );
        // The runtime body of an interrupted import was settled by SyncAsync; if that failed, nothing runs on it.
        if (_bodyRecovery is { Ok: false } body)
            return new RuntimeStartResult
                (
                 false, LayerInstaller.ImportFailed,
                 "the runtime body is mid-import and could not be recovered: " + body.Message, State.Current
                );
        if (!trace.TraceSync
                (
                 "coordinator.journal",
                 () => State.TryTransition(RuntimeState.Starting, "start requested", HarnessState.Stopped)
                ))
            return Refused($"cannot start while {State.Current.State}");
        _host ??= CreateHost();
        if (!TryAcquireForeground())
        {
            // An Android background-start denial can arrive after the journal entered Starting.
            // Settle that transition before returning, without attempting a privileged launch.
            State.TryTransition(RuntimeState.Failed, "foreground service unavailable", HarnessState.Stopped,
                RuntimeErrorCodes.ForegroundUnavailable, ForegroundHint);
            return new RuntimeStartResult(false, RuntimeErrorCodes.ForegroundUnavailable, ForegroundHint, State.Current);
        }
        var sw = Stopwatch.StartNew();
        var guestSpan = trace?.Measure("guest_assets.total");
        GuestAssetReport guest;
        try
        {
            guest = await EnsureGuestAssetsAsync(ct, trace).ConfigureAwait(false);
        }
        catch
        {
            guestSpan?.End(StartupTrace.Failed);
            throw;
        }

        guestSpan?.End
            (
             guest.Ok ? StartupTrace.Ok : StartupTrace.Failed,
             new Dictionary<string, object?> { ["written"] = guest.Written.Count }
            );
        // 随包分发的 SDUI 契约插件与 Live 适配器在 DSH 启动前补齐：升级 APK 后第一次启动就用新文件，
        // 不需要额外的“重启 DSH”。此前只在插件详情页派生面板时安装，升级后直接打开原生面板会一直
        // 跑旧适配器（2026-12-04 真机：面板仍按旧的 accountRef 契约提交，上游一律拒绝）。
        // 失败不阻塞启动（面板会降级），但如实写进日志。
        if (_options.HostOptions?.UseWebPrimary?.Invoke() != true)
        {
            var hostPlugins = await Task.Run(EnsureSduiHostPluginsInstalled, CancellationToken.None)
                                        .ConfigureAwait(false);
            if (hostPlugins.Status == SduiDescribeInstallStatus.InstalledRestartRequired)
                _log.Note("start: refreshed the bundled SDUI host plugins before DSH started");
            else if (hostPlugins.Status == SduiDescribeInstallStatus.Failed)
                _log.Note($"start: bundled SDUI host plugins FAILED {hostPlugins.Code}: {hostPlugins.Diagnostic}");
        }
        else _log.Note("start: web primary, native SDUI installation skipped");

        _log.Note("start: DshHost");
        var r = await _host.StartAsync(ct, trace).ConfigureAwait(false);
        _log.Note(r.Ok ? $"host: ready in {sw.Elapsed.TotalSeconds:F1} s" : $"host: FAILED {r.Code}: {r.Message}");
        if (!r.Ok)
        {
            // The host already killed whatever it started; companions that follow the sandbox stop too, then nothing
            // is left for the service to keep alive.
            await NotifyHostStoppingAsync(CancellationToken.None).ConfigureAwait(false);
            NotifySandboxStopping();
            _foreground.Release();
            State.TryTransition(RuntimeState.Failed, "host start failed", HarnessState.Stopped, r.Code, r.Message);
            return new RuntimeStartResult(false, r.Code, r.Message, State.Current);
        }

        State.TryTransition(RuntimeState.Running, "host ready", HarnessState.Ready);
        return new RuntimeStartResult(true, RuntimeErrorCodes.Ok, null, State.Current);
    }

    /// <summary>
    ///     Guest <c>$PATH</c> executable names for the terminal highlighter (ADR-0046), scanned once on a background thread
    ///     the first time the terminal asks for them. An uninstalled runtime yields an empty set, which the lexer treats as
    ///     "unknown": a command is never painted red without evidence.
    /// </summary>
    public Task<IReadOnlySet<string>> GetTerminalKnownCommandsAsync()
    {
        var existing = Volatile.Read(ref _knownCommands);
        if (existing is not null) return existing;

        var created = Task.Run
            (() =>
             {
                 try
                 {
                     return GuestCommandIndex.Scan(new TerminalCommandBuilder(Layout).Rootfs);
                 }
                 catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                 {
                     return FrozenSet<string>.Empty;
                 }
             }
            );

        return Interlocked.CompareExchange(ref _knownCommands, created, null) ?? created;
    }

    /// <summary>
    ///     Opens a guest login shell: assets are ensured and the PTY is spawned inside the coordinator's single operation
    ///     lock,
    ///     so a terminal can be opened while other runtime operations complete (N-TERM3-05). The caller owns the
    ///     <see cref="TerminalOutput" /> (the renderer) and the returned session's lifetime.
    /// </summary>
    public async Task<TerminalOpenResult> OpenTerminalAsync
    (
        TerminalOutput output,
        int columns = 80,
        int rows = 24,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(output);
        if (Terminals.Count >= TerminalSessions.MaxSessions)
            return TerminalOpenResult.Fail(TerminalErrorCodes.LimitReached);

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Backend == GuestBackend.Chroot) return TerminalOpenResult.Fail("CHROOT_PTY_UNAVAILABLE");
            if (Backend == GuestBackend.Droidspaces) return TerminalOpenResult.Fail("DROIDSPACES_PTY_UNAVAILABLE");
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);

            // Host-managed rc (coloured prompt + aliases) in the writable guest cache; the read-only runtime layer is
            // untouched and the user's ~/.bashrc is sourced last by the script.
            var staged = TerminalRcAssets.Stage(Layout.GuestCacheDir);
            string? guestRcPath = null;
            if (staged.Ok)
                guestRcPath = RuntimeConstants.GuestCacheDir.TrimEnd('/') + "/" + TerminalRcAssets.FileName;
            else
                _log.Note
                    (
                     "terminal: rc stage skipped (" + staged.ErrorCode + ": " + staged.ErrorMessage +
                     "), falling back to login shell"
                    );

            var exec = new ProotGuestProcess(Layout);
            var pty = await exec.OpenPtyAsync
                          (new GuestExecutionOptions(), rows, columns, ct, guestRcPath).ConfigureAwait(false);
            var opened = Terminals.Open(pty, output, null, columns, rows);
            if (opened.Session is null) await pty.DisposeAsync().ConfigureAwait(false);

            return opened;
        }
        catch (GuestPtyException e)
        {
            _log.Note("terminal open failed: " + e.Code);
            return TerminalOpenResult.Fail(e.Code);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Closes one terminal session (idempotent; unknown ids return false).</summary>
    public Task<bool> CloseTerminalAsync(string id)
    {
        return Terminals.CloseAsync(id);
    }

    public async Task<RuntimeStartResult> StopAsync(CancellationToken ct)
    {
        // Terminals are guest shells of this runtime: they must not outlive a stop (N-TERM3-05).
        await Terminals.CloseAllAsync().ConfigureAwait(false);
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_host is { OwnsProcesses: true } host)
            {
                var result = await StopHostAsync(host, ct).ConfigureAwait(false);
                if (result.Ok && ((!_dshProbeHeld && new DshLayerInstaller(Layout).IsHeldForProbe) ||
                                  (!_bodyProbeHeld && new LayerInstaller(Layout).IsHeldForProbe)))
                {
                    await SyncAsync(CancellationToken.None).ConfigureAwait(false);
                    return result with { Snapshot = State.Current };
                }

                return result;
            }

            await SyncAsync(ct).ConfigureAwait(false);
            _foreground.Release();
            _log.Note("stop: nothing running");
            return new RuntimeStartResult(true, RuntimeErrorCodes.Ok, "already stopped", State.Current);
        }
        finally
        {
            _op.Release();
        }
    }

    private IDshHost CreateHost()
    {
        var host = _hostFactory(Layout, _log.Note, _time);
        host.StateChanged += (_, _) => OnHostStateChanged(host);
        // ADR-0036：把宿主令牌变更转给稳定的令牌视图，回环代理据此立即吊销一次性票据与代理会话。
        if (host is IDshTokenSource tokenSource) tokenSource.TokenChanged += (_, _) => _hostTokenSource.RaiseChanged();
        // ADR-0031: start/stop milestones for the UI (DshHost only; the test seam stays untouched).
        if (host is DshHost concrete)
        {
            concrete.PhaseChanged += (_, _) => HostPhaseChanged?.Invoke(this, EventArgs.Empty);
            void RefreshPortal(object? sender, EventArgs args)
            {
                if (ReferenceEquals(concrete, Host) && concrete.WebPrimary)
                    PortalChanged?.Invoke(this, EventArgs.Empty);
            }
            concrete.WebAvailabilityChanged += RefreshPortal;
            concrete.TokenChanged += RefreshPortal;
        }
        return host;
    }

    public event EventHandler? PortalChanged;

    /// <summary>Raised on an arbitrary thread when <see cref="HostPhase" /> changes.</summary>
    public event EventHandler? HostPhaseChanged;

    /// <summary>
    ///     ADR-0015 decision 3: the health loop giving up (DSH stopped, sandbox kept) is journaled as "DSH failed, sandbox
    ///     kept". Start / stop transitions are journaled by their own operations (they hold <see cref="_op" />).
    /// </summary>
    private void OnHostStateChanged(IDshHost host)
    {
        if (host.State == DshHostState.Failed && State.Current is
                { State: RuntimeState.Running, Harness: HarnessState.Ready })
        {
            _log.Note
                (
                 "host: DSH given up by the health loop (sandbox kept); start restarts the host, stop releases everything"
                );
            // Running keeps no error code in the journal: the code is in the reason.
            State.TryTransition(RuntimeState.Running, $"host: dsh unhealthy ({DshUnhealthy})", HarnessState.Failed);
        }
    }

    /// <summary>Caller holds <see cref="_op" />.</summary>
    private async Task<RuntimeStartResult> StopHostAsync(IDshHost host, CancellationToken ct)
    {
        State.TryTransition(RuntimeState.Stopping, "stop requested");
        await NotifyHostStoppingAsync(ct).ConfigureAwait(false);
        NotifySandboxStopping();
        var r = await host.StopAsync(ct).ConfigureAwait(false);
        _log.Note(r.Ok ? "host: stopped, no marker process left" : $"host: stop FAILED {r.Code}: {r.Message}");
        if (!r.Ok)
        {
            State.TryTransition(RuntimeState.Failed, "host stop incomplete", HarnessState.Stopped, r.Code, r.Message);
            _log.Note("stop incomplete: foreground service KEPT so remaining processes are not orphaned; retry stop");
            return new RuntimeStartResult(false, r.Code, r.Message, State.Current);
        }

        _foreground.Release();
        State.TryTransition(RuntimeState.Ready, "stopped", HarnessState.Stopped);
        return new RuntimeStartResult(true, RuntimeErrorCodes.Ok, null, State.Current);
    }

    /// <summary>
    ///     What the host itself sees, for diagnostics. Read-only; token-free (states, pids, HTTP status only).
    /// </summary>
    public async Task<IReadOnlyList<string>> DescribeHostAsync(CancellationToken ct)
    {
        if (_host is not { } host) return ["host: not started in this process"];
        var inv = CultureInfo.InvariantCulture;
        var snap = State.Current;
        var lines = new List<string>
        {
            $"host: {host.State} · journal {snap.State}/{snap.Harness} gen={snap.Generation}"
          + (snap.ErrorCode is { } e ? $" last error {e}" : "")
          + $" · ui_* at DSH start={(host.UiToolsAtStart is { } u ? u ? "registered" : "off" : "-")}"
          + $" · webMode={(host.TrimmedWebAtStart is { } trimmed ? trimmed ? "trimmed" : "full" : "-")}"
        };
        var health = await HttpHealthProbe.CheckAsync(ct: ct).ConfigureAwait(false);
        lines.Add($"host health: webUi={health.WebUiReady} http={health.HttpStatus?.ToString(inv) ?? "-"}");
        if (!OperatingSystem.IsWindows() && RuntimeProcessSnapshot.Observe(Environment.ProcessId) is { } p)
            lines.Add
                (
                 $"host /proc: sandbox root={p.SandboxRootPid?.ToString(inv) ?? "-"} ({p.SandboxTreeSize}) dsh root={p.DshRootPid?.ToString(inv) ?? "-"} ({p.DshTreeSize})"
                );
        return lines;
    }

    /// <summary>
    ///     Imports a runtime bundle with the <see cref="LayerInstaller" />; the installed tree is then checked against a fresh
    ///     dry-run of the same ZIP (report <c>runtime.layer-install</c>) and the result must pass the install check (the
    ///     DSH layer is no longer bundled with the APK, ADR-0027: it is imported separately or updated online).
    /// </summary>
    public async Task<RuntimeInstallResult> InstallAsync
        (RuntimePackage package, IProgress<RuntimeProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(package);
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LayerMaintenanceBlocked) return new RuntimeInstallResult(false, SwitchToPRoot, SwitchToPRootHint);
            await SyncAsync(ct).ConfigureAwait(false);
            var before = State.Current.State;
            if (HostOwnsProcesses || !State.TryTransition(RuntimeState.Staging, "import requested"))
                return new RuntimeInstallResult
                    (false, RuntimeErrorCodes.InvalidTransition, $"cannot import while {before}");
            var installed = await new LayerInstaller(Layout, _options.HostPathExists).InstallAsync
                                (package.Path, progress, ct).ConfigureAwait(false);
            _log.Note
                (
                 installed.Ok
                     ? $"install: ok in {installed.ElapsedMs} ms ({string.Join(", ", installed.Layers.Select((l, i) => $"{installed.Inspection!.Layers[i].Layer}={l.Entries.Count}"))})"
                     : $"install: FAILED {installed.Code}: {installed.Message}"
                );
            if (!installed.Ok)
            {
                State.TryTransition
                    (RuntimeState.Failed, "import failed", errorCode: installed.Code, errorMessage: installed.Message);
                return new RuntimeInstallResult
                    (false, RuntimeErrorCodes.Upstream, $"{installed.Code}: {installed.Message}", installed.Code);
            }

            var verify = await LayerExtractShadowCheck.RunAsync
                                                       (
                                                        package.Path, installed.Inspection!, Layout,
                                                        _options.HostPathExists, _time, ct
                                                       )
                                                      .ConfigureAwait(false);
            verify = verify with { Slice = LayerExtractShadowCheck.InstallSlice };
            _reports.Report(verify);
            _log.Note($"verify {verify.Slice}: {verify.Verdict} ({verify.Detail}; {verify.CSharpMs} ms)");

            // Reading the facts also heals layer sentinels (RuntimeStatusReader's install check, legacy isRuntimeInstalled).
            var facts = await ReadFactsAsync(ct).ConfigureAwait(false);
            if (verify.Verdict != ShadowVerdict.Agree || !facts.RuntimeInstalled)
            {
                var why = verify.Verdict != ShadowVerdict.Agree
                              ? $"installed tree check {verify.Verdict}"
                              : $"runtime install check: {facts.InstallReason}";
                State.TryTransition
                    (RuntimeState.Failed, "import incomplete", HarnessState.Stopped, "RUNTIME_IMPORT_UNVERIFIED", why);
                return new RuntimeInstallResult(false, "RUNTIME_IMPORT_UNVERIFIED", why);
            }

            State.TryTransition(RuntimeState.Ready, "import done", HarnessState.Stopped, dshVersion: facts.DshVersion);
            return new RuntimeInstallResult(true, RuntimeErrorCodes.Ok, null);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     ADR-0027: installs a DSH layer archive the user picked (<c>&lt;version&gt;.tar.zst</c>, the Release artifact's
    ///     shape) with <see cref="DshLayerInstaller.InstallFromFileAsync" />. The package version must match the archive name.
    ///     Replacements keep the previous layer aside until the host health check passes. The operation lock is held across
    ///     extraction, the health check, and commit or restore. Running DSH must be stopped first.
    /// </summary>
    public async Task<DshLayerResult> InstallDshFromFileAsync(string bundlePath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(bundlePath);
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LayerMaintenanceBlocked)
                return new DshLayerResult(false, SwitchToPRoot, SwitchToPRootHint, State.Current.DshVersion, false, 0);
            await SyncAsync(ct).ConfigureAwait(false);
            var installer = new DshLayerInstaller(Layout, _options.HostPathExists);
            if (HostOwnsProcesses ||
                State.Current.State is RuntimeState.Running or RuntimeState.Starting or RuntimeState.Stopping)
                return new DshLayerResult
                    (
                     false, RuntimeErrorCodes.InvalidTransition, "stop DSH before importing a DSH layer",
                     installer.InstalledVersion(), false, 0
                    );
            if (_dshProbeHeld)
                return new DshLayerResult
                    (
                     false, RuntimeErrorCodes.InvalidTransition, "a DSH layer health check is already in progress",
                     installer.InstalledVersion(), false, 0
                    );
            var fileName = Path.GetFileName(bundlePath);
            var version = DshLayerInstaller.VersionFromFileName(fileName);
            if (version is null)
                return new DshLayerResult
                    (
                     false, RuntimeErrorCodes.BadRequest,
                     $"not a DSH layer archive (expected <version>.tar.zst or <version>.tar.gz): {fileName}",
                     installer.InstalledVersion(), false, 0
                    );
            if (!File.Exists(bundlePath))
                return new DshLayerResult
                    (
                     false, DshLayerErrorCodes.BundleNotFound, $"dsh bundle not found: {bundlePath}",
                     installer.InstalledVersion(), false, 0
                    );
            // Hash the picked file here and pin the digest: the installer then refuses a source that changed between
            // verification and extraction (the integrity check of a user-provided file).
            string sha;
            try
            {
                await using var stream = File.OpenRead(bundlePath);
                sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new DshLayerResult
                    (
                     false, DshLayerErrorCodes.InstallFailed, $"cannot read the picked DSH layer: {e.Message}",
                     installer.InstalledVersion(), false, 0
                    );
            }

            var holdForProbe = installer.IsInstalled;
            var r = await installer.InstallFromFileAsync(bundlePath, sha, version, false, ct, holdForProbe, true)
                                   .ConfigureAwait(false);
            if (holdForProbe && r.Ok && r.Changed)
                r = await CheckDshReplacementAsync(installer, r).ConfigureAwait(false);
            else
                await SyncAsync(CancellationToken.None).ConfigureAwait(false);
            _log.Note
                (
                 r.Ok
                     ? $"dsh import: {(r.Changed ? $"installed {r.Version}" : $"kept {r.Version}")} (from {fileName})"
                     : $"dsh import FAILED {r.Code}: {r.Message}"
                );
            return r;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     使用 <see cref="IDshHost.ProbeHealthAsync" /> 执行在线更新或换层后的独立健康检查（N-08-05 / ADR-0029）。
    ///     不要求用户已开启 Route B 会话；若探针后仍残留子进程，则保留前台服务以便后续手动停机回滚。
    /// </summary>
    public async Task<DshHealthProbeResult> ProbeHealthAsync(CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SyncAsync(ct).ConfigureAwait(false);
            return await ProbeHostInternalAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>调用方持有 <see cref="_op" /> 锁：运行 <see cref="IDshHost.ProbeHealthAsync" /> 并维护前台保活边界。</summary>
    private async Task<DshHealthProbeResult> ProbeHostInternalAsync(CancellationToken ct)
    {
        if (_host is { OwnsProcesses: true })
            return new DshHealthProbeResult
                (false, RuntimeErrorCodes.InvalidTransition, "stop DSH before running update health probe");
        if (State.Current.State != RuntimeState.Ready)
            return new DshHealthProbeResult
                (false, RuntimeErrorCodes.InvalidTransition, $"cannot probe while runtime is {State.Current.State}");

        _host ??= CreateHost();
        if (!TryAcquireForeground())
            return new DshHealthProbeResult(false, RuntimeErrorCodes.ForegroundUnavailable, ForegroundHint);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var probe = await _host.ProbeHealthAsync(ct).ConfigureAwait(false);
            var resolvedVersion = probe.DshVersion ?? InstalledVersionsReader.Read(Layout, "0.0.0").Dsh;
            var resolved = probe with { DshVersion = resolvedVersion };
            _log.Note
                (
                 resolved.Ok
                     ? $"probe: ok (dsh={resolved.DshVersion ?? "-"})"
                     : $"probe FAILED {resolved.Code}: {resolved.Message}"
                );
            return resolved;
        }
        finally
        {
            if (_host is not { OwnsProcesses: true }) _foreground.Release();
        }
    }

    private const string ForegroundHint = "系统未允许启动前台服务。请回到应用前台后重试。";

    private bool TryAcquireForeground()
    {
        try
        {
            _foreground.Acquire();
            return true;
        }
        catch (ForegroundServiceUnavailableException)
        {
            _log.Note(RuntimeErrorCodes.ForegroundUnavailable + " " + ForegroundHint);
            return false;
        }
    }

    /// <summary>Caller holds the operation lock. A held layer is restored on the next sync if the probe is interrupted.</summary>
    private async Task<DshLayerResult> CheckDshReplacementAsync(DshLayerInstaller installer, DshLayerResult installed)
    {
        _dshProbeHeld = true;
        try
        {
            await SyncAsync(CancellationToken.None).ConfigureAwait(false);
            var probe = await ProbeHostInternalAsync(CancellationToken.None).ConfigureAwait(false);
            if (_host is { OwnsProcesses: true })
                return installed with
                {
                    Ok = false, Code = DshLayerErrorCodes.HealthFailed, Changed = false,
                    Message = $"probe stop failed: {probe.Code} {probe.Message}; stop DSH to restore the previous layer"
                };
            var problem = !probe.Ok
                              ? $"probe: {probe.Code} {probe.Message}"
                              : probe.DshVersion != installed.Version
                                  ? $"running version is {probe.DshVersion ?? "unknown"}, expected {installed.Version}"
                                  : null;
            var finished = problem is null ? installer.CommitProbed() : installer.AbortProbed();
            if (problem is not null || !finished.Ok)
                return installed with
                {
                    Ok = false, Code = finished.Ok ? DshLayerErrorCodes.HealthFailed : DshLayerErrorCodes.InstallFailed,
                    Version = installer.InstalledVersion(), Changed = false,
                    Message = finished.Ok
                                  ? $"DSH health check failed ({problem}); previous layer restored"
                                  : $"Could not finalize DSH import: {finished.Message}"
                };
            return installed with { Message = null };
        }
        finally
        {
            _dshProbeHeld = false;
            await SyncAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     MIGRATION row 18: puts the previous runtime body (<c>runtime-current/previous</c>) back with
    ///     <see cref="LayerRollback" />. Refused while any runtime process may be running; the journal goes through
    ///     <see cref="RuntimeState.Staging" /> and ends in what is then read from disk (or Failed with the rollback code).
    /// </summary>
    public async Task<RuntimeInstallResult> RollbackAsync(CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LayerMaintenanceBlocked) return new RuntimeInstallResult(false, SwitchToPRoot, SwitchToPRootHint);
            await SyncAsync(ct).ConfigureAwait(false);
            var before = State.Current.State;
            if (HostOwnsProcesses || before is RuntimeState.Running or RuntimeState.Starting or RuntimeState.Stopping)
            {
                _log.Note("rollback: refused, stop the runtime first");
                return new RuntimeInstallResult
                    (
                     false, RuntimeErrorCodes.InvalidTransition,
                     $"stop the runtime before rolling back (runtime {before})"
                    );
            }

            // An interrupted import still owns runtime-current (SyncAsync could not settle it): nothing is swapped in.
            if (_bodyRecovery is { Ok: false } body)
                return new RuntimeInstallResult
                    (
                     false, LayerInstaller.ImportFailed,
                     "the runtime body is mid-import and could not be recovered: " + body.Message,
                     LayerInstaller.ImportFailed
                    );
            if (!LayerRollback.Available(Layout))
            {
                _log.Note($"rollback: {LayerRollback.NoRollbackSlot} (no previous runtime body)");
                return new RuntimeInstallResult
                    (false, LayerRollback.NoRollbackSlot, "no previous runtime body to roll back to");
            }

            if (!State.TryTransition(RuntimeState.Staging, "rollback requested"))
                return new RuntimeInstallResult
                    (false, RuntimeErrorCodes.InvalidTransition, $"cannot roll back while {before}");
            var r = await Task.Run(() => LayerRollback.Rollback(Layout), ct).ConfigureAwait(false);
            var facts = await ReadFactsAsync(ct).ConfigureAwait(false);
            _log.Note
                (
                 r.Ok
                     ? $"rollback: restored {string.Join(", ", r.Restored)}; runtime={facts.RuntimeInstalled} ({facts.InstallReason})"
                     : $"rollback FAILED {r.Code}: {r.Message}"
                );
            if (!r.Ok)
            {
                State.TryTransition(RuntimeState.Failed, "rollback failed", errorCode: r.Code, errorMessage: r.Message);
                return new RuntimeInstallResult(false, r.Code, r.Message, r.Code);
            }

            if (!facts.RuntimeInstalled)
            {
                State.TryTransition
                    (
                     RuntimeState.Failed, "rollback incomplete", errorCode: "RUNTIME_ROLLBACK_UNVERIFIED",
                     errorMessage: facts.InstallReason
                    );
                return new RuntimeInstallResult
                    (
                     false, "RUNTIME_ROLLBACK_UNVERIFIED",
                     $"restored body fails the install check: {facts.InstallReason}"
                    );
            }

            State.TryTransition(RuntimeState.Ready, "rolled back", HarnessState.Stopped, dshVersion: facts.DshVersion);
            return new RuntimeInstallResult(true, RuntimeErrorCodes.Ok, $"restored {string.Join(", ", r.Restored)}");
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     vNext PR-05: installs a downloaded, verified DSH layer and <b>holds</b> it for the update health check (old layer
    ///     kept
    ///     aside). Refused while DSH runs (the update flow stops it first, after the user confirmed). The file is re-hashed
    ///     here,
    ///     at the last moment before it is used. Finish with <see cref="FinishDshUpdateAsync" />; a process killed in between
    ///     comes back as the old layer (the next <see cref="SyncAsync" /> undoes a hold nobody owns).
    /// </summary>
    public async Task<DshLayerResult> InstallDshUpdateAsync(VerifiedArtifact file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LayerMaintenanceBlocked)
                return new DshLayerResult(false, SwitchToPRoot, SwitchToPRootHint, State.Current.DshVersion, false, 0);
            await SyncAsync(ct).ConfigureAwait(false);
            var installer = new DshLayerInstaller(Layout, _options.HostPathExists);
            if (HostOwnsProcesses ||
                State.Current.State is RuntimeState.Running or RuntimeState.Starting or RuntimeState.Stopping)
                return new DshLayerResult
                    (
                     false, RuntimeErrorCodes.InvalidTransition, "stop DSH before the DSH layer is updated",
                     installer.InstalledVersion(), false, 0
                    );
            if (file.Artifact.Kind != ReleaseKinds.Dsh)
                return new DshLayerResult
                    (
                     false, RuntimeErrorCodes.BadRequest, $"not a DSH layer: {file.Artifact.Kind}",
                     installer.InstalledVersion(), false, 0
                    );
            if (!ArtifactStore.Matches(file.FilePath, file.Artifact, ct))
                return new DshLayerResult
                    (
                     false, DownloadErrorCodes.Sha256Mismatch, "the downloaded layer changed after verification",
                     installer.InstalledVersion(), false, 0
                    );
            var r = await installer.InstallFromFileAsync
                                    (file.FilePath, file.Artifact.Sha256, file.Artifact.Version, false, ct, true)
                                   .ConfigureAwait(false);
            _dshProbeHeld = r.Ok && r.Changed;
            _log.Note
                (
                 r.Ok
                     ? $"dsh update: {(r.Changed ? "installed " + r.Version + ", held for the health check" : "kept " + r.Version)}"
                     : $"dsh update FAILED {r.Code}: {r.Message}"
                );
            await SyncAsync(ct).ConfigureAwait(false);
            return r;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Commits (health check passed) or aborts (failed) the DSH layer held by <see cref="InstallDshUpdateAsync" />.</summary>
    public async Task<DshLayerRecovery> FinishDshUpdateAsync(bool commit, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (HostOwnsProcesses)
                return new DshLayerRecovery
                    (false, "failed", "stop DSH before the held DSH layer is committed or restored");
            var installer = new DshLayerInstaller(Layout, _options.HostPathExists);
            var r = commit ? installer.CommitProbed() : installer.AbortProbed();
            _dshProbeHeld = false; // a failed commit / abort is retried (as an undo) by the next sync
            _log.Note
                (
                 r.Ok
                     ? $"dsh update: {(commit ? "committed" : "previous layer restored")} ({installer.InstalledVersion() ?? "-"})"
                     : $"dsh update: finish FAILED: {r.Message}"
                );
            await SyncAsync(ct).ConfigureAwait(false);
            return r;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     ADR-0029: 在线安装已下载并校验的 Runtime 基础包，并以 <c>holdForProbe</c> 模式暂存旧层以便执行装后树核对与健康检查。
    ///     若装后树核对或安装检查未通过，立即在方法内回滚到旧层并返回失败；成功后由调用方通过 <see cref="FinishRuntimeUpdateAsync" /> 提交或回滚。
    /// </summary>
    public async Task<RuntimeInstallResult> InstallRuntimeUpdateAsync
    (
        VerifiedArtifact file,
        IProgress<RuntimeProgress>? progress,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(file);
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (LayerMaintenanceBlocked) return new RuntimeInstallResult(false, SwitchToPRoot, SwitchToPRootHint);
            await SyncAsync(ct).ConfigureAwait(false);
            if (HostOwnsProcesses ||
                State.Current.State is RuntimeState.Running or RuntimeState.Starting or RuntimeState.Stopping)
                return new RuntimeInstallResult
                    (false, RuntimeErrorCodes.InvalidTransition, "stop DSH before the runtime bundle is updated");
            if (file.Artifact.Kind != ReleaseKinds.Runtime)
                return new RuntimeInstallResult
                    (false, RuntimeErrorCodes.BadRequest, $"not a runtime bundle: {file.Artifact.Kind}");
            if (!ArtifactStore.Matches(file.FilePath, file.Artifact, ct))
                return new RuntimeInstallResult
                    (
                     false, DownloadErrorCodes.Sha256Mismatch,
                     "the downloaded runtime bundle changed after verification"
                    );
            var installer = new LayerInstaller(Layout, _options.HostPathExists);
            var installed = await installer.InstallAsync(file.FilePath, progress, ct, true).ConfigureAwait(false);
            if (!installed.Ok)
            {
                _log.Note($"runtime update FAILED {installed.Code}: {installed.Message}");
                await SyncAsync(CancellationToken.None).ConfigureAwait(false);
                return new RuntimeInstallResult(false, installed.Code, installed.Message, installed.Code);
            }

            _bodyProbeHeld = true;

            var verify = await LayerExtractShadowCheck.RunAsync
                                                       (
                                                        file.FilePath, installed.Inspection!, Layout,
                                                        _options.HostPathExists, _time, ct
                                                       )
                                                      .ConfigureAwait(false);
            verify = verify with { Slice = LayerExtractShadowCheck.InstallSlice };
            _reports.Report(verify);
            _log.Note($"verify {verify.Slice}: {verify.Verdict} ({verify.Detail}; {verify.CSharpMs} ms)");

            var facts = await ReadFactsAsync(ct).ConfigureAwait(false);
            if (verify.Verdict != ShadowVerdict.Agree || !facts.RuntimeInstalled)
            {
                var why = verify.Verdict != ShadowVerdict.Agree
                              ? $"installed tree check {verify.Verdict}"
                              : $"runtime install check: {facts.InstallReason}";
                var aborted = installer.AbortProbed();
                _bodyProbeHeld = false;
                _log.Note($"runtime update FAILED RUNTIME_IMPORT_UNVERIFIED: {why} (abort: {aborted.Action})");
                await SyncAsync(CancellationToken.None).ConfigureAwait(false);
                return new RuntimeInstallResult(false, "RUNTIME_IMPORT_UNVERIFIED", why);
            }

            _log.Note($"runtime update: installed {file.Artifact.Version}, held for the health check");
            await SyncAsync(CancellationToken.None).ConfigureAwait(false);
            return new RuntimeInstallResult(true, RuntimeErrorCodes.Ok, null);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>提交（健康检查通过）或回滚（健康检查未通过）由 <see cref="InstallRuntimeUpdateAsync" /> 暂存的 Runtime 基础包。</summary>
    public async Task<RuntimeBodyRecovery> FinishRuntimeUpdateAsync(bool commit, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (HostOwnsProcesses)
                return new RuntimeBodyRecovery
                    (false, "failed", "stop DSH before the held runtime body is committed or restored");
            var installer = new LayerInstaller(Layout, _options.HostPathExists);
            var r = commit ? installer.CommitProbed() : installer.AbortProbed();
            _bodyProbeHeld = false;
            _log.Note
                (
                 r.Ok
                     ? $"runtime update: {(commit ? "committed" : "previous runtime body restored")}"
                     : $"runtime update: finish FAILED: {r.Message}"
                );
            await SyncAsync(ct).ConfigureAwait(false);
            return r;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Finishes or undoes an interrupted body import (<see cref="LayerInstaller.Recover" />) and notes what it did.</summary>
    private RuntimeBodyRecovery RecoverRuntimeBody()
    {
        var r = new LayerInstaller(Layout, _options.HostPathExists).Recover(_bodyProbeHeld);
        if (r.Action is not ("none" or "held"))
            _log.Note($"runtime body: interrupted import {r.Action}{(r.Message is { } m ? ": " + m : "")}");
        return r;
    }

    /// <summary>
    ///     The fixed <see cref="GuestDiagnostics.Commands" /> through the C# PRoot launcher, each in its own PRoot
    ///     (independent
    ///     of the host).
    /// </summary>
    public async Task<IReadOnlyList<(string Key, GuestProcessResult Result)>> RunGuestDiagnosticsAsync
        (CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            var results = await new ProotGuestProcess(Layout).RunDiagnosticsAsync(ct).ConfigureAwait(false);
            _log.Note($"guest diagnostics: {results.Count} commands in {sw.ElapsedMilliseconds} ms");
            return results;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     <c>relay.selftest</c>: stages the ui_* guest scripts, then runs <see cref="UiFacadeAssets.SelfTestCommand" />
    ///     through
    ///     the C# PRoot launcher, serialized with the other runtime operations. The result is the check's own exit code and
    ///     output (last 400 lines), never inferred.
    /// </summary>
    public async Task<GuestProcessResult> RunRelaySelfTestAsync(TimeSpan timeout, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try
            {
                UiFacadeAssets.Stage(Layout.GuestCacheDir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new GuestProcessResult(false, null, "", $"{UiFacadeAssets.NotStaged}: {e.Message}");
            }

            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            var result = await new ProotGuestProcess(Layout)
                              .RunShellAsync
                                   (
                                    UiFacadeAssets.SelfTestCommand,
                                    new GuestExecutionOptions
                                        (Timeout: timeout, MaxOutputLines: UiFacadeAssets.SelfTestMaxLines), ct
                                   )
                              .ConfigureAwait(false);
            _log.Note
                (
                 $"relay selftest: exit={result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "-"} in {sw.ElapsedMilliseconds} ms"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     TASK-005 / MIGRATION row 24: probes one shipped DSH profile through the C# PRoot launcher (<see cref="DshProbe" />
    ///     ),
    ///     serialized with the other runtime operations. Independent of the host: the probe launches DSH itself in a fresh
    ///     guest.
    /// </summary>
    public async Task<DshProbeOutcome> ProbeProfileAsync(string profile, CancellationToken ct)
    {
        if (!DshProfiles.All.Contains(profile))
            return new DshProbeOutcome
                (
                 profile, null, DshProbe.UnknownProfile, $"profile must be one of {string.Join(", ", DshProfiles.All)}"
                );
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var run = await new ProotGuestProcess(Layout)
                           .RunShellAsync
                                (
                                 DshProbe.Command(profile),
                                 new GuestExecutionOptions
                                     (Timeout: DshProbe.Timeout, MaxOutputLines: DshProbe.MaxLines), ct
                                )
                           .ConfigureAwait(false);
            return DshProbe.Parse(profile, run);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     PR-06 developer acceptance: a C#-owned PTY running the guest login shell, driven by <see cref="PtyProbe" />.
    /// </summary>
    public async Task<PtyProbeReport> ProbePtyAsync(CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var exec = new ProotGuestProcess(Layout);
            var report = await PtyProbe.RunAsync
                             (
                              c => exec.OpenPtyAsync(new GuestExecutionOptions(), 24, 80, c),
                              pid => ProcessTable.Read()?.DescendantPids(pid) ?? [],
                              pid => Directory.Exists("/proc/" + pid.ToString(CultureInfo.InvariantCulture)),
                              ct
                             ).ConfigureAwait(false);
            _log.Note($"{PtyProbe.Slice}: {report.Summary}");
            return report;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     PR-07（N-07-01）：在单一操作锁内优雅重启 <c>web</c> 宿主，使插件安装/卸载/启停变更生效。
    /// </summary>
    public async Task<RuntimeStartResult> RestartWebHostAsync(CancellationToken ct, StartupTrace? trace = null)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_host is { OwnsProcesses: true } running)
            {
                _log.Note("restart: stopping running DSH host");
                var stopped = await StopHostAsync(running, ct).ConfigureAwait(false);
                if (!stopped.Ok) return stopped;
            }

            await SyncAsync(ct).ConfigureAwait(false);
            return await StartHostAsync(DshProfile.Web, ct, trace).ConfigureAwait(false);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     ADR-0038 / ADR-0047：把随包分发的 <c>sduiDescribe</c> 契约插件与
    ///     <c>dshmobileLiveSdui</c> Host-only 适配器装进 web profile（幂等）。
    ///     任一插件写入文件或补丁行后都需要重启 DSH；调用方负责提示用户重启。
    ///     任一安装失败都如实返回失败，不用另一个成功结果掩盖。
    /// </summary>
    public SduiDescribeInstallResult EnsureSduiHostPluginsInstalled()
    {
        var describe = SduiDescribePluginInstaller.EnsureInstalled(Layout);
        var adapters = SduiAdaptersPluginInstaller.EnsureInstalled(Layout);

        if (describe.Status == SduiDescribeInstallStatus.Failed)
        {
            return describe;
        }

        if (adapters.Status == SduiAdaptersInstallStatus.Failed)
        {
            return new SduiDescribeInstallResult(
                SduiDescribeInstallStatus.Failed,
                adapters.Code,
                adapters.Diagnostic);
        }

        return new SduiDescribeInstallResult(
            describe.Status == SduiDescribeInstallStatus.InstalledRestartRequired ||
            adapters.Status == SduiAdaptersInstallStatus.InstalledRestartRequired
                ? SduiDescribeInstallStatus.InstalledRestartRequired
                : SduiDescribeInstallStatus.UpToDate,
            RuntimeErrorCodes.Ok,
            null);
    }

    /// <summary>
    ///     PR-07（N-07-01）：受控读取 <c>web</c> profile 已装插件包列表（<c>dsh plugin --profile web list --json --depth 0</c>）。
    /// </summary>
    public async Task<GuestPluginListResult> ListProfilePluginsAsync(CancellationToken ct)
    {
        // A0：区分“排队等全局操作门”与“guest CLI 真正执行”的耗时；后者是详情页秒级延迟的主嫌。
        var waitClock = Stopwatch.GetTimestamp();
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var gateMs = Stopwatch.GetElapsedTime(waitClock).TotalMilliseconds;
            var execClock = Stopwatch.GetTimestamp();
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var svc = CreateGuestPluginService();
            var result = await svc.ListInstalledAsync(ct).ConfigureAwait(false);
            var execMs = Stopwatch.GetElapsedTime(execClock).TotalMilliseconds;
            _log.Note
                (
                 result.Ok
                     ? $"plugins list: {result.Packages.Count} packages (gate {gateMs:F0} ms, exec {execMs:F0} ms)"
                     : $"plugins list FAILED {result.Code} (gate {gateMs:F0} ms, exec {execMs:F0} ms)"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     PR-07（N-07-01）：受控安装插件包（白名单前置校验，非法参数零进程启动）。
    /// </summary>
    public async Task<GuestPluginChangeResult> InstallProfilePluginAsync(string packageSpec, CancellationToken ct)
    {
        var trimmed = packageSpec?.Trim(' ');
        if (!PluginCommandRules.IsValidInstallSpec(trimmed))
            return new GuestPluginChangeResult
                (
                 false, RuntimeErrorCodes.BadRequest,
                 "package spec must be a valid npm package name with optional exact version"
                );

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var svc = CreateGuestPluginService();
            var result = await svc.InstallAsync(trimmed!, ct).ConfigureAwait(false);
            _log.Note
                (
                 result.Ok
                     ? result.DeclaredBundleManifest
                           ? $"plugins add {trimmed}: ok (restart required)"
                           : $"plugins add {trimmed}: ok (no dsh.bundle manifest; dependency only)"
                     : $"plugins add {trimmed} FAILED {result.Code}"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     受控升级第三方插件到精确版本（前置白名单、核心包保护与精确 SemVer 校验，非法参数零进程启动）：
    ///     复用 <see cref="GuestPluginService.UpgradeAsync" />，成功后由上层提示需要重启 DSH 生效。
    /// </summary>
    public async Task<GuestPluginChangeResult> UpgradeProfilePluginAsync
    (
        string packageName,
        string targetVersion,
        CancellationToken ct
    )
    {
        var trimmedPackage = packageName?.Trim(' ');
        var trimmedVersion = targetVersion?.Trim(' ');
        if (!PluginCommandRules.IsValidPackageName(trimmedPackage))
            return new GuestPluginChangeResult
                (false, RuntimeErrorCodes.BadRequest, "package name must be a valid npm package name");
        if (PluginCommandRules.IsProtectedPackage
                (trimmedPackage!))
            return new GuestPluginChangeResult
                (false, RuntimeErrorCodes.BadRequest, "protected core package cannot be upgraded");
        if (!PluginCommandRules.IsValidExactVersion(trimmedVersion))
            return new GuestPluginChangeResult
                (
                 false, RuntimeErrorCodes.BadRequest,
                 "version must be an exact SemVer (no ranges, tags, paths or flags)"
                );

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var svc = CreateGuestPluginService();
            var result = await svc.UpgradeAsync(trimmedPackage!, trimmedVersion!, ct).ConfigureAwait(false);
            _log.Note
                (
                 result.Ok
                     ? result.DeclaredBundleManifest
                           ? $"plugins upgrade {trimmedPackage} -> {trimmedVersion}: ok (restart required)"
                           : $"plugins upgrade {trimmedPackage} -> {trimmedVersion}: ok (no dsh.bundle manifest; dependency only)"
                     : $"plugins upgrade {trimmedPackage} -> {trimmedVersion} FAILED {result.Code}"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     PR-07（N-07-01）：受控卸载插件包（白名单与核心包保护前置校验，非法参数零进程启动）。
    /// </summary>
    public async Task<GuestPluginChangeResult> UninstallProfilePluginAsync(string packageName, CancellationToken ct)
    {
        var trimmed = packageName?.Trim(' ');
        if (!PluginCommandRules.IsValidPackageName(trimmed) || PluginCommandRules.IsProtectedPackage(trimmed!))
            return new GuestPluginChangeResult
                (false, RuntimeErrorCodes.BadRequest, "package name is invalid or protected");

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureGuestAssetsAsync(ct).ConfigureAwait(false);
            var svc = CreateGuestPluginService();
            var result = await svc.RemoveAsync(trimmed!, ct).ConfigureAwait(false);
            _log.Note
                (
                 result.Ok
                     ? $"plugins remove {trimmed}: ok (restart required)"
                     : $"plugins remove {trimmed} FAILED {result.Code}"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     PR-07（N-07-01）：受控启停插件入口（原子写入 <c>profiles/web/cordis.patch.yml</c>）。
    /// </summary>
    public async Task<GuestPluginChangeResult> SetProfilePluginEnabledAsync
        (string entryId, string moduleName, bool enabled, CancellationToken ct)
    {
        if (!PluginCommandRules.IsValidEntryId(entryId) || PluginCommandRules.IsProtectedEntry(entryId, moduleName))
            return new GuestPluginChangeResult
                (false, RuntimeErrorCodes.BadRequest, "plugin entry is invalid or protected");

        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var svc = CreateGuestPluginService();
            var result = await svc.SetEnabledAsync(entryId, moduleName, enabled, ct).ConfigureAwait(false);
            _log.Note
                (
                 result.Ok
                     ? $"plugins toggle {entryId} -> {enabled}: ok (restart required)"
                     : $"plugins toggle {entryId} FAILED {result.Code}"
                );
            return result;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     ADR-0034：在安全路径边界内只读本地已安装包（profile 或只读 DSH 层）的元信息与详情文档，不启动 guest 进程。
    /// </summary>
    public Task<GuestLocalPackageDetail> ReadLocalPluginDetailAsync
    (
        string packageName,
        string? language = null,
        CancellationToken ct = default
    )
    {
        var svc = CreateGuestPluginService();
        return svc.ReadLocalPackageDetailAsync(packageName, language ?? string.Empty, ct);
    }

    /// <summary>
    ///     Slice 1A：在安全路径边界内只读本地已安装包的 <c>dshmobile.sdui.json</c> 扩展清单，不启动 guest 进程。
    /// </summary>
    public Task<GuestLocalSduiManifestResult> ReadLocalPluginSduiManifestAsync
    (
        string packageName,
        CancellationToken ct = default
    )
    {
        ct.ThrowIfCancellationRequested();
        var svc = CreateGuestPluginService();
        return Task.FromResult(svc.ReadLocalSduiManifest(packageName, ct));
    }

    /// <summary>
    ///     ADR-0038 输入 B：在安全路径边界内只读本地已安装包的 <c>lib/types/**/*.d.ts</c>，不启动 guest 进程。
    /// </summary>
    public Task<GuestLocalDtsResult> ReadLocalPluginDtsContractsAsync
    (
        string packageName,
        CancellationToken ct = default
    )
    {
        ct.ThrowIfCancellationRequested();
        var svc = CreateGuestPluginService();
        return Task.FromResult(svc.ReadLocalDtsContracts(packageName, ct));
    }

    private GuestPluginService CreateGuestPluginService()
    {
        return new GuestPluginService(Layout, _options.GuestShellRunner);
    }

    private RuntimeStartResult Refused(string message)
    {
        _log.Note("refused: " + message);
        return new RuntimeStartResult(false, RuntimeErrorCodes.InvalidTransition, message, State.Current);
    }

    private sealed class HookRegistration(RuntimeCoordinator owner, Func<CancellationToken, Task> hook) : IDisposable
    {
        private Func<CancellationToken, Task>? _hook = hook;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _hook, null) is { } target) owner.RemoveHostStoppingHook(target);
        }
    }

    /// <summary>
    ///     把 <see cref="_host" /> 的令牌读取与变更事件转发给代理；宿主实例按需创建一次，
    ///     因而订阅只建立一次，避免遗漏后续实例的 <see cref="IDshTokenSource.TokenChanged" />。
    /// </summary>
    private sealed class HostTokenSourceAdapter(RuntimeCoordinator owner) : IDshTokenSource
    {
        public string? Token => owner._host is IDshTokenSource source ? source.Token : null;

        public long? TokenRevision => owner._host is IDshTokenSource source ? source.TokenRevision : null;

        public event EventHandler? TokenChanged;

        /// <summary>转发宿主的令牌变更，触发代理吊销全部票据与会话。</summary>
        internal void RaiseChanged()
        {
            TokenChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
