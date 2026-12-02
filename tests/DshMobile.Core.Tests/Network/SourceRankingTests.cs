#region

using DshMobile.Core.Network;

#endregion

namespace DshMobile.Core.Tests.Network;

public sealed class SourceRankingTests
{
    private static ProbeResult Probe(string id, int latency, bool official = false, bool reachable = true)
    {
        return new ProbeResult
            (
             new SourceEndpoint(id, id, SourceKind.Npm, "https://example.com/", SourceRouteMode.Direct, official),
             reachable,
             latency,
             reachable ? 200 : null,
             reachable ? ProbeCodes.Ok : ProbeCodes.Timeout,
             DateTimeOffset.UnixEpoch
            );
    }

    [Fact]
    public void Rank_ReachableFirstThenLatency()
    {
        var ranked = SourceRanking.Rank([Probe("slow", 400), Probe("dead", 0, reachable: false), Probe("fast", 20)]);
        Assert.Equal(["fast", "slow", "dead"], ranked.Select(r => r.Endpoint.Id));
    }

    [Fact]
    public void Rank_TiesAreDeterministicById()
    {
        var ranked = SourceRanking.Rank([Probe("b", 50), Probe("a", 50)]);
        Assert.Equal(["a", "b"], ranked.Select(r => r.Endpoint.Id));
    }

    [Fact]
    public void Rank_OfficialWithinThirtyMs_MovesToFront()
    {
        var ranked = SourceRanking.Rank([Probe("mirror", 100), Probe("official", 130, true)]);
        Assert.Equal("official", ranked[0].Endpoint.Id);
    }

    [Fact]
    public void Rank_OfficialBeyondThirtyMs_StaysBehind()
    {
        var ranked = SourceRanking.Rank([Probe("mirror", 100), Probe("official", 131, true)]);
        Assert.Equal("mirror", ranked[0].Endpoint.Id);
    }

    [Fact]
    public void Rank_OfficialFasterThanMirror_AlreadyFirst()
    {
        var ranked = SourceRanking.Rank([Probe("mirror", 100), Probe("official", 80, true)]);
        Assert.Equal("official", ranked[0].Endpoint.Id);
    }

    [Fact]
    public void Rank_OfficialUnreachable_IsNotPromoted()
    {
        var ranked = SourceRanking.Rank([Probe("mirror", 100), Probe("official", 0, true, false)]);
        Assert.Equal("mirror", ranked[0].Endpoint.Id);
    }

    [Fact]
    public void Rank_NoReachable_KeepsEveryEntry()
    {
        var ranked = SourceRanking.Rank([Probe("b", 0, reachable: false), Probe("a", 0, reachable: false)]);
        Assert.Equal(2, ranked.Count);
        Assert.Equal(["a", "b"], ranked.Select(r => r.Endpoint.Id));
    }

    [Fact]
    public void Rank_HonoursCustomHysteresis()
    {
        var ranked = SourceRanking.Rank
            (
             [Probe("mirror", 100), Probe("official", 160, true)],
             TimeSpan.FromMilliseconds(80)
            );
        Assert.Equal("official", ranked[0].Endpoint.Id);
    }

    [Fact]
    public void Unprobed_PutsOfficialFirstThenLastKnownLatency()
    {
        var endpoints = new[]
        {
            new SourceEndpoint("slow", "slow", SourceKind.Npm, "https://a/", SourceRouteMode.Direct)
                { LastKnownLatencyMs = 300 },
            new SourceEndpoint("official", "official", SourceKind.Npm, "https://b/", SourceRouteMode.Direct, true),
            new SourceEndpoint("fast", "fast", SourceKind.Npm, "https://c/", SourceRouteMode.Direct)
                { LastKnownLatencyMs = 40 }
        };
        var ranked = SourceRanking.Unprobed(endpoints, DateTimeOffset.UnixEpoch);
        Assert.Equal(["official", "fast", "slow"], ranked.Select(r => r.Endpoint.Id));
        Assert.All(ranked, r => Assert.False(r.IsReachable));
    }
}
