#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Network;
using Microsoft.Extensions.Time.Testing;

#endregion

namespace DshMobile.Runtime.Tests.Network;

public sealed class SourceSelectionServiceTests : IDisposable
{
    private readonly TempFiles _files = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    private SourceConfigStore Store => new(_files.Layout);

    public void Dispose()
    {
        _files.Dispose();
    }

    private static SourceEndpoint Endpoint(string id, bool official = false)
    {
        return new SourceEndpoint
            (id, id, SourceKind.Npm, "https://" + id + ".example.com/", SourceRouteMode.Direct, official);
    }

    private SourceSelectionService Service
        (ISourceProber prober, Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? ttl = null)
    {
        Store.Write
            (
             new NetworkMirrorConfig
                 (
                  true,
                  [Endpoint("mirror"), Endpoint("official", true)],
                  [Endpoint("github")]
                 )
            );
        return new SourceSelectionService(prober, Store, _time, null, delay)
        {
            Ttl = ttl ?? SourceSelectionService.DefaultTtl
        };
    }

    [Fact]
    public async Task EnsureProbed_IsSingleFlight()
    {
        var prober = new FakeProber().Returns("mirror", 40).Returns("official", 60);
        using var service = Service(prober);

        var first = service.EnsureProbedAsync(SourceKind.Npm, true);
        var second = service.EnsureProbedAsync(SourceKind.Npm, true);

        Assert.Same(first, second);
        await first;
        Assert.Equal(2, prober.Calls.Count);
    }

    [Fact]
    public async Task EnsureProbed_RespectsTtl_AndForceBypassesIt()
    {
        var prober = new FakeProber();
        using var service = Service(prober);

        await service.EnsureProbedAsync(SourceKind.Npm, true);
        Assert.Equal(2, prober.Calls.Count);

        await service.EnsureProbedAsync(SourceKind.Npm, false);
        Assert.Equal(2, prober.Calls.Count);

        _time.Advance(TimeSpan.FromMinutes(6));
        await service.EnsureProbedAsync(SourceKind.Npm, false);
        Assert.Equal(4, prober.Calls.Count);

        await service.EnsureProbedAsync(SourceKind.Npm, true);
        Assert.Equal(6, prober.Calls.Count);
    }

    [Fact]
    public async Task EnsureProbed_OrdersOfficialWithinWindow()
    {
        var prober = new FakeProber().Returns("mirror", 100).Returns("official", 120);
        using var service = Service(prober);

        var set = await service.EnsureProbedAsync(SourceKind.Npm, true);

        Assert.Equal("official", set.Best!.Id);
        Assert.Equal(2, set.ReachableCount);
        Assert.False(set.IsDegraded);
    }

    [Fact]
    public async Task Invalidate_DropsThePublishedRanking_AndTheNextCallProbesAgain()
    {
        var prober = new FakeProber();
        using var service = Service(prober);

        await service.EnsureProbedAsync(SourceKind.Npm, true);
        Assert.NotNull(service.Current(SourceKind.Npm));
        Assert.Equal(2, prober.Calls.Count);

        // Removing a source must not leave it chosen for the rest of the TTL.
        service.Invalidate(SourceKind.Npm);

        Assert.Null(service.Current(SourceKind.Npm));
        await service.EnsureProbedAsync(SourceKind.Npm, false);
        Assert.Equal(4, prober.Calls.Count);
    }

    [Fact]
    public async Task EnsureProbed_KeepsUnreachableSourcesAtTheEndOfTheChain()
    {
        var prober = new FakeProber().Returns("mirror", 100, false).Returns("official", 120, false);
        using var service = Service(prober);

        var set = await service.EnsureProbedAsync(SourceKind.Npm, true);

        Assert.Equal(2, set.Ranked.Count);
        Assert.Equal(0, set.ReachableCount);
        Assert.Null(set.Best);
        Assert.False(set.IsDegraded);
    }

    [Fact]
    public async Task GetRanked_ReturnsFirstSuccessBeforeTheSlowSourceFinishes()
    {
        var prober = new FakeProber().Returns("mirror", 10);
        var slow = prober.Gate("official");
        using var service = Service(prober);

        var set = await service.GetRankedSourcesAsync(SourceKind.Npm, TimeSpan.FromSeconds(5));

        Assert.True(set.IsDegraded);
        Assert.Contains(set.Ranked, r => r.Endpoint.Id == "mirror" && r.IsReachable);
        Assert.Contains(set.Ranked, r => r.Endpoint.Id == "official");

        slow.SetResult(FakeProber.ProbeResultOf("official", 900));
        await WaitUntilAsync(() => service.Current(SourceKind.Npm) is { IsDegraded: false }, TimeSpan.FromSeconds(5));
        Assert.Equal(2, service.Current(SourceKind.Npm)!.ReachableCount);
    }

    [Fact]
    public async Task GetRanked_Timeout_ReturnsDegradedChainWithEverySource()
    {
        var prober = new FakeProber();
        prober.Gate("mirror");
        prober.Gate("official");
        using var service = Service(prober, static (_, _) => Task.CompletedTask);

        var set = await service.GetRankedSourcesAsync(SourceKind.Npm, TimeSpan.FromSeconds(1500));

        Assert.True(set.IsDegraded);
        Assert.Equal(2, set.Ranked.Count);
    }

    [Fact]
    public async Task GetRanked_WithPublishedResult_ReturnsImmediately()
    {
        var prober = new FakeProber();
        using var service = Service(prober);
        await service.EnsureProbedAsync(SourceKind.Npm, true);
        var calls = prober.Calls.Count;

        var set = await service.GetRankedSourcesAsync(SourceKind.Npm, TimeSpan.Zero);

        Assert.Equal("official", set.Best!.Id);
        Assert.Equal(calls, prober.Calls.Count);
    }

    [Fact]
    public async Task MarkBad_ExcludesTheSourceFromLaterProbes()
    {
        var prober = new FakeProber();
        using var service = Service(prober);
        service.MarkBad("official", "sha256 mismatch");

        var set = await service.EnsureProbedAsync(SourceKind.Npm, true);

        Assert.DoesNotContain(set.Ranked, r => r.Endpoint.Id == "official");
        Assert.DoesNotContain("official", prober.Calls);
        Assert.True(service.IsBad("official"));
    }

    [Fact]
    public async Task AutoProbeDisabled_DoesNotProbe_AndPinsTheChosenSource()
    {
        var prober = new FakeProber();
        Store.Write
            (
             new NetworkMirrorConfig
                 (
                  false,
                  [Endpoint("mirror"), Endpoint("official", true)],
                  [Endpoint("github")],
                  PinnedNpm: "mirror"
                 )
            );
        using var service = new SourceSelectionService(prober, Store, _time, null, null);

        // Automatic paths never probe in manual mode; an explicit "probe now" (force) does, and the chain stays pinned.
        var set = await service.EnsureProbedAsync(SourceKind.Npm, false);

        Assert.Empty(prober.Calls);
        Assert.Equal("mirror", set.Ranked[0].Endpoint.Id);
        Assert.False(set.IsDegraded);
    }

    [Fact]
    public async Task EnsureProbed_PersistsLatencyAndTimestamp()
    {
        var prober = new FakeProber().Returns("mirror", 37).Returns("official", 90);
        using var service = Service(prober);

        await service.EnsureProbedAsync(SourceKind.Npm, true);

        var config = Store.Read().Config;
        Assert.NotNull(config.LastProbeUtc);
        Assert.Equal(37, config.Npm.Single(s => s.Id == "mirror").LastKnownLatencyMs);
        Assert.Equal(90, config.Npm.Single(s => s.Id == "official").LastKnownLatencyMs);
    }

    [Fact]
    public async Task EnsureProbed_BothKinds_PersistWithoutOverwritingEachOther()
    {
        var prober = new FakeProber().Returns("mirror", 21).Returns("official", 80).Returns("github", 33);
        using var service = Service(prober);

        await service.EnsureProbedAsync(SourceKind.Npm, true);
        await service.EnsureProbedAsync(SourceKind.GitHub, true);

        var config = Store.Read().Config;
        Assert.Equal(21, config.Npm.Single(s => s.Id == "mirror").LastKnownLatencyMs);
        Assert.Equal(80, config.Npm.Single(s => s.Id == "official").LastKnownLatencyMs);
        Assert.Equal(33, config.GitHub.Single(s => s.Id == "github").LastKnownLatencyMs);
        Assert.NotNull(config.LastProbeUtc);
    }

    [Fact]
    public async Task Probe_PublishesProgressAndRaisesChanged()
    {
        var prober = new FakeProber();
        using var service = Service(prober);
        var events = 0;
        service.Changed += (_, _) => Interlocked.Increment(ref events);

        await service.EnsureProbedAsync(SourceKind.Npm, true);

        Assert.True(events >= 3, "expected at least one event per source plus the final publish, got " + events);
    }

    [Fact]
    public async Task LogLine_CarriesWinnerAndCountsWithoutUrls()
    {
        var lines = new List<string>();
        var prober = new FakeProber().Returns("mirror", 11).Returns("official", 90);
        Store.Write
            (
             new NetworkMirrorConfig
                 (
                  true,
                  [Endpoint("mirror"), Endpoint("official", true)],
                  [Endpoint("github")]
                 )
            );
        using var service = new SourceSelectionService(prober, Store, _time, lines.Add, null);

        await service.EnsureProbedAsync(SourceKind.Npm, true);

        var line = Assert.Single(lines);
        Assert.StartsWith("source-probe trigger=manual kind=npm winner=mirror", line);
        Assert.Contains("reachable=2/2", line);
        Assert.DoesNotContain("example.com", line);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.True(false, "condition not reached in " + timeout);
    }
}
