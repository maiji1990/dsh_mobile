using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Network;
using DshMobile.Runtime.Plugins;
using DshMobile.Runtime.Supervision;

namespace DshMobile.Runtime.Tests;

/// <summary>
/// ADR-0056/0057. The fake container owns a real foreground process. The host reads its stdout for a
/// launch token, observes health separately, and closes the process stdin when the session ends.
/// </summary>
public sealed class DroidspacesHostTests : IDisposable
{
    private const string FixtureToken = "container-fixture-token";
    private static readonly DshHealthSnapshot Healthy = new(true, true, 401, null);
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-container-host-").FullName;
    private readonly RuntimeLayout _layout;
    private readonly Launcher _launcher = new();
    private readonly ConcurrentQueue<string> _log = new();
    private readonly CancellationTokenSource _timeout =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public DroidspacesHostTests()
    {
        _timeout.CancelAfter(TimeSpan.FromSeconds(30));
        _layout = new RuntimeLayout(Path.Combine(_dir, "files"), null, Path.Combine(_dir, "absent-native"));
        Assert.True(_layout.Backends.TrySelect(GuestBackend.Droidspaces));
        Write(Path.Combine(_layout.LayerDir("node"), "bin", "node"));
        Write(Path.Combine(_layout.LayerDir("dsh"), DshLayerInstaller.VersionFile), "1.2.3");
        Write(_layout.ShimFile);
    }

    public void Dispose()
    {
        _timeout.Dispose();
        foreach (var observer in _launcher.Observers) observer.Dispose();
        Directory.Delete(_dir, true);
    }

    private static void Write(string file, string contents = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
    }

    private DshHost Host(DshHostOptions? options = null,
        Func<CancellationToken, Task<DshHealthSnapshot>>? health = null) =>
        new(_layout, _log.Enqueue, null, null, TimeSpan.Zero, options)
        {
            Container = _launcher,
            CheckHealth = health ?? (_ => Task.FromResult(Healthy)),
            StartProcess = psi =>
            {
                // Only the fake transport may spawn the local fixture. Reject keepalives, su and PRoot.
                Assert.Equal("node", psi.FileName);
                Assert.Equal("-e", psi.ArgumentList[0]);
                return Process.Start(psi);
            }
        };

    [Fact]
    public async Task NewHost_CapturesTheSelectedBackendWithoutStartingAnything()
    {
        // Never run the real transport in a desktop test.
        await using var selected = new DshHost(_layout, _log.Enqueue);
        Assert.IsType<DroidspacesLauncher>(selected.Container);
        AssertStopped(selected);
        Assert.True(_layout.Backends.TrySelect(GuestBackend.PRoot));
        await using var local = new DshHost(_layout, _log.Enqueue);
        Assert.Null(local.Container);
        Assert.IsType<DroidspacesLauncher>(selected.Container);
        AssertStopped(local);
        Assert.True(_layout.Backends.TrySelect(GuestBackend.Chroot));
        await using var rooted = new DshHost(_layout, _log.Enqueue);
        Assert.IsType<ChrootLauncher>(rooted.Container);
        Assert.Null(local.Container);
        AssertStopped(rooted);
    }

    [Fact]
    public async Task MissingNode_RefusesBeforeAnyContainerRequest()
    {
        File.Delete(Path.Combine(_layout.LayerDir("node"), "bin", "node"));
        await using var host = Host();
        var result = await host.StartAsync(_timeout.Token);
        Assert.False(result.Ok);
        Assert.Equal(DshHost.NodeMissing, result.Code);
        Assert.Equal(0, _launcher.Checks);
        Assert.Empty(_launcher.Observers);
        AssertStopped(host);
    }

    [Theory]
    [InlineData(GuestBackend.Droidspaces)]
    [InlineData(GuestBackend.Chroot)]
    public async Task Start_UsesTheFullLocalWebCommandWithoutAPRootBinaryOrKeepalive(GuestBackend backend)
    {
        Assert.True(_layout.Backends.TrySelect(backend));
        _launcher.Backend = backend;
        var ct = _timeout.Token;
        Write(GuestAssetProvisioner.StartupFsCacheShimHostPath(_layout));
        Write(GuestAssetProvisioner.WebTrimPatchHostPath(_layout));
        SduiDescribePluginInstaller.EnsureInstalled(_layout);
        const string overlay = ".dsh/dshmobile/safe-mode/absolute-safe-mode.yml";
        Write(Path.Combine(_layout.UserDataDir, overlay), "[]");
        var bridge = new List<string>();
        var options = new DshHostOptions(TrimmedWeb: true,
            GuestNetwork: new GuestNetworkEnvironment("/cfg/npmrc", "/cfg/gitconfig", false, null, null))
        {
            HostBridgeStatus = bridge.Add,
            UseWebPrimary = () => false
        };
        await using var host = Host(options);
        var outcome = await host.StartAsync(ct);
        Assert.True(outcome.Ok, outcome.Code);
        Assert.Equal(DshHostState.Ready, host.State);
        Assert.True(host.OwnsProcesses);
        Assert.True(host.WebPrimary);
        Assert.False(host.IsTrimmedWebActive);
        Assert.False(Directory.Exists(_layout.NativeLibraryDir));
        Assert.False(Directory.Exists(_layout.LayerDir("base")));
        Assert.Equal(1, _launcher.Checks);
        var child = Assert.Single(_launcher.Observers);
        Assert.False(child.HasExited);
        Assert.Equal(RuntimeConstants.SandboxWorkspace, _launcher.WorkingDirectory);

        var argv = _launcher.Argv;
        Assert.Equal("/usr/local/bin/node", argv[0]);
        Assert.Contains("--preserve-symlinks", argv);
        Assert.Contains(RuntimeConstants.LinkShimGuestPath, argv);
        Assert.Contains(GuestAssetProvisioner.GuestStartupFsCacheShim, argv);
        Assert.Contains(RuntimeConstants.GuestDshBin, argv);
        Assert.Equal("web", argv[Array.IndexOf(argv, "--profile") + 1]);
        Assert.Equal("--no-open", argv[^1]);
        Assert.DoesNotContain(GuestAssetProvisioner.GuestWebTrimPatch, argv);
        Assert.Contains(WebPrimaryOverlay.GuestPath, argv);
        Assert.Contains(RuntimeConstants.SandboxWorkspace + "/" + overlay, argv);
        // This minimal layer lacks the pinned official UI modules. The native compatibility check must still run.
        Assert.Equal(["HOST_BRIDGE_INCOMPATIBLE"], bridge);
        Assert.DoesNotContain(HostBridgePlugin.Overlay, argv);
        var local = new ProotCommandBuilder(_layout).DshCommand(webPrimary: true);
        Assert.Equal(local.SkipWhile(arg => arg != "/usr/local/bin/node"), argv);
        Assert.DoesNotContain(_launcher.Env.Keys, key =>
            key.StartsWith("PROOT_", StringComparison.Ordinal) || key.StartsWith("LD_", StringComparison.Ordinal));
        Assert.Equal("workspace-write", _launcher.Env["DSH_PERMISSION_MODE"]);
        Assert.Equal("/cfg/gitconfig", _launcher.Env["GIT_CONFIG_SYSTEM"]);
        Assert.Equal("/cfg/npmrc", _launcher.Env["npm_config_userconfig"]);

        Assert.Equal(DshHost.Conflict, (await host.StartAsync(ct)).Code);
        Assert.Equal(DshHost.Conflict, (await host.ProbeHealthAsync(ct)).Code);
        Assert.Single(_launcher.Observers);
        Assert.True((await host.StopAsync(ct)).Ok);
        Assert.True(child.HasExited);
        AssertStopped(host);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Readiness_RequiresBothTokenFromStdoutAndAHealthyResponse(bool tokenDelayed, bool unavailable)
    {
        var ct = _timeout.Token;
        _launcher.DelayToken = tokenDelayed;
        var tokenSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probes = 0;
        async Task<DshHealthSnapshot> Probe(CancellationToken cancellation)
        {
            if (Interlocked.Increment(ref probes) == 1)
            {
                if (tokenDelayed) return await ProbeLoopbackAsync(cancellation);
                await tokenSeen.Task.WaitAsync(cancellation);
                if (unavailable)
                {
                    // An HTTP 503 is evidence of a listener, but cannot authorize a WebUI launch.
                    var response = await ProbeLoopbackAsync(cancellation, unavailable: true);
                    Assert.True(response.WebUiReady);
                    Assert.Equal(503, response.HttpStatus);
                    return response;
                }
                return new DshHealthSnapshot(false, false, null, nameof(SocketException));
            }
            secondProbe.TrySetResult();
            await release.Task.WaitAsync(cancellation);
            return await ProbeLoopbackAsync(cancellation);
        }

        await using var host = Host(health: Probe);
        host.TokenChanged += (_, _) => { if (host.Token is not null) tokenSeen.TrySetResult(); };
        var starting = host.StartAsync(ct);
        try
        {
            Assert.Same(secondProbe.Task, await Task.WhenAny(secondProbe.Task, starting).WaitAsync(ct));
            Assert.Equal(DshHostState.Starting, host.State);
            Assert.False(host.Web.CanIssue);
            Assert.Null(host.TryBuildBrowserLaunchUri());
            if (tokenDelayed)
            {
                Assert.Null(host.Token);
                await _launcher.PublishTokenAsync(ct);
            }
            await tokenSeen.Task.WaitAsync(ct);
            Assert.Equal(FixtureToken, host.Token);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True((await starting).Ok);
        Assert.True(host.Web.CanIssue);
        Assert.False(host.Web.Interactive);
        Assert.Equal(new Uri($"http://127.0.0.1:3080/?token={FixtureToken}"), host.TryBuildBrowserLaunchUri());
        Assert.DoesNotContain(_log, line => line.Contains(FixtureToken, StringComparison.Ordinal));
        Assert.True((await host.StopAsync(ct)).Ok);
        AssertStopped(host);
    }

    private static async Task<DshHealthSnapshot> ProbeLoopbackAsync(CancellationToken ct, bool unavailable = false)
    {
        // Use an ephemeral port so an existing DSH instance cannot make the test pass.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var request = HttpHealthProbe.CheckAsync(port: ((IPEndPoint)listener.LocalEndpoint).Port, ct: ct);
        using var socket = await listener.AcceptTcpClientAsync(ct);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        Assert.Equal("GET / HTTP/1.1", await reader.ReadLineAsync(ct));
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } header)
            Assert.DoesNotContain(FixtureToken, header);
        var response = unavailable
            ? "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\n\r\n"u8.ToArray()
            : "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\n\r\n"u8.ToArray();
        await stream.WriteAsync(response, ct);
        return await request;
    }

    [Fact]
    public async Task HealthRestart_ReusesDirectNodeCommandAndIssuesANewWebGeneration()
    {
        var ct = _timeout.Token;
        await using var host = Host();
        Assert.True((await host.StartAsync(ct)).Ok);
        var first = host.Web.Key;
        var firstArgv = _launcher.Argv;
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.WebAvailabilityChanged += (_, _) =>
        {
            var status = host.Web;
            if (status.CanIssue && status.Key.Process != first.Process) resumed.TrySetResult();
        };
        // The old HTTP address may still respond after the foreground client has died.
        // That stale health response must not keep the dead generation marked ready.
        _launcher.EndCurrentClient();
        await resumed.Task.WaitAsync(ct);

        Assert.Equal(2, _launcher.Observers.Count);
        Assert.True(_launcher.Observers[0].HasExited);
        Assert.False(_launcher.Observers[1].HasExited);
        Assert.Equal(firstArgv, _launcher.Argv);
        Assert.Equal("/usr/local/bin/node", _launcher.Argv[0]);
        Assert.Equal("workspace-write", _launcher.Env["DSH_PERMISSION_MODE"]);
        Assert.Equal(WebPageState.Process, host.Web.PageState(first, landed: true));
        Assert.Equal(FixtureToken + "2", host.Token);
        Assert.True((await host.StopAsync(ct)).Ok);
        Assert.True(_launcher.Observers[1].HasExited);
        AssertStopped(host);
    }

    [Theory]
    [InlineData(GuestBackend.Droidspaces, DroidspacesLauncher.BadBindings)]
    [InlineData(GuestBackend.Chroot, ChrootLauncher.PathInvalid)]
    public async Task RejectedContainer_NeverSpawnsAFallbackOrSweepsWorkspaceLocks(GuestBackend backend, string error)
    {
        Assert.True(_layout.Backends.TrySelect(backend));
        _launcher.Backend = backend;
        var ct = _timeout.Token;
        var writerLock = Path.Combine(_layout.UserDataDir, ".dsh", "writer.lock");
        Write(writerLock, "2147483647");
        _launcher.Error = error;
        await using var host = Host();
        var start = await host.StartAsync(ct);
        Assert.False(start.Ok);
        Assert.Equal(error, start.Code);
        Assert.Equal(DshHostState.Failed, host.State);
        Assert.False(host.OwnsProcesses);
        var probe = await host.ProbeHealthAsync(ct);
        Assert.False(probe.Ok);
        Assert.Equal(error, probe.Code);
        Assert.Equal(2, _launcher.Checks);
        Assert.Empty(_launcher.Observers);
        Assert.True(File.Exists(writerLock));
        Assert.False(Directory.Exists(_layout.NativeLibraryDir));
        AssertStopped(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_ReleasesTheClientAndAProbeCanRunAgain(bool probe)
    {
        var ct = _timeout.Token;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = true;
        async Task<DshHealthSnapshot> Check(CancellationToken cancellation)
        {
            if (!hold) return Healthy;
            pending.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellation);
            return Healthy;
        }

        await using var host = Host(health: Check);
        Task operation = probe ? host.ProbeHealthAsync(cancel.Token) : host.StartAsync(cancel.Token);
        await pending.Task.WaitAsync(ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.True(Assert.Single(_launcher.Observers).HasExited);
        AssertStopped(host);

        hold = false;
        var retry = await host.ProbeHealthAsync(ct);
        Assert.True(retry.Ok, retry.Code);
        Assert.Equal("1.2.3", retry.DshVersion);
        Assert.Equal(2, _launcher.Checks);
        Assert.Equal(2, _launcher.Observers.Count);
        Assert.All(_launcher.Observers, client => Assert.True(client.HasExited));
        AssertStopped(host);
    }

    private static void AssertStopped(DshHost host)
    {
        Assert.Equal(DshHostState.Stopped, host.State);
        Assert.Equal(DshHostPhase.Idle, host.Phase);
        Assert.False(host.OwnsProcesses);
        Assert.False(host.Web.CanIssue);
        Assert.Null(host.TrimmedWebAtStart);
        Assert.Null(host.Token);
        Assert.Null(host.TryBuildBrowserLaunchUri());
    }

    private sealed class Launcher : IRootGuestLauncher
    {
        public GuestBackend Backend { get; set; } = GuestBackend.Droidspaces;
        private Process? _client;
        public string? Error { get; set; }
        public int Checks { get; private set; }
        public bool DelayToken { get; set; }
        public List<Process> Observers { get; } = [];
        public string[] Argv { get; private set; } = [];
        public IReadOnlyDictionary<string, string> Env { get; private set; } = new Dictionary<string, string>();
        public string? WorkingDirectory { get; private set; }

        public Task<string?> CheckAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Checks++;
            return Task.FromResult(Error);
        }

        public Task<Process> StartAsync(IReadOnlyList<string> guestArgv, IReadOnlyDictionary<string, string> env,
            string cwd, Func<ProcessStartInfo, Process?> start, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Argv = guestArgv.ToArray();
            Env = env;
            WorkingDirectory = cwd;
            var info = new ProcessStartInfo("node")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("-e");
            var token = Observers.Count == 0 ? FixtureToken : FixtureToken + "2";
            info.ArgumentList.Add($$"""
                const emit = () => console.log('dsh web: http://127.0.0.1:3080/?token={{token}}');
                process.stdin.on('end', () => process.exit(0));
                process.stdin.on('data', emit);
                setTimeout(() => process.exit(7), 60000).unref();
                """ + (DelayToken ? "" : "emit();"));
            _client = start(info)!;
            Observers.Add(Process.GetProcessById(_client.Id));
            return Task.FromResult(_client);
        }

        public Task PublishTokenAsync(CancellationToken ct) =>
            _client!.StandardInput.WriteLineAsync("publish".AsMemory(), ct);

        public void EndCurrentClient() => _client!.StandardInput.Close();
    }
}
