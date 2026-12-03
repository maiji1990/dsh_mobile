#region

using DshMobile.Application.Network;
using DshMobile.Core.Network;
using DshMobile.Runtime;
using DshMobile.Runtime.Network;
using Microsoft.Extensions.Time.Testing;
using System.Collections.Concurrent;

#endregion

namespace DshMobile.Application.Tests.Network;

public sealed class NetworkSettingsCoordinatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-netcoord-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    private RuntimeLayout Layout => new(_dir, Path.Combine(_dir, "cache"), Path.Combine(_dir, "lib"));

    private SourceConfigStore Store => new(Layout);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static SourceEndpoint Endpoint(string id, int? latency = null, bool official = false)
    {
        return new SourceEndpoint
            (id, id, SourceKind.Npm, "https://" + id + ".example.com/", SourceRouteMode.Direct, official)
            {
                LastKnownLatencyMs = latency
            };
    }

    private static NetworkMirrorConfig Config(bool auto = true, params SourceEndpoint[] npm)
    {
        return new NetworkMirrorConfig
            (
             auto,
             npm.Length == 0 ? [Endpoint("npm-official", official: true), Endpoint("npm-mirror")] : npm,
             [
                 new SourceEndpoint
                     (
                      "gh-official", "gh-official", SourceKind.GitHub, "https://github.com/",
                      SourceRouteMode.Direct, true
                     )
             ]
            );
    }

    private (NetworkSettingsCoordinator Coordinator, SourceSelectionService Selection, FakeProber Prober) Create
        (NetworkMirrorConfig config)
    {
        Store.Write(config);
        var prober = new FakeProber();
        var selection = new SourceSelectionService(prober, Store, _time);
        var coordinator = new NetworkSettingsCoordinator(Store, selection, Layout, _time);
        return (coordinator, selection, prober);
    }

    [Fact]
    public void Constructor_SyncsTheGuestFiles_AndExposesTheEnvironment()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.NotNull(coordinator.Environment);
            Assert.True(File.Exists(GuestNetworkPaths.NpmrcHostPath(Layout)));
            Assert.Equal("npm-official", coordinator.State.Npm.Single(s => s.Official).Id);
            Assert.True(coordinator.State.AutoProbe);
        }
    }

    [Fact]
    public async Task RefreshAsync_PublishesTheFastestSource()
    {
        var (coordinator, _, prober) = Create(Config());
        prober.Returns("npm-official", 300).Returns("npm-mirror", 40).Returns("gh-official", 90);
        using (coordinator)
        {
            await coordinator.RefreshAsync(true, "test");

            Assert.Equal("npm-mirror", coordinator.State.NpmWinner!.Id);
            Assert.Equal(40, coordinator.State.NpmWinner.LatencyMs);
            Assert.NotNull(coordinator.State.LastProbeUtc);
        }
    }

    [Fact]
    public async Task RefreshAsync_InManualMode_DoesNotProbe()
    {
        var (coordinator, _, prober) = Create(Config(false));
        using (coordinator)
        {
            await coordinator.RefreshAsync(false, "test");

            Assert.Empty(prober.Calls);
        }
    }

    [Fact]
    public async Task RefreshAsync_ForceInManualMode_StillProbes_ButTheChainStaysPinned()
    {
        var (coordinator, selection, prober) = Create(Config(false));
        await coordinator.SetPinnedSourceAsync(SourceKind.Npm, "npm-mirror");
        prober.Returns("npm-official", 10).Returns("npm-mirror", 900);
        using (coordinator)
        {
            await coordinator.RefreshAsync(true, "settings");

            Assert.NotEmpty(prober.Calls);
            var chain = await selection.GetRankedSourcesAsync(SourceKind.Npm, TimeSpan.Zero);
            Assert.Equal("npm-mirror", chain.Ranked[0].Endpoint.Id);
        }
    }

    [Fact]
    public async Task SetAutoProbeAndPinned_ArePersisted()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.Null(await coordinator.SetAutoProbeAsync(false));
            Assert.Null(await coordinator.SetPinnedSourceAsync(SourceKind.Npm, "npm-mirror"));

            var stored = Store.Read().Config;
            Assert.False(stored.AutoProbe);
            Assert.Equal("npm-mirror", stored.PinnedNpm);
            Assert.True(coordinator.State.Npm.Single(s => s.Id == "npm-mirror").Pinned);
        }
    }

    [Fact]
    public async Task AddOrUpdateSource_RejectsUnsafeInput()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.Equal
                (
                 SourceValidationCodes.LoopbackForbidden,
                 await coordinator.AddOrUpdateSourceAsync
                     (new SourceEndpoint("", "x", SourceKind.Npm, "https://127.0.0.1:8080/", SourceRouteMode.Direct))
                );
            Assert.Equal
                (
                 SourceValidationCodes.UserInfoForbidden,
                 await coordinator.AddOrUpdateSourceAsync
                     (
                      new SourceEndpoint
                          ("", "x", SourceKind.Npm, "https://user:pass@mirror.example.com/", SourceRouteMode.Direct)
                     )
                );
            Assert.Equal
                (
                 SourceValidationCodes.AuthRouteForbidden,
                 await coordinator.AddOrUpdateSourceAsync
                     (
                      new SourceEndpoint
                          (
                           "", "x", SourceKind.GitHub, "https://mirror.example.com/", SourceRouteMode.PrefixProxy,
                           RequiresAuthentication: true
                          )
                     )
                );
            Assert.Equal
                (
                 NetworkCoordinatorCodes.InvalidSource,
                 await coordinator.AddOrUpdateSourceAsync
                     (
                      new SourceEndpoint("", "x", SourceKind.Npm, "https://mirror.example.com/", SourceRouteMode.Direct)
                          { Name = " " }
                     )
                );
        }
    }

    [Fact]
    public async Task AddOrUpdateSource_NormalizesAndPersists()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            var code = await coordinator.AddOrUpdateSourceAsync
                           (
                            new SourceEndpoint
                                ("", "公司镜像", SourceKind.Npm, "https://mirror.example.com/npm", SourceRouteMode.Direct)
                           );

            Assert.Null(code);
            var added = Store.Read().Config.Npm.Single(s => s.Name == "公司镜像");
            Assert.Equal("https://mirror.example.com/npm/", added.BaseUrl);
            Assert.StartsWith("custom-", added.Id);
            Assert.True(added.Enabled, "a newly added source must be enabled");
            Assert.False(added.IsBuiltIn);
        }
    }

    [Fact]
    public async Task RemoveSource_ProtectsOfficial_AndRemovesCustom()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.Equal
                (NetworkCoordinatorCodes.OfficialProtected, await coordinator.RemoveSourceAsync("npm-official"));
            Assert.Equal(NetworkCoordinatorCodes.NotFound, await coordinator.RemoveSourceAsync("missing"));
            Assert.Null
                (
                 await coordinator.AddOrUpdateSourceAsync
                     (
                      new SourceEndpoint
                          ("custom-x", "x", SourceKind.Npm, "https://x.example.com/", SourceRouteMode.Direct)
                     )
                );
            Assert.Null(await coordinator.RemoveSourceAsync("custom-x"));
            Assert.DoesNotContain(Store.Read().Config.Npm, s => s.Id == "custom-x");
        }
    }

    [Fact]
    public async Task RemoveSource_OfTheCurrentWinner_RewritesTheGuestFiles()
    {
        var (coordinator, _, prober) = Create
            (
             Config
                 (
                  npm:
                  [
                      Endpoint("npm-official", 900, true),
                      Endpoint("npm-mirror", 120)
                  ]
                 )
            );
        prober.Returns("npm-official", 900).Returns("npm-mirror", 120);
        using (coordinator)
        {
            await coordinator.RefreshAsync(true, "test");
            Assert.Contains
                (
                 "registry=https://npm-mirror.example.com/",
                 File.ReadAllText(GuestNetworkPaths.NpmrcHostPath(Layout)), StringComparison.Ordinal
                );

            Assert.Null(await coordinator.RemoveSourceAsync("npm-mirror"));

            // The deleted source must vanish from the list, the ranking and the managed guest files at once.
            Assert.DoesNotContain(coordinator.State.Npm, s => s.Id == "npm-mirror");
            var ranked = await coordinator.GetRankedSourcesAsync(SourceKind.Npm, TimeSpan.Zero);
            Assert.DoesNotContain(ranked.Ranked, r => r.Endpoint.Id == "npm-mirror");
            var npmrc = File.ReadAllText(GuestNetworkPaths.NpmrcHostPath(Layout));
            Assert.DoesNotContain("npm-mirror", npmrc, StringComparison.Ordinal);
            Assert.Contains("registry=https://npm-official.example.com/", npmrc, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RemoveSource_OfABuiltInVendorMirror_IsAllowedAndDoesNotComeBack()
    {
        var (coordinator, _, _) = Create(new NetworkMirrorConfig(true, BuiltInSources.Npm, BuiltInSources.GitHub));
        using (coordinator)
        {
            Assert.Null(await coordinator.RemoveSourceAsync("npm-huawei"));
            Assert.DoesNotContain(Store.Read().Config.Npm, s => s.Id == "npm-huawei");
            Assert.DoesNotContain(coordinator.State.Npm, s => s.Id == "npm-huawei");

            // A restart (new coordinator over the same file) must not resurrect a removed built-in source.
            using var restarted = new NetworkSettingsCoordinator
                (
                 Store, new SourceSelectionService(new FakeProber(), Store, _time), Layout, _time
                );
            Assert.DoesNotContain(restarted.State.Npm, s => s.Id == "npm-huawei");
            Assert.Contains(restarted.State.Npm, s => s.Id == BuiltInSources.NpmOfficialId);
        }
    }

    [Fact]
    public async Task SetEndpointEnabled_ProtectsOfficial()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.Equal
                (
                 NetworkCoordinatorCodes.OfficialProtected,
                 await coordinator.SetEndpointEnabledAsync("npm-official", false)
                );
            Assert.Null(await coordinator.SetEndpointEnabledAsync("npm-mirror", false));
            Assert.False(Store.Read().Config.Npm.Single(s => s.Id == "npm-mirror").Enabled);
        }
    }

    [Fact]
    public async Task SetProxy_ValidatesAndReachesTheGuestEnvironment()
    {
        var (coordinator, _, _) = Create(Config());
        using (coordinator)
        {
            Assert.Equal
                (
                 NetworkCoordinatorCodes.ProxyUnsupported,
                 await coordinator.SetProxyAsync(new NetworkProxyConfig(true, "socks5://127.0.0.1:1080"))
                );
            Assert.Equal
                (
                 NetworkCoordinatorCodes.ProxyInvalid,
                 await coordinator.SetProxyAsync(new NetworkProxyConfig(true, "not a url"))
                );

            Assert.Null(await coordinator.SetProxyAsync(new NetworkProxyConfig(true, "http://192.168.1.2:7890")));
            Assert.NotNull(coordinator.Environment);
            Assert.Equal("http://192.168.1.2:7890", coordinator.Environment!.Build()["HTTP_PROXY"]);
        }
    }

    [Fact]
    public async Task EnsureReadyAsync_SyncsTheFastestRegistryIntoTheGuestFile()
    {
        var (coordinator, _, prober) = Create(Config());
        prober.Returns("npm-official", 500).Returns("npm-mirror", 30).Returns("gh-official", 120);
        using (coordinator)
        {
            var environment = await coordinator.EnsureReadyAsync(TimeSpan.FromSeconds(1));

            Assert.NotNull(environment);
            var npmrc = File.ReadAllText(GuestNetworkPaths.NpmrcHostPath(Layout));
            Assert.Contains("registry=https://npm-mirror.example.com/", npmrc);
        }
    }

    private sealed class FakeProber : ISourceProber
    {
        private readonly Dictionary<string, (int Latency, bool Reachable)> _answers = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _calls = new();

        /// <summary>
        ///     Probed endpoint ids as a snapshot: <see cref="SourceSelectionService" /> probes one kind's sources in
        ///     parallel.
        /// </summary>
        public IReadOnlyList<string> Calls => _calls.ToArray();

        public Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct)
        {
            _calls.Enqueue(endpoint.Id);
            var (latency, reachable) = _answers.TryGetValue(endpoint.Id, out var answer) ? answer : (100, true);
            return Task.FromResult
                (
                 new ProbeResult
                     (
                      endpoint, reachable, latency, reachable ? 200 : null,
                      reachable ? ProbeCodes.Ok : ProbeCodes.Timeout, DateTimeOffset.UnixEpoch
                     )
                );
        }

        public FakeProber Returns(string id, int latency, bool reachable = true)
        {
            _answers[id] = (latency, reachable);
            return this;
        }
    }
}
