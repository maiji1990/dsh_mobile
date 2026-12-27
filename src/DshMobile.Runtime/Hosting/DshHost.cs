#region

using DshMobile.Core.Diagnostics;
using DshMobile.Native;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Network;
using DshMobile.Runtime.Supervision;
using DshMobile.Runtime.Updates;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

#endregion

namespace DshMobile.Runtime.Hosting;

public enum DshHostState
{
    Stopped,
    Starting,
    Ready,
    Stopping,
    Failed
}

public sealed record DshHostResult(bool Ok, string Code, string? Message);

/// <summary>在线更新与换层时的独立健康探针结果（N-08-05 / ADR-0029）。</summary>
public sealed record DshHealthProbeResult(bool Ok, string Code, string? Message, string? DshVersion = null);

/// <summary>
///     Observable start/stop milestones of <see cref="DshHost" /> (ADR-0031): the UI shows the real stage instead of a
///     generic spinner, and never reports READY before <see cref="DshHostState.Ready" />.
/// </summary>
public enum DshHostPhase
{
    Idle,
    SandboxStarting,
    SandboxReady,
    DshStarting,
    DshFirstOutput,
    DshTokenAvailable,
    ProtocolConnecting,
    Initializing,
    Ready,
    Stopping,
    Failed
}

/// <summary>
///     Optional host launch and protocol-handshake configuration for Route B native transport (PR-01, ADR-0033; ADR-0034
///     扩展动态裁剪开关).
/// </summary>
public sealed record DshHostOptions
(
    bool TrimmedWeb = false,
    Func<IDshTokenSource, Action<DshHostPhase>, StartupTrace?, CancellationToken, Task<DshHostResult>>?
        ProtocolHandshakeAsync = null,
    Func<bool>? UseTrimmedWeb = null,
    GuestNetworkEnvironment? GuestNetwork = null
)
{
    /// <summary>
    ///     Resolved for every spawn, so a probe that finished just before a start is honoured without rebuilding the
    ///     host.
    /// </summary>
    public Func<GuestNetworkEnvironment?>? GuestNetworkProvider { get; init; }

    // Explicit Web primary only. Compatibility mode still uses the native handshake.
    public Func<bool>? UseWebPrimary { get; init; }
    public Func<bool>? UseWebTouch { get; init; }
    public Action<string>? TouchStatus { get; init; }
    public Action<string>? HostBridgeStatus { get; init; }
    public Func<IDshTokenSource, CancellationToken, Task<DshHostResult>>? ReadOnlyObserver { get; init; }

    /// <summary>显式启动与探测读取偏好，原地重启沿用本代已生效的配置。</summary>
    public bool ResolveTrimmedWeb()
    {
        return UseTrimmedWeb?.Invoke() ?? TrimmedWeb;
    }

    /// <summary>The guest network environment for this spawn (provider first, then the static value).</summary>
    public GuestNetworkEnvironment? ResolveGuestNetwork()
    {
        return GuestNetworkProvider?.Invoke() ?? GuestNetwork;
    }
}

/// <summary>Read-only in-memory view of the launch token for native DSH clients. The token never leaves the process.</summary>
public interface IDshTokenSource
{
    /// <summary>The current launch token, or null. Callers must not log or persist it.</summary>
    string? Token { get; }

    long? TokenRevision { get; }

    event EventHandler? TokenChanged;
}

/// <summary>
///     What <c>RuntimeCoordinator</c> needs from the C# runtime host (ADR-0015); <see cref="DshHost" /> is the only
///     production
///     implementation, the seam exists so the orchestration can be tested without PRoot.
/// </summary>
public interface IDshHost : IAsyncDisposable
{
    WebStatus Web => default;
    bool WebPrimary => false;
    bool ReportPortal(WebGeneration key, bool interactive) => false;

    DshHostState State { get; }

    /// <summary>
    ///     True while anything this host started may still be alive (ADR-0015 decision 2): every state between start and
    ///     stop, <see cref="DshHostState.Failed" /> after the health loop gave up (sandbox kept), and a stop that left marker
    ///     processes behind. False after a failed start (the host killed what it started) and after a clean stop.
    /// </summary>
    bool OwnsProcesses { get; }

    /// <summary>Whether the <c>ui_*</c> layer was registered when DSH was last spawned (null: not spawned since start).</summary>
    bool? UiToolsAtStart { get; }

    /// <summary>本次启动或最近一次拉起 DSH 进程时生效的精简裁剪模式标志（未拉起时为 null）。</summary>
    bool? TrimmedWebAtStart => null;

    /// <summary>当前运行的 DSH 进程是否处于精简裁剪模式（true：原生精简模式；false：完整 WebUI 兼容模式）。</summary>
    bool IsTrimmedWebActive => true;

    /// <summary>DSH 监听的本机回环端口。</summary>
    int Port => RuntimeConstants.DshPort;

    /// <summary>
    ///     仅当宿主处于 <see cref="DshHostState.Ready" />、非精简裁剪模式（完整 WebUI 兼容模式）、端口合法且内存中持有启动令牌时，
    ///     构造本机回环浏览器打开地址；其余状态一律返回 <c>null</c>。严禁日志记录或持久化返回值与令牌。
    /// </summary>
    Uri? TryBuildBrowserLaunchUri()
    {
        return null;
    }

    event EventHandler? StateChanged;

    /// <param name="ct">取消令牌。</param>
    /// <param name="trace">Startup timing for the observability slice (docs/STARTUP_PERF.md); null records nothing.</param>
    Task<DshHostResult> StartAsync(CancellationToken ct, StartupTrace? trace = null);

    Task<DshHostResult> StopAsync(CancellationToken ct);

    /// <summary>执行自包含的新层健康探针（启动→就绪/401 检查→停机清理）并返回观测到的 DSH 版本（N-08-05）。</summary>
    Task<DshHealthProbeResult> ProbeHealthAsync(CancellationToken ct);
}

/// <summary>
///     The C# owner of the sandbox keepalive and the DSH web PRoot processes - no DSHBox code on this path.
///     Start: preconditions (PRoot only from nativeLibraryDir, base layer, guest bash, node layer), refuse if a legacy
///     tree
///     is running, sandbox keepalive, sweep dead DSH writer locks, DSH web; READY is decided by
///     <see cref="DshHealthPolicy" /> on <see cref="HttpHealthProbe" />; the launch token is parsed from DSH's raw stdout
///     and kept in memory only; every logged line is redacted. A background loop keeps applying the policy (bounded
///     in-place restart with the FULL DSH argv - the legacy restart call site drops the guest-cache bind, this does not).
///     Stop: kill the DSH tree, then the sandbox tree (children first), and verify nothing with either marker is left.
/// </summary>
public sealed class DshHost : IDshTokenSource, IDshHost
{
    public const string Conflict = "HOST_CONFLICT";
    public const string NotInstalled = "RUNTIME_NOT_INSTALLED";
    public const string NodeMissing = "NODE_LAYER_MISSING";
    public const string Exited = "DSH_EXITED";
    public const string NotReady = "DSH_NOT_READY";
    public const string Orphans = "HOST_ORPHANS";

    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartupFastProbeInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan StartupFastProbeWindow = TimeSpan.FromSeconds(20);

    /// <summary>收到首个输出或启动令牌后的加密探测间隔与窗口。</summary>
    private static readonly TimeSpan StartupHintProbeInterval = TimeSpan.FromMilliseconds(25);

    private static readonly TimeSpan StartupHintWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SandboxReadyMaxWait = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan LoopInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan DefaultGracefulStopTimeout = TimeSpan.FromMilliseconds(1800);
    private readonly ProotCommandBuilder _builder;
    internal IDroidspacesLauncher? Container { get; init; }
    private GuestBackend Backend => Container is null ? GuestBackend.PRoot : GuestBackend.Droidspaces;
    private readonly Lock _gate = new();
    private readonly TimeSpan _gracefulStopTimeout;

    private readonly RuntimeLayout _layout;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _op = new(1, 1);
    private readonly DshHostOptions _options;
    private readonly IGuestTerminator _terminator;
    private readonly TimeProvider _time;
    private readonly DshTokenRevisionTracker _tokens = new();
    private readonly WebReadiness _web;
    private long _process;
    public bool WebPrimary { get; private set; }
    public WebStatus Web => _web.Read();
    public bool ReportPortal(WebGeneration key, bool interactive) =>
        State == DshHostState.Ready && !IsTrimmedWebActive && _web.Page(key, interactive);
    private Process? _dsh;
    private int _dshFirstOutput;
    private double _dshSpawnMark;

    /// <summary>Marker processes still alive after the last kill (a stop that left orphans keeps the host owning them).</summary>
    private int _leftAfterKill;

    private CancellationTokenSource? _loop;
    private CancellationTokenSource? _starting;
    internal Func<CancellationToken, Task<DshHealthSnapshot>> CheckHealth { get; init; } =
        ct => HttpHealthProbe.CheckAsync(ct: ct);
    private Task? _loopTask;
    private Process? _sandbox;

    /// <summary>hint 探测窗口的截止时间（毫秒时间戳）；0 表示不在窗口内。</summary>
    private long _startupHintUntilMs;

    private StartupTrace? _trace;
    private DshWindowState _window;

    public DshHost(RuntimeLayout layout, Action<string> log, TimeProvider? time = null)
        : this(layout, log, time, null, null, null)
    {
    }

    /// <param name="layout">运行时目录布局。</param>
    /// <param name="log">日志接收器。</param>
    /// <param name="time">时间源；为空使用系统时钟。</param>
    /// <param name="terminator">
    ///     SIGTERM sender for the graceful stop (ADR-0031); null uses <see cref="PosixGuestTerminator.Instance" />, which is a
    ///     no-op on Windows and on kernels that refuse the signal.
    /// </param>
    /// <param name="gracefulStopTimeout">How long to wait for the SIGTERM to take effect before SIGKILL; default 1.8 s.</param>
    public DshHost
    (
        RuntimeLayout layout,
        Action<string> log,
        TimeProvider? time,
        IGuestTerminator? terminator,
        TimeSpan? gracefulStopTimeout
    )
        : this(layout, log, time, terminator, gracefulStopTimeout, null)
    {
    }

    /// <param name="layout">运行时目录布局。</param>
    /// <param name="log">日志接收器。</param>
    /// <param name="time">时间源；为空使用系统时钟。</param>
    /// <param name="terminator">SIGTERM 发送器；为空使用 <see cref="PosixGuestTerminator.Instance" />。</param>
    /// <param name="gracefulStopTimeout">等待 SIGTERM 生效的超时；默认 1.8 秒。</param>
    /// <param name="options">Optional Route B trimmed-web / protocol-handshake configuration (PR-01, ADR-0033).</param>
    public DshHost
    (
        RuntimeLayout layout,
        Action<string> log,
        TimeProvider? time,
        IGuestTerminator? terminator,
        TimeSpan? gracefulStopTimeout,
        DshHostOptions? options
    )
    {
        ArgumentNullException.ThrowIfNull(layout);
        _layout = layout;
        _builder = new ProotCommandBuilder(layout);
        if (layout.Backends.Current == GuestBackend.Droidspaces)
            Container = new DroidspacesLauncher(layout);
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _time = time ?? TimeProvider.System;
        _web = new WebReadiness(_time, layout.NextWebProcess);
        _terminator = terminator ?? PosixGuestTerminator.Instance;
        _gracefulStopTimeout = gracefulStopTimeout ?? DefaultGracefulStopTimeout;
        _options = options ?? new DshHostOptions();
        _window = DshWindowState.Fresh(0);
    }

    /// <summary>The last observed milestone of a start or stop (ADR-0031); never READY before <see cref="State" /> is.</summary>
    public DshHostPhase Phase { get; private set; } = DshHostPhase.Idle;

    public bool IsActive => State is DshHostState.Starting or DshHostState.Ready or DshHostState.Stopping;

    public DshHostState State { get; private set; } = DshHostState.Stopped;

    /// <inheritdoc />
    public bool OwnsProcesses =>
        State is DshHostState.Starting or DshHostState.Ready or DshHostState.Stopping || _sandbox is not null || _dsh is not null ||
        Volatile.Read(ref _leftAfterKill) > 0;

    /// <inheritdoc />
    public bool? UiToolsAtStart { get; private set; }

    /// <inheritdoc />
    public bool? TrimmedWebAtStart { get; private set; }

    /// <inheritdoc />
    public bool IsTrimmedWebActive => TrimmedWebAtStart ?? _options.ResolveTrimmedWeb();

    /// <inheritdoc />
    public int Port => RuntimeConstants.DshPort;

    /// <inheritdoc />
    public Uri? TryBuildBrowserLaunchUri()
    {
        lock (_gate)
            return _web.Read().CanIssue ? TryBuildBrowserLaunchUri(State, IsTrimmedWebActive, Port, _tokens.Token) : null;
    }

    public event EventHandler? StateChanged;

    public async Task<DshHostResult> StartAsync(CancellationToken ct, StartupTrace? trace = null)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        using var starting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Volatile.Write(ref _starting, starting);
        ct = starting.Token;
        try
        {
            if (State is not (DshHostState.Stopped or DshHostState.Failed))
                return new DshHostResult(false, Conflict, $"host is {State}");
            if (trace.TraceSync("host.preconditions", Preconditions) is { } failed) return failed;
            if (trace.TraceSync("host.proc_scan", () => RuntimeProcessSnapshot.Observe(Environment.ProcessId)) is
                    { } running
             && (running.SandboxRootPid is not null || running.DshRootPid is not null))
                return new DshHostResult
                    (
                     false, Conflict,
                     $"a legacy-started PRoot tree is running (sandbox {running.SandboxRootPid?.ToString(CultureInfo.InvariantCulture) ?? "-"}, dsh {running.DshRootPid?.ToString(CultureInfo.InvariantCulture) ?? "-"}); stop it first"
                    );
            var reapSpan = trace?.Measure("host.orphan_reap");
            ReapOrphanProotLoaders();
            reapSpan?.End();
            SetState(DshHostState.Starting);
            SetPhase(DshHostPhase.SandboxStarting);

            if (await PrepareBackendAsync(trace, ct).ConfigureAwait(false) is { } failure)
            {
                await KillEverythingAsync().ConfigureAwait(false);
                SetState(DshHostState.Failed);
                SetPhase(DshHostPhase.Failed);
                return failure;
            }
            using var startupWake = new SemaphoreSlim(0, 1);
            SetPhase(DshHostPhase.DshStarting);
            WebPrimary = Container is not null || _options.UseWebPrimary?.Invoke() == true;
            _dsh = await SpawnDshAsync
                (
                 ct, trace, () =>
                 {
                     // 首个输出/令牌到达通常意味着端口即将就绪：唤醒等待并开启 25 ms 加密探测窗口。
                     MarkStartupHint();
                     SignalStartupWake(startupWake);
                 }
                ).ConfigureAwait(false);

            var ready = await WaitReadyAsync(ct, trace, startupWake).ConfigureAwait(false);
            if (!ready.Ok)
            {
                await KillEverythingAsync().ConfigureAwait(false);
                SetState(DshHostState.Failed);
                SetPhase(DshHostPhase.Failed);
                return ready;
            }

            if (!WebPrimary && _options.ProtocolHandshakeAsync is { } handshakeAsync)
            {
                // 宿主侧双保险：HTTP 可能先于 stdout 启动令牌就绪（PR-08 真机日志 83–114 ms），
                // 此时直接握手会拿到 null token。这里按 TokenChanged 事件唤醒等待，不轮询、不固定 sleep；
                // 仍受原 DshReadyTimeout 剩余预算、ct 取消与 DSH 进程提前退出（含 exit 137）约束。
                var elapsedMs = NowMs() - _window.StartedAtMs;
                var tokenBudget = RuntimeConstants.DshReadyTimeout - TimeSpan.FromMilliseconds(Math.Max(0, elapsedMs));
                var handshake = await AwaitProtocolHandshakeAsync
                                    (
                                     this,
                                     _dsh,
                                     tokenBudget,
                                     _time,
                                     (source, innerCt) =>
                                     {
                                         SetPhase(DshHostPhase.ProtocolConnecting);
                                         return handshakeAsync(source, SetPhase, trace, innerCt);
                                     },
                                     ct
                                    ).ConfigureAwait(false);
                if (!handshake.Ok)
                {
                    await KillEverythingAsync().ConfigureAwait(false);
                    SetState(DshHostState.Failed);
                    SetPhase(DshHostPhase.Failed);
                    return handshake;
                }
            }

            ct.ThrowIfCancellationRequested();
            if (_dsh.HasExited)
            {
                var exited = DshExitedDuringHandshake(_dsh.ExitCode);
                await KillEverythingAsync().ConfigureAwait(false);
                SetState(DshHostState.Failed);
                SetPhase(DshHostPhase.Failed);
                return exited;
            }
            SetState(DshHostState.Ready);
            SetPhase(DshHostPhase.Ready);
            _loop = new CancellationTokenSource();
            var loopToken = _loop.Token;
            _loopTask = Task.Run(() => HealthLoopAsync(loopToken));
            return ready;
        }
        catch (OperationCanceledException)
        {
            var remaining = await KillEverythingAsync().ConfigureAwait(false);
            UiToolsAtStart = null;
            SetState(remaining == 0 ? DshHostState.Stopped : DshHostState.Failed);
            SetPhase(remaining == 0 ? DshHostPhase.Idle : DshHostPhase.Failed);
            throw;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            await KillEverythingAsync().ConfigureAwait(false);
            SetState(DshHostState.Failed);
            SetPhase(DshHostPhase.Failed);
            return LaunchFailure(e);
        }
        finally
        {
            Volatile.Write(ref _starting, null);
            _op.Release();
        }
    }

    public async Task<DshHostResult> StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (Volatile.Read(ref _starting) is { } pending) await pending.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { /* Startup already completed. */ }
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State == DshHostState.Stopped && Volatile.Read(ref _leftAfterKill) == 0)
                return new DshHostResult(true, "OK", "not running");
            SetState(DshHostState.Stopping);
            SetPhase(DshHostPhase.Stopping);
            await StopDshGracefullyAsync().ConfigureAwait(false);
            var left = await KillEverythingAsync().ConfigureAwait(false);
            ReapOrphanProotLoaders();
            UiToolsAtStart = null;
            TrimmedWebAtStart = null;
            SetState(DshHostState.Stopped);
            SetPhase(DshHostPhase.Idle);
            return left == 0
                       ? new DshHostResult(true, "OK", null)
                       : new DshHostResult
                           (false, Orphans, $"{left} process(es) with a runtime marker still alive after stop");
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    ///     在线更新与换层独立健康探针（N-08-05 / ADR-0029）：
    ///     启动沙箱与 <c>dsh web</c> 并等待 HTTP 健康检查（端口 + 401/就绪）通过，读取磁盘 DSH 版本后在 <c>finally</c> 中安全停机清理；
    ///     不建立 Route B 长连接、不改写业务状态。
    /// </summary>
    public async Task<DshHealthProbeResult> ProbeHealthAsync(CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State is not (DshHostState.Stopped or DshHostState.Failed))
                return new DshHealthProbeResult(false, Conflict, $"host is {State}");
            if (Preconditions() is { } failed) return new DshHealthProbeResult(false, failed.Code, failed.Message);
            if (RuntimeProcessSnapshot.Observe(Environment.ProcessId) is { } running
             && (running.SandboxRootPid is not null || running.DshRootPid is not null))
                return new DshHealthProbeResult
                    (
                     false, Conflict,
                     $"a legacy-started PRoot tree is running (sandbox {running.SandboxRootPid?.ToString(CultureInfo.InvariantCulture) ?? "-"}, dsh {running.DshRootPid?.ToString(CultureInfo.InvariantCulture) ?? "-"}); stop it first"
                    );
            ReapOrphanProotLoaders();
            SetState(DshHostState.Starting);
            SetPhase(DshHostPhase.SandboxStarting);

            DshHostResult probeOutcome;
            int left;
            try
            {
                if (await PrepareBackendAsync(null, ct).ConfigureAwait(false) is { } failure)
                    probeOutcome = failure;
                else
                {
                    using var startupWake = new SemaphoreSlim(0, 1);
                    SetPhase(DshHostPhase.DshStarting);
                    WebPrimary = Container is not null;
                    _dsh = await SpawnDshAsync(ct, null, () => SignalStartupWake(startupWake)).ConfigureAwait(false);
                    probeOutcome = await WaitReadyAsync(ct, null, startupWake).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
            {
                probeOutcome = LaunchFailure(e);
            }
            finally
            {
                // Cancellation must also tear down the temporary host before releasing _op.
                SetState(DshHostState.Stopping);
                SetPhase(DshHostPhase.Stopping);
                try
                {
                    await StopDshGracefullyAsync().ConfigureAwait(false);
                }
                finally
                {
                    left = await KillEverythingAsync().ConfigureAwait(false);
                    ReapOrphanProotLoaders();
                    UiToolsAtStart = null;
                    SetState(left == 0 ? DshHostState.Stopped : DshHostState.Failed);
                    SetPhase(left == 0 ? DshHostPhase.Idle : DshHostPhase.Failed);
                }
            }
            var detectedVersion = probeOutcome.Ok
                                      ? InstalledVersionsReader.Read(_layout, "0.0.0").Dsh
                                      : null;

            if (!probeOutcome.Ok)
                return new DshHealthProbeResult(false, probeOutcome.Code, probeOutcome.Message, detectedVersion);
            if (left > 0)
                return new DshHealthProbeResult
                    (
                     false, Orphans, $"{left} process(es) with a runtime marker still alive after probe stop",
                     detectedVersion
                    );
            return new DshHealthProbeResult(true, "OK", "ready", detectedVersion);
        }
        finally
        {
            _op.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsActive) await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _op.Dispose();
    }

    public string? Token
    {
        get
        {
            lock (_gate)
            {
                return _tokens.Token;
            }
        }
    }

    public long? TokenRevision
    {
        get
        {
            lock (_gate)
            {
                return _tokens.Revision;
            }
        }
    }

    public event EventHandler? TokenChanged;

    /// <summary>Raised on an arbitrary thread when <see cref="Phase" /> changes.</summary>
    public event EventHandler? PhaseChanged;
    public event EventHandler? WebAvailabilityChanged;

    /// <summary>
    ///     本机完整 WebUI 浏览器打开地址的安全门禁（ADR-0034）：
    ///     仅在宿主就绪、非精简裁剪模式、端口有效且启动令牌非空时返回 <c>http://127.0.0.1:&lt;port&gt;/?token=...</c>；
    ///     绝不将返回值或令牌写入日志、异常消息或持久化状态。
    /// </summary>
    internal static Uri? TryBuildBrowserLaunchUri
        (DshHostState state, bool isTrimmedWebActive, int port, string? launchToken)
    {
        if (state != DshHostState.Ready || isTrimmedWebActive || port is <= 0 or > 65535 || string.IsNullOrWhiteSpace
                (launchToken))
            return null;
        var escapedToken = Uri.EscapeDataString(launchToken);
        var rawUri = FormattableString.Invariant($"http://{RuntimeConstants.DshHost}:{port}/?token={escapedToken}");
        return Uri.TryCreate(rawUri, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttp &&
               string.Equals(uri.Host, RuntimeConstants.DshHost, StringComparison.Ordinal) &&
               uri.Port == port
                   ? uri
                   : null;
    }

    // ------------------------------------------------------------------------------------------------

    private DshHostResult LaunchFailure(Exception e)
    {
        if (Container is null) return new(false, ProotGuestProcess.SpawnFailed, e.Message);
        var code = DroidspacesGuest.Error(e);
        return new(false, code, code);
    }

    private async Task<DshHostResult?> PrepareBackendAsync(StartupTrace? trace, CancellationToken ct)
    {
        // A running Droidspaces container provides its own lifetime. Never start a PRoot
        // keepalive or sweep locks by a PID from the container's separate PID namespace.
        if (Container is not null)
        {
            var failure = await DroidspacesGuest.CheckAsync(_layout, Container, ct).ConfigureAwait(false);
            if (failure is not null) return new(false, failure, failure);
            SetPhase(DshHostPhase.SandboxReady);
            return null;
        }

        var sandboxReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sandboxSpawn = trace?.Measure("sandbox.spawn");
        try
        {
            _sandbox = await SpawnAsync
                (
                 ct, _builder.SandboxCommand(),
                 _builder.Environment("sandbox"),
                 "sandbox",
                 line =>
                 {
                     if (line.Contains
                             (RuntimeConstants.SandboxKeepaliveMarker, StringComparison.Ordinal))
                         sandboxReady.TrySetResult(true);
                 }
                ).ConfigureAwait(false);
        }
        catch
        {
            sandboxSpawn?.End(StartupTrace.Failed);
            throw;
        }

        sandboxSpawn?.End(details: new Dictionary<string, object?> { ["pid"] = _sandbox.Id });
        // 沙箱启动后立刻并行清理陈旧 DSH 与 writer lock；DSH 仍必须等沙箱就绪且清理完成后才 spawn。
        var cleanupTask = CleanupStaleDshAsync
            (
             () => KillTreesByMarker(RuntimeConstants.DshStartScript),
             _layout.UserDataDir
            );
        try
        {
            await trace.TraceAsync
                (
                 "sandbox.fixed_delay",
                 () => WaitSandboxReadyAsync(_sandbox, sandboxReady.Task, SandboxReadyMaxWait, ct)
                ).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The sweep must not continue into the next generation.
            await ((Task)cleanupTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        SetPhase(DshHostPhase.SandboxReady);
        if (_sandbox.HasExited)
        {
            // 失败路径也要观察并行清理结果，避免未观察异常破坏清理语义。
            await cleanupTask.ConfigureAwait(false);
            var code = _sandbox.ExitCode;
            if (code == 137)
                return new DshHostResult
                    (
                     false, RuntimeErrorCodes.PhantomProcessLimit,
                     "sandbox PRoot exited with 137 (SIGKILL / possible Android 32 phantom process limit)"
                    );
            return new DshHostResult(false, Exited, $"sandbox PRoot exited immediately (exit {code})");
        }

        var cleanup = trace?.Measure("host.cleanup_processes");
        var sweepSpan = trace?.Measure("host.lock_sweep");
        var sweep = await cleanupTask.ConfigureAwait(false);
        cleanup?.End();
        sweepSpan?.End
            (
             details: new Dictionary<string, object?>
                 { ["scanned"] = sweep.Scanned, ["removed"] = sweep.Removed.Count }
            );
        if (sweep.Removed.Count > 0)
            _log($"host: removed {sweep.Removed.Count}/{sweep.Scanned} stale DSH writer lock(s)");
        return null;
    }

    private DshHostResult? Preconditions()
    {
        if (Container is not null)
        {
            if (!File.Exists(Path.Combine(_layout.LayerDir("node"), "bin", "node")))
                return new(false, NodeMissing, "node layer not installed");
            return null;
        }
        var proot = _builder.ProotBinary;
        if (!new NativeExecutablePolicy(_layout.NativeLibraryDir).IsExecutableLocation(proot) || !File.Exists(proot))
            return new DshHostResult
                (false, NativeErrorCodes.ExecutableNotAllowed, $"PRoot must come from nativeLibraryDir: {proot}");
        if (!Directory.Exists(_layout.LayerDir("base")) || !File.Exists
                (Path.Combine(_layout.LayerDir("base"), "usr", "bin", "bash")))
            return new DshHostResult(false, NotInstalled, "base layer / guest bash missing: import a runtime bundle");
        if (!File.Exists(Path.Combine(_layout.LayerDir("node"), "bin", "node")))
            return new DshHostResult(false, NodeMissing, "node layer not installed");
        return null;
    }

    /// <summary>计算启动等待阶段的健康探针轮询间隔：前 20 秒内高频探测以缩短就绪感知延迟，之后回退到 1 秒。</summary>
    internal static TimeSpan StartupProbeInterval(long elapsedMs)
    {
        return elapsedMs < (long)StartupFastProbeWindow.TotalMilliseconds ? StartupFastProbeInterval : ProbeInterval;
    }

    /// <summary>
    ///     在 hint 窗口内（收到首个输出或启动令牌后 2 秒）使用 25 ms 间隔，窗口外保持 150 ms / 1 s 原语义。
    ///     仅影响两次探测之间的等待，不改变 DshHealthPolicy、就绪超时与取消语义。
    /// </summary>
    internal static TimeSpan StartupProbeInterval(long elapsedMs, long nowMs, long hintUntilMs)
    {
        return nowMs < hintUntilMs ? StartupHintProbeInterval : StartupProbeInterval(elapsedMs);
    }

    /// <summary>
    ///     在后台线程串行执行“清理陈旧 DSH 进程树 → 扫描 writer lock”，把这两步与沙箱就绪等待并行；
    ///     调用方必须在 spawn DSH 前 await 该任务，异常照常向上传播以触发失败清理。
    /// </summary>
    internal static Task<DshWriterLockSweeper.Result> CleanupStaleDshAsync(Action killStaleDsh, string workspaceDir)
    {
        ArgumentNullException.ThrowIfNull(killStaleDsh);
        return Task.Run
            (() =>
             {
                 killStaleDsh();
                 return DshWriterLockSweeper.SweepOnThisDevice(workspaceDir);
             }
            );
    }

    /// <summary>记录 hint 窗口截止时间，供后续探测缩短间隔；只影响等待节奏，不决定 READY。</summary>
    private void MarkStartupHint()
    {
        Volatile.Write(ref _startupHintUntilMs, NowMs() + (long)StartupHintWindow.TotalMilliseconds);
    }

    /// <summary>等待沙箱保活进程输出就绪标记或提前退出，最长不超过 <paramref name="maxWait" />。</summary>
    internal static async Task WaitSandboxReadyAsync
        (Process sandbox, Task<bool> markerSeen, TimeSpan maxWait, CancellationToken ct)
    {
        if (sandbox.HasExited || markerSeen.IsCompleted) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delayTask = Task.Delay(maxWait, linked.Token);
        var exitTask = sandbox.WaitForExitAsync(linked.Token);
        await Task.WhenAny(markerSeen, exitTask, delayTask).ConfigureAwait(false);
        await linked.CancelAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private static void SignalStartupWake(SemaphoreSlim wake)
    {
        try
        {
            if (wake.CurrentCount == 0) wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    private Task<Process> SpawnDshInPlaceRestartAsync(CancellationToken ct)
    {
        _window = DshWindowState.Fresh(NowMs());
        UiToolsAtStart = UiToolsRegistration.IsRegistered(_layout.UserDataDir);
        var argv = BuildDshArgv(_builder, _options, true, out var effectiveTrimmedWeb, TrimmedWebAtStart, WebPrimary, Backend);
        TrimmedWebAtStart = effectiveTrimmedWeb;
        var env = _builder.DshEnvironment(_options.ResolveGuestNetwork(), WebPrimary);
        return SpawnDshProcessAsync(argv, env, null, null, ct);
    }

    private Task<Process> SpawnDshAsync(CancellationToken ct, StartupTrace? trace = null, Action? onHintReady = null)
    {
        _window = DshWindowState.Fresh(NowMs());
        // DSH reads its --patch layers once at start: this is what "loaded by DSH" means for the ui_* tools.
        UiToolsAtStart = UiToolsRegistration.IsRegistered(_layout.UserDataDir);
        var commandEnv = trace?.Measure("dsh.command_env");
        var argv = BuildDshArgv(_builder, _options, false, out var effectiveTrimmedWeb, webPrimary: WebPrimary, backend: Backend);
        if (WebPrimary && effectiveTrimmedWeb)
            throw new InvalidOperationException("WEB_PROFILE_CONFLICT");
        TrimmedWebAtStart = effectiveTrimmedWeb;
        var env = _builder.DshEnvironment(_options.ResolveGuestNetwork(), WebPrimary);
        commandEnv?.End();
        return SpawnDshProcessAsync(argv, env, trace, onHintReady, ct);
    }

    /// <summary>
    ///     统一的 DSH argv 构建入口：首次启动与健康循环的原地重启都必须使用同一个
    ///     <see cref="DshHostOptions.ResolveTrimmedWeb" /> 结果，避免只裁剪首启、重启后又把浏览器前端插件加载回来。
    ///     内部静态方法便于单测直接锁定两条路径，无需真的拉起 PRoot/DSH 进程。
    /// </summary>
    internal static IReadOnlyList<string> BuildDshArgv
        (ProotCommandBuilder builder, DshHostOptions options, bool inPlaceRestart)
    {
        return BuildDshArgv(builder, options, inPlaceRestart, out _);
    }

    /// <summary>统一的 DSH argv 构建入口，同时返回本次实际生效的精简裁剪模式状态。</summary>
    internal static IReadOnlyList<string> BuildDshArgv
    (
        ProotCommandBuilder builder,
        DshHostOptions options,
        bool inPlaceRestart,
        out bool effectiveTrimmedWeb,
        bool? runningTrimmedWeb = null,
        bool webPrimary = false,
        GuestBackend backend = GuestBackend.PRoot
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        // A health restart belongs to the current generation. Only an explicit start or probe
        // may pick up a newly confirmed preference. Network and relay overlays remain dynamic.
        effectiveTrimmedWeb = inPlaceRestart && runningTrimmedWeb.HasValue
            ? runningTrimmedWeb.Value : backend == GuestBackend.PRoot && options.ResolveTrimmedWeb();
        var argv = builder.DshCommand(inPlaceRestart: inPlaceRestart, effectiveTrimmedWeb, webPrimary,
            webPrimary && options.UseWebTouch?.Invoke() == true, options.TouchStatus,
            hostBridgeStatus: options.HostBridgeStatus, backend: backend);
        effectiveTrimmedWeb = argv.Contains(GuestAssetProvisioner.GuestWebTrimPatch);
        if (inPlaceRestart && runningTrimmedWeb == true && !effectiveTrimmedWeb)
            throw new InvalidOperationException("Web trim patch missing during restart");
        return argv;
    }

    private async Task<Process> SpawnDshProcessAsync
        (IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> env, StartupTrace? trace, Action? onHintReady,
            CancellationToken ct)
    {
        long processId;
        lock (_gate) processId = _process = _web.Begin();
        var spawn = trace?.Measure("dsh.spawn");
        _trace = trace;
        _dshSpawnMark = trace?.Mark() ?? 0d;
        Volatile.Write(ref _dshFirstOutput, 0);
        Process process;
        try
        {
            process = await SpawnAsync
                (
                 ct, argv, env, "dsh", line =>
                 {
                     var token = Container is null ? DshLaunchToken.TryParse(line) : DshLaunchToken.TryParseLocal(line);
                     if (token is null) return;
                     if (_trace is { Enabled: true } t) t.EmitElapsed("dsh.token_available", t.Mark() - _dshSpawnMark);
                     bool changed;
                     lock (_gate)
                     {
                         if (_process != processId) return;
                         changed = _tokens.Update(token);
                         if (changed) _web.Rotate(processId);
                     }

                     if (State == DshHostState.Starting) SetPhase(DshHostPhase.DshTokenAvailable);
                     MarkStartupHint();
                     if (changed)
                     {
                         _log("host: dsh web launch token refreshed");
                         TokenChanged?.Invoke(this, EventArgs.Empty);
                     }

                     // 解析到启动令牌时服务端通常已接近监听，立即唤醒健康探针避免白等轮询间隔。
                     onHintReady?.Invoke();
                 }, onHintReady, processId
                ).ConfigureAwait(false);
        }
        catch
        {
            spawn?.End(StartupTrace.Failed);
            throw;
        }

        spawn?.End(details: new Dictionary<string, object?> { ["pid"] = process.Id });
        return process;
    }

    private async Task<DshHostResult> WaitReadyAsync
        (CancellationToken ct, StartupTrace? trace = null, SemaphoreSlim? startupWake = null)
    {
        var last = NowMs();
        var probes = 0;
        var sawPort = false;
        var sawResponse = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var health = await CheckHealth(ct).ConfigureAwait(false);
            probes++;
            if (trace is { Enabled: true })
            {
                if (!sawPort && health.PortOpen)
                {
                    sawPort = true;
                    trace.EmitSpan
                        (
                         "http.first_port_open", _dshSpawnMark,
                         details: new Dictionary<string, object?> { ["attempt"] = probes }
                        );
                }

                if (!sawResponse && health.HttpStatus is { } firstStatus)
                {
                    sawResponse = true;
                    trace.EmitSpan
                        (
                         "http.first_response", _dshSpawnMark,
                         details: new Dictionary<string, object?> { ["status"] = firstStatus, ["attempt"] = probes }
                        );
                }
            }

            var now = NowMs();
            var alive = _dsh is { HasExited: false };
            _web.Health(_process, alive, health.HttpStatus);
            var d = DshHealthPolicy.Decide
                (
                 _window, new DshHealthProbe(now, health.WebUiReady && (Container is null || (alive && _web.Read().CanIssue)),
                     alive, true, now - last),
                 (long)RuntimeConstants.DshReadyTimeout.TotalMilliseconds,
                 (long)RuntimeConstants.DshUnresponsiveGrace.TotalMilliseconds, RuntimeConstants.MaxAutoRestartAttempts
                );
            _window = d.Next;
            last = now;
            switch (d.Action)
            {
                case DshHealthAction.Ready:
                    trace?.EmitSpan
                        ("host.ready", _dshSpawnMark, details: new Dictionary<string, object?> { ["probes"] = probes });
                    _log($"host: dsh ready (HTTP {health.HttpStatus}) in {now - _window.StartedAtMs} ms");
                    return new DshHostResult(true, "OK", null);
                case DshHealthAction.InitialTimeout:
                    trace?.EmitSpan
                        (
                         "host.ready", _dshSpawnMark, StartupTrace.Failed,
                         new Dictionary<string, object?> { ["probes"] = probes, ["code"] = NotReady }
                        );
                    return new DshHostResult
                        (false, NotReady, $"DSH not ready within {RuntimeConstants.DshReadyTimeout.TotalSeconds:F0} s");
                case DshHealthAction.Restart or DshHealthAction.Exhausted when !alive:
                    var exitCode = _dsh?.ExitCode;
                    if (exitCode == 137)
                    {
                        trace?.EmitSpan
                            (
                             "host.ready", _dshSpawnMark, StartupTrace.Failed,
                             new Dictionary<string, object?>
                                 { ["probes"] = probes, ["code"] = RuntimeErrorCodes.PhantomProcessLimit }
                            );
                        return new DshHostResult
                            (
                             false, RuntimeErrorCodes.PhantomProcessLimit,
                             "DSH exited during start with 137 (SIGKILL / possible Android 32 phantom process limit)"
                            );
                    }

                    trace?.EmitSpan
                        (
                         "host.ready", _dshSpawnMark, StartupTrace.Failed,
                         new Dictionary<string, object?> { ["probes"] = probes, ["code"] = Exited }
                        );
                    return new DshHostResult(false, Exited, $"DSH exited during start (exit {exitCode})");
            }

            var interval = StartupProbeInterval(now - _window.StartedAtMs, now, Volatile.Read(ref _startupHintUntilMs));
            if (startupWake is not null)
                await startupWake.WaitAsync(interval, ct).ConfigureAwait(false);
            else
                await Task.Delay(interval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     宿主侧握手闸门：在 HTTP 已就绪、但 stdout 尚未打印启动令牌时，先通过 <see cref="IDshTokenSource.TokenChanged" />
    ///     事件驱动等待非空 token，再调用协议握手。零轮询、零固定 sleep；进程提前退出、ct 取消或预算耗尽都会返回失败，
    ///     绝不伪造成功。令牌在订阅事件之前就已可用时直接放行，避免丢失唤醒。
    /// </summary>
    internal static async Task<DshHostResult> AwaitProtocolHandshakeAsync
    (
        IDshTokenSource tokenSource,
        Process? dsh,
        TimeSpan budget,
        TimeProvider time,
        Func<IDshTokenSource, CancellationToken, Task<DshHostResult>> handshakeAsync,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(tokenSource);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(handshakeAsync);

        var startedAt = time.GetTimestamp();
        var frequency = time.TimestampFrequency;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (dsh is { HasExited: true }) return DshExitedDuringHandshake(dsh.ExitCode);
            if (tokenSource.Token is { Length: > 0 } credential)
            {
                var revision = tokenSource.TokenRevision;
                var result = await handshakeAsync(tokenSource, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (dsh is { HasExited: true }) return DshExitedDuringHandshake(dsh.ExitCode);
                return revision == tokenSource.TokenRevision && credential == tokenSource.Token
                    ? result : new DshHostResult(false, NotReady, "Credential changed during handshake");
            }

            var elapsed = TimeSpan.FromSeconds((time.GetTimestamp() - startedAt) / (double)frequency);
            var remaining = budget - elapsed;
            if (remaining <= TimeSpan.Zero)
                return new DshHostResult
                    (
                     false,
                     NotReady,
                     $"DSH HTTP is ready but no launch token appeared within {budget.TotalSeconds:F0} s"
                    );

            // 先订阅、再复查 Token：关闭“检查为空 → 事件在订阅前触发 → 漏掉唤醒”的竞态窗口。
            var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler handler = (_, _) => wake.TrySetResult();
            tokenSource.TokenChanged += handler;
            // 每轮独立的取消源：唤醒/失败时取消残余 Task.Delay 计时器，并撤掉 WaitForExitAsync 的 Exited 订阅，
            // 避免令牌多次刷新后计时器与退出订阅累积。
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                if (tokenSource.Token is { Length: > 0 })
                    // 令牌恰好在“上面检查为空”与“订阅事件”之间就绪。
                    continue;

                var exitTask = dsh?.WaitForExitAsync(waitCts.Token);
                var timeoutTask = Task.Delay(remaining, time, waitCts.Token);
                var completed = exitTask is null
                                    ? await Task.WhenAny(wake.Task, timeoutTask).ConfigureAwait(false)
                                    : await Task.WhenAny(wake.Task, exitTask, timeoutTask).ConfigureAwait(false);
                if (ReferenceEquals(completed, wake.Task)) continue;
                if (exitTask is not null && ReferenceEquals(completed, exitTask))
                {
                    // ct 取消会同时取消 WaitForExitAsync 与 Task.Delay，WhenAny 可能先返回已取消的退出任务；
                    // 此时进程并未退出，不能读取 ExitCode，必须先按取消语义处理。
                    ct.ThrowIfCancellationRequested();
                    // 退出前可能已解析到最后一行 token，优先按成功处理。
                    if (tokenSource.Token is { Length: > 0 })
                        return await handshakeAsync(tokenSource, ct).ConfigureAwait(false);
                    if (dsh!.HasExited) return DshExitedDuringHandshake(dsh.ExitCode);
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                if (tokenSource.Token is { Length: > 0 })
                    // 预算到期与令牌就绪可能同时发生，仍以令牌为准，避免误报 NotReady。
                    continue;
                return new DshHostResult
                    (
                     false,
                     NotReady,
                     $"DSH HTTP is ready but no launch token appeared within {budget.TotalSeconds:F0} s"
                    );
            }
            finally
            {
                tokenSource.TokenChanged -= handler;
                waitCts.Cancel();
            }
        }
    }

    private static DshHostResult DshExitedDuringHandshake(int exitCode)
    {
        return exitCode == 137
                   ? new DshHostResult
                       (
                        false, RuntimeErrorCodes.PhantomProcessLimit,
                        "DSH exited before the protocol handshake with 137 (SIGKILL / possible Android 32 phantom process limit)"
                       )
                   : new DshHostResult(false, Exited, $"DSH exited before the protocol handshake (exit {exitCode})");
    }

    private async Task HealthLoopAsync(CancellationToken ct)
    {
        var last = NowMs();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(LoopInterval, ct).ConfigureAwait(false);
                var health = await CheckHealth(ct).ConfigureAwait(false);
                var now = NowMs();
                var alive = _dsh is { HasExited: false };
                var wasEligible = WebPrimary && _web.Read().CanIssue;
                _web.Health(_process, alive, health.HttpStatus);
                if (WebPrimary && wasEligible != _web.Read().CanIssue)
                    WebAvailabilityChanged?.Invoke(this, EventArgs.Empty);
                if (WebPrimary && _options.ReadOnlyObserver is { } observer)
                    _ = _web.ObserveAsync(inner => observer(this, inner), ct);
                var d = DshHealthPolicy.Decide
                    (
                     _window, new DshHealthProbe(now, health.WebUiReady && (Container is null || (alive && _web.Read().CanIssue)),
                         alive, true, now - last),
                     (long)RuntimeConstants.DshReadyTimeout.TotalMilliseconds,
                     (long)RuntimeConstants.DshUnresponsiveGrace.TotalMilliseconds,
                     RuntimeConstants.MaxAutoRestartAttempts
                    );
                _window = d.Next;
                last = now;
                if (d.Action == DshHealthAction.Restart)
                {
                    _log
                        (
                         $"host: dsh unhealthy (alive={alive}), restart {d.Next.RestartAttempts}/{RuntimeConstants.MaxAutoRestartAttempts}"
                        );
                    if (Container is not null && _dsh is { } previous)
                    {
                        DroidspacesLauncher.Stop(previous);
                        if (!previous.HasExited)
                        {
                            ReleaseWebGeneration();
                            SetState(DshHostState.Failed);
                            SetPhase(DshHostPhase.Failed);
                            return;
                        }
                        previous.Dispose();
                        _dsh = null;
                    }
                    else KillProcessTree(_dsh);
                    ReleaseWebGeneration();
                    KillTreesByMarker(RuntimeConstants.DshStartScript);
                    var keep = _window;
                    try
                    {
                        _dsh = await SpawnDshInPlaceRestartAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or Win32Exception)
                    {
                        _log($"host: in-place restart failed ({LaunchFailure(ex).Code})");
                        SetState(DshHostState.Failed);
                        SetPhase(DshHostPhase.Failed);
                        return;
                    }
                    _window = keep; // the policy already re-armed the window for the new instance
                }
                else if (d.Action is DshHealthAction.Exhausted or DshHealthAction.InitialTimeout)
                {
                    if (_dsh is { HasExited: true, ExitCode: 137 })
                        _log
                            (
                             $"host: dsh exited 137 ({RuntimeErrorCodes.PhantomProcessLimit}); stopping sandbox-kept failure state"
                            );
                    else
                        _log($"host: dsh {d.Action}; stopping DSH (sandbox kept)");
                    if (Container is not null && _dsh is { } exhausted) DroidspacesLauncher.Stop(exhausted);
                    else KillProcessTree(_dsh);
                    ReleaseWebGeneration();
                    KillTreesByMarker(RuntimeConstants.DshStartScript);
                    SetState(DshHostState.Failed);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    ///     ADR-0031：在 <see cref="KillEverythingAsync" /> 升级到 SIGKILL 之前，给 DSH 最多 <see cref="_gracefulStopTimeout" />
    ///     的 SIGTERM 退出时间。目标优先选择 <c>_dsh.Id</c>（外层 <c>libproot.so</c>）下属的 Node tracee，
    ///     而不是外层 PRoot 加载器本身；这样 Node 才能执行 compile cache 落盘与 writer lock 清理。
    ///     /proc 不可用或找不到内部 Node 时回退到原 <c>dsh.Id</c>，保持 Windows / 测试 Fake 进程的兼容行为。
    /// </summary>
    private async Task StopDshGracefullyAsync()
    {
        var dsh = _dsh;
        if (Container is not null) return; // Stop through the foreground client's stdin, never signal a host PID.
        if (dsh is null) return;
        try
        {
            var target = ResolveGracefulStopPid(dsh.Id);
            if (target is { } inner)
                _log($"host: graceful stop targets inner node pid {inner} (dsh PRoot pid {dsh.Id})");
            else
                _log($"host: graceful stop falls back to dsh PRoot pid {dsh.Id} (no inner node found in /proc)");
            // 1800 ms 只用于覆盖 Node 收到 SIGTERM 后的同步落盘与退出；本机实测 flush 为毫秒级，
            // 信号目标正确时通常远早于预算返回，预算只是防止外层 PRoot 卡死时无限等待。
            await GracefulStop.RunAsync
                (target ?? dsh.Id, _terminator, () => dsh.HasExited, _gracefulStopTimeout, _log).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            _log($"host: graceful stop skipped ({e.GetType().Name}); falling back to SIGKILL");
        }
    }

    /// <summary>读取当前 /proc 并选出应接收 SIGTERM 的内部 Node PID；不可用时返回 null 以回退到外层 PRoot。</summary>
    private int? ResolveGracefulStopPid(int dshPid)
    {
        try
        {
            return SelectGracefulStopPid(ProcessTable.Read(), dshPid);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log
                (
                 $"host: graceful stop target lookup failed ({e.GetType().Name}); falling back to dsh PRoot pid {dshPid}"
                );
            return null;
        }
    }

    /// <summary>
    ///     从 <paramref name="table" /> 中 <paramref name="dshPid" /> 的后代里按子进程优先顺序选出 Node tracee；
    ///     表为空、PID 非法或没有 Node 后代时返回 null，调用方回退到 <paramref name="dshPid" />。
    /// </summary>
    internal static int? SelectGracefulStopPid(ProcessTable? table, int dshPid)
    {
        if (table is null || dshPid <= 1) return null;
        return table.FindNodeDescendant(dshPid);
    }

    /// <summary>Kills DSH, then the sandbox, children first; returns how many marker processes remain.</summary>
    private async Task<int> KillEverythingAsync()
    {
        if (_loop is { } loop)
        {
            await loop.CancelAsync().ConfigureAwait(false);
            if (_loopTask is { } t) await t.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            loop.Dispose();
            _loop = null;
            _loopTask = null;
        }

        if (Container is not null && _dsh is { } client)
        {
            await Task.Run(() => DroidspacesLauncher.Stop(client)).ConfigureAwait(false);
            if (!client.HasExited)
            {
                ReleaseWebGeneration();
                Volatile.Write(ref _leftAfterKill, 1);
                return 1;
            }
        }
        else KillProcessTree(_dsh);
        KillTreesByMarker(RuntimeConstants.DshStartScript);
        KillProcessTree(_sandbox);
        KillTreesByMarker(RuntimeConstants.SandboxKeepaliveMarker);
        _dsh?.Dispose();
        _sandbox?.Dispose();
        _dsh = _sandbox = null;
        TrimmedWebAtStart = null;
        WebPrimary = false;
        ReleaseWebGeneration();
        for (var i = 0; i < 20; i++)
        {
            var left = RemainingMarkerProcesses();
            if (left == 0)
            {
                Volatile.Write(ref _leftAfterKill, 0);
                return 0;
            }

            await Task.Delay(250).ConfigureAwait(false);
        }

        var remaining = RemainingMarkerProcesses();
        Volatile.Write(ref _leftAfterKill, remaining);
        return remaining;
    }

    private void ReapOrphanProotLoaders()
    {
        if (Container is not null || OperatingSystem.IsWindows()) return;
        var report = NativeOrphanReaper.Reap("/proc", Environment.ProcessId);
        if (report.KilledPids.Count > 0 || report.SkippedPids.Count > 0)
            _log($"host: orphan reaper killed {report.KilledPids.Count} skipped {report.SkippedPids.Count}");
    }

    private int RemainingMarkerProcesses()
    {
        if (Container is not null) return 0;
        var s = RuntimeProcessSnapshot.Observe(Environment.ProcessId);
        return s is null
                   ? 0
                   : (s.SandboxRootPid is null ? 0 : s.SandboxTreeSize) + (s.DshRootPid is null ? 0 : s.DshTreeSize);
    }

    private void KillTreesByMarker(string marker)
    {
        if (Container is not null) return;
        if (ProcessTable.Read() is not { } table) return;
        // Legacy killAll's real order is parents first (see ProcessTable.KillAllOrder); the host kills children first.
        var order = table.KillAllOrder(marker).Reverse().ToList();
        foreach (var pid in order)
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception
                                        or NotSupportedException)
            {
            }

        if (order.Count > 0)
            _log
                (
                 $"host: killed {order.Count} process(es) matching {(marker == RuntimeConstants.DshStartScript ? "dsh" : "sandbox")} marker"
                );
    }

    private static void KillProcessTree(Process? p)
    {
        if (p is null) return;
        try
        {
            if (!p.HasExited) p.Kill(true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException
                                    or AggregateException)
        {
        }
    }

    private void ReleaseWebGeneration()
    {
        bool changed;
        lock (_gate)
        {
            _process = 0;
            _web.End();
            changed = _tokens.Token is not null;
            _tokens.ClearForRelease();
        }
        if (changed) TokenChanged?.Invoke(this, EventArgs.Empty);
    }

    internal Func<ProcessStartInfo, Process?> StartProcess { get; init; } = Process.Start;

    private async Task<Process> SpawnAsync
    (
        CancellationToken ct,
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string> env,
        string tag,
        Action<string>? onRawLine,
        Action? onFirstOutput = null,
        long processId = 0
    )
    {
        Process p;
        if (Container is not null)
        {
            if (tag != "dsh" || argv.Count == 0 || argv[0] != "/usr/local/bin/node")
                throw new InvalidOperationException("DROIDSPACES_INVALID_COMMAND");
            p = await Container.StartAsync(argv, DroidspacesGuest.Environment(env),
                RuntimeConstants.SandboxWorkspace, StartProcess, ct).ConfigureAwait(false);
        }
        else
        {
            var psi = new ProcessStartInfo(argv[0])
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in argv.Skip(1)) psi.ArgumentList.Add(a);
            foreach (var (k, v) in env) psi.Environment[k] = v;
            p = StartProcess(psi) ?? throw new InvalidOperationException($"could not start {tag} PRoot");
            p.StandardInput.Close(); // non-interactive, like legacy
        }
        _ = PumpAsync(p.StandardOutput, tag, "stdout", onRawLine, onFirstOutput, processId);
        _ = PumpAsync(p.StandardError, tag, "stderr", onRawLine, onFirstOutput, processId);
        _log($"host: started {tag} {Backend} pid {p.Id}");
        return p;
    }

    private async Task PumpAsync
        (StreamReader reader, string tag, string stream, Action<string>? onRawLine, Action? onFirstOutput, long processId)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (tag == "dsh" && processId != Interlocked.Read(ref _process)) continue;
                if (tag == "dsh" && Interlocked.Exchange(ref _dshFirstOutput, 1) == 0)
                {
                    if (_trace is { Enabled: true } t)
                        t.EmitElapsed
                            (
                             "dsh.first_output", t.Mark() - _dshSpawnMark,
                             details: new Dictionary<string, object?> { ["stream"] = stream }
                            );
                    if (State == DshHostState.Starting) SetPhase(DshHostPhase.DshFirstOutput);
                    MarkStartupHint();
                    onFirstOutput?.Invoke();
                }

                onRawLine?.Invoke(line); // raw: token parsing only, never logged
                _log($"proc-{tag}: {LogRedactor.Redact(line)}");
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private void SetState(DshHostState s)
    {
        State = s;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ADR-0031: record a start/stop milestone for the UI. READY is only ever set after <see cref="State" /> is.</summary>
    private void SetPhase(DshHostPhase phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        PhaseChanged?.Invoke(this, EventArgs.Empty);
    }

    private long NowMs()
    {
        return (long)_time.GetElapsedTime(0).TotalMilliseconds;
    }
}
