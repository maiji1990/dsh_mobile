namespace DshMobile.Core.Network;

/// <summary>
///     Orders probe results (ADR-0040 decision 4): reachable first, then latency, then official. A reachable official
///     source that is within the hysteresis window of the fastest mirror is moved to the front, so small jitter does not
///     flip the user off the official route.
/// </summary>
public static class SourceRanking
{
    /// <summary>Official-first hysteresis: an official source this close to the best mirror wins.</summary>
    private static readonly TimeSpan OfficialHysteresis = TimeSpan.FromMilliseconds(30);

    /// <summary>Ranks <paramref name="results" /> deterministically (ties broken by source id).</summary>
    public static IReadOnlyList<ProbeResult> Rank(IEnumerable<ProbeResult> results, TimeSpan? hysteresis = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        var ordered = results
                     .OrderByDescending(r => r.IsReachable)
                     .ThenBy(r => r.IsReachable ? r.LatencyMs : int.MaxValue)
                     .ThenByDescending(r => r.Endpoint.IsOfficial)
                     .ThenBy(r => r.Endpoint.Id, StringComparer.Ordinal)
                     .ToList();
        if (ordered.Count == 0) return ordered;

        var best = ordered.FirstOrDefault(r => r.IsReachable);
        if (best is null) return ordered;

        var window = hysteresis ?? OfficialHysteresis;
        var winner = ordered.FirstOrDefault
            (r =>
                 r.IsReachable
              && r.Endpoint.IsOfficial
              && r.LatencyMs <= best.LatencyMs + (int)Math.Round(window.TotalMilliseconds)
            );
        if (winner is null || ReferenceEquals(winner, ordered[0])) return ordered;

        ordered.Remove(winner);
        ordered.Insert(0, winner);
        return ordered;
    }

    /// <summary>Applies the rank order to a set of endpoints that was not probed yet (degraded / manual mode).</summary>
    public static IReadOnlyList<ProbeResult> Unprobed(IEnumerable<SourceEndpoint> endpoints, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints
              .OrderByDescending(e => e.IsOfficial)
              .ThenBy(e => e.LastKnownLatencyMs ?? int.MaxValue)
              .ThenBy(e => e.Id, StringComparer.Ordinal)
              .Select(e => new ProbeResult(e, false, e.LastKnownLatencyMs ?? 0, null, null, at))
              .ToList();
    }
}
