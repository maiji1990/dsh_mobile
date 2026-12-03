#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Updates;
using System.Collections.Concurrent;

#endregion

namespace DshMobile.Runtime.Network;

/// <summary>
///     Picks sources (ADR-0040 decision 4): at most one probe run per kind, a 5 minute TTL, the first reachable source
///     published immediately (so a start can wait 1.5 s at most), the rest completed in the background, and a degraded
///     chain (last known + every other enabled source) when nothing answered in time. It never throws for a failed source.
/// </summary>
public sealed class SourceSelectionService : ISourceChainProvider, IDisposable
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan DefaultMaxWait = TimeSpan.FromMilliseconds(1500);
    private readonly HashSet<string> _bad = new(StringComparer.Ordinal);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<string>? _log;
    private readonly object _persistGate = new();

    private readonly ISourceProber _prober;

    private readonly Dictionary<SourceKind, State> _states = new()
    {
        [SourceKind.Npm] = new State(),
        [SourceKind.GitHub] = new State()
    };

    private readonly SourceConfigStore _store;
    private readonly TimeProvider _time;
    private int _disposed;

    public SourceSelectionService
        (ISourceProber prober, SourceConfigStore store, TimeProvider? time = null, Action<string>? log = null)
        : this(prober, store, time ?? TimeProvider.System, log, null)
    {
    }

    /// <param name="prober">源探测端口。</param>
    /// <param name="store">源配置存储。</param>
    /// <param name="time">时间源。</param>
    /// <param name="log">日志接收器；可为 null。</param>
    /// <param name="delay">
    ///     Test seam for the 1.5 s budget; production uses
    ///     <see cref="Task.Delay(TimeSpan, CancellationToken)" />.
    /// </param>
    internal SourceSelectionService
    (
        ISourceProber prober,
        SourceConfigStore store,
        TimeProvider time,
        Action<string>? log,
        Func<TimeSpan, CancellationToken, Task>? delay
    )
    {
        _prober = prober ?? throw new ArgumentNullException(nameof(prober));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _log = log;
        _delay = delay ?? DelayAsync;
    }

    /// <summary>How long a published result is considered fresh.</summary>
    public TimeSpan Ttl { get; init; } = DefaultTtl;

    /// <summary>Probes run with this many requests in flight at most.</summary>
    public int MaxConcurrency { get; init; } = 4;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _lifetime.Dispose();
    }

    /// <summary>Downloads consume the ranked chain; unprobed placeholders are last, never omitted.</summary>
    async Task<IReadOnlyList<SourceEndpoint>> ISourceChainProvider.GetChainAsync(SourceKind kind, CancellationToken ct)
    {
        var set = await GetRankedSourcesAsync(kind, ct: ct).ConfigureAwait(false);
        return set.Ranked.Select(r => r.Endpoint).ToList();
    }

    private static Task DelayAsync(TimeSpan span, CancellationToken token)
    {
        return Task.Delay(span, token);
    }

    /// <summary>Raised after every publish (first success, each later completion, final).</summary>
    public event EventHandler? Changed;

    /// <summary>The last published set, or null before the first probe.</summary>
    public RankedSourceSet? Current(SourceKind kind)
    {
        lock (_gate)
        {
            return _states[kind].Current;
        }
    }

    /// <summary>True while a probe run for <paramref name="kind" /> is in flight (UI shows a spinner).</summary>
    public bool IsProbing(SourceKind kind)
    {
        lock (_gate)
        {
            return _states[kind].InFlight is { IsCompleted: false };
        }
    }

    /// <summary>Probes one source on demand (the custom-source dialog uses it before saving).</summary>
    public Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct)
    {
        return _prober.ProbeAsync(endpoint, ct);
    }

    public bool IsBad(string endpointId)
    {
        lock (_gate)
        {
            return _bad.Contains(endpointId);
        }
    }

    /// <summary>
    ///     Drops the published ranking of <paramref name="kind" /> after the configuration changed (a source was removed or
    ///     disabled): the next request must not be served a chain that still contains it. A probe already in flight still
    ///     publishes its own (pre-change) endpoints; callers that write files re-check the configuration, see
    ///     <c>NetworkSettingsCoordinator.SyncGuest</c>.
    /// </summary>
    public void Invalidate(SourceKind kind)
    {
        lock (_gate)
        {
            _states[kind].Current = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Session-scoped blacklist (a source that served a wrong SHA-256 or kept timing out); never persisted.</summary>
    public void MarkBad(string endpointId, string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        lock (_gate)
        {
            _bad.Add(endpointId);
        }

        _log?.Invoke("source-bad source=" + endpointId + " reason=" + Sanitize(reason));
    }

    /// <summary>
    ///     Probes every enabled source of <paramref name="kind" /> unless a fresh result exists (or a run is in flight).
    ///     <paramref name="force" /> ignores the TTL. Never throws for source failures; caller cancellation propagates.
    /// </summary>
    public Task<RankedSourceSet> EnsureProbedAsync(SourceKind kind, bool force, CancellationToken ct = default)
    {
        return EnsureProbedAsync(kind, force, "manual", ct);
    }

    /// <summary>
    ///     As <see cref="EnsureProbedAsync(SourceKind, bool, CancellationToken)" />, with the trigger recorded in the log
    ///     line.
    /// </summary>
    public Task<RankedSourceSet> EnsureProbedAsync
        (SourceKind kind, bool force, string trigger, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_gate)
        {
            var state = _states[kind];
            if (state.InFlight is { } running) return running;
            if (!force && state.Current is { } current && IsFresh(current)) return Task.FromResult(current);
            var first = new TaskCompletionSource<RankedSourceSet>(TaskCreationOptions.RunContinuationsAsynchronously);
            state.FirstPublish = first;
            var run = RunProbeAsync(kind, trigger, first, force, ct);
            state.InFlight = run;
            return run;
        }
    }

    /// <summary>
    ///     The chain a request should use. A published result returns immediately (0 ms); a running probe returns as soon
    ///     as the first source answers (or after <paramref name="maxWait" />), otherwise the degraded chain is returned.
    /// </summary>
    public async Task<RankedSourceSet> GetRankedSourcesAsync
        (SourceKind kind, TimeSpan? maxWait = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // Manual mode means "use this source": measurements never reorder the chain behind the user's back.
        var pinnedConfig = _store.Read().Config;
        if (!pinnedConfig.AutoProbe)
        {
            var manual = ManualSet(kind, Selectable(kind, pinnedConfig), pinnedConfig, _time.GetUtcNow());
            lock (_gate)
            {
                _states[kind].Current = manual;
            }

            return manual;
        }

        RankedSourceSet? cached;
        lock (_gate)
        {
            cached = _states[kind].Current;
        }

        var ensure = EnsureProbedAsync(kind, false, "consumer", ct);
        if (cached is not null) return cached;

        Task? publish;
        lock (_gate)
        {
            if (_states[kind].Current is { } immediate) return immediate; // manual mode publishes synchronously
            publish = _states[kind].FirstPublish?.Task;
        }

        var wait = maxWait ?? DefaultMaxWait;
        if (wait <= TimeSpan.Zero) return BuildDegraded(kind);

        var timeout = _delay(wait, ct);
        var candidates = new List<Task>(3) { ensure, timeout };
        if (publish is not null) candidates.Add(publish);
        var winner = await Task.WhenAny(candidates).ConfigureAwait(false);

        if (publish is not null && ReferenceEquals(winner, publish) && publish is Task<RankedSourceSet> published)
            return await published.ConfigureAwait(false);
        if (ReferenceEquals(winner, ensure)) return await ensure.ConfigureAwait(false);
        _log?.Invoke("source-probe trigger=consumer kind=" + KindName(kind) + " result=degraded code=PROBE_TIMEOUT");
        return BuildDegraded(kind);
    }

    private async Task<RankedSourceSet> RunProbeAsync
        (SourceKind kind, string trigger, TaskCompletionSource<RankedSourceSet> first, bool force, CancellationToken ct)
    {
        await Task.Yield(); // never finishes before EnsureProbedAsync records the in-flight task
        var state = _states[kind];

        try
        {
            var config = _store.Read().Config;
            var endpoints = Selectable(kind, config);
            // Manual mode skips probes for the automatic paths; an explicit "probe now" still measures (the chain
            // itself stays pinned, see GetRankedSourcesAsync).
            if (!config.AutoProbe && !force)
            {
                var manual = ManualSet(kind, endpoints, config, _time.GetUtcNow());
                Publish(kind, manual, first);
                LogProbe(kind, trigger, manual);
                return manual;
            }

            if (endpoints.Count == 0)
            {
                var empty = RankedSourceSet.Empty(kind, _time.GetUtcNow());
                Publish(kind, empty, first);
                LogProbe(kind, trigger, empty);
                return empty;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            var results = new ConcurrentDictionary<string, ProbeResult>(StringComparer.Ordinal);
            var remaining = endpoints.Count;
            await Parallel.ForEachAsync
                (
                 endpoints,
                 new ParallelOptions
                     { MaxDegreeOfParallelism = Math.Max(1, MaxConcurrency), CancellationToken = linked.Token },
                 async (endpoint, token) =>
                 {
                     var result = await _prober.ProbeAsync(endpoint, token).ConfigureAwait(false);
                     results[endpoint.Id] = result;
                     RankedSourceSet partial;
                     lock (_gate)
                     {
                         remaining--;
                         partial = Compose(kind, endpoints, results, _time.GetUtcNow(), remaining > 0);
                         state.Current = partial;
                     }

                     if (result.IsReachable) first.TrySetResult(partial);
                     Changed?.Invoke(this, EventArgs.Empty);
                 }
                ).ConfigureAwait(false);

            RankedSourceSet final;
            lock (_gate)
            {
                final = Compose(kind, endpoints, results, _time.GetUtcNow(), false);
                state.Current = final;
            }

            first.TrySetResult(final);
            Persist(kind, results);
            LogFailures(kind, final);
            LogProbe(kind, trigger, final);
            Changed?.Invoke(this, EventArgs.Empty);
            return final;
        }
        finally
        {
            lock (_gate)
            {
                state.InFlight = null;
                state.FirstPublish = null;
            }
        }
    }

    private void Publish(SourceKind kind, RankedSourceSet set, TaskCompletionSource<RankedSourceSet> first)
    {
        lock (_gate)
        {
            _states[kind].Current = set;
        }

        first.TrySetResult(set);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<SourceEndpoint> Selectable(SourceKind kind, NetworkMirrorConfig config)
    {
        HashSet<string> bad;
        lock (_gate)
        {
            bad = new HashSet<string>(_bad, StringComparer.Ordinal);
        }

        var list = new List<SourceEndpoint>();
        var pinned = config.Pinned(kind);
        foreach (var endpoint in config.Sources(kind))
        {
            if (!endpoint.Enabled || bad.Contains(endpoint.Id)) continue;
            if (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct) continue;
            if (string.Equals(endpoint.Id, pinned, StringComparison.Ordinal))
                list.Insert(0, endpoint);
            else
                list.Add(endpoint);
        }

        return list;
    }

    private static RankedSourceSet Compose
    (
        SourceKind kind,
        List<SourceEndpoint> endpoints,
        ConcurrentDictionary<string, ProbeResult> results,
        DateTimeOffset at,
        bool partial
    )
    {
        var all = new List<ProbeResult>(endpoints.Count);
        foreach (var endpoint in endpoints)
            // Always rank the *configured* endpoint: a prober may hand back an equivalent copy, and the official
            // flag / route must come from configuration, not from the probe result.
            all.Add
                (
                 results.TryGetValue(endpoint.Id, out var result)
                     ? result with { Endpoint = endpoint }
                     : new ProbeResult(endpoint, false, endpoint.LastKnownLatencyMs ?? 0, null, null, at)
                );
        return new RankedSourceSet(kind, SourceRanking.Rank(all), at) { IsDegraded = partial };
    }

    private static RankedSourceSet ManualSet
        (SourceKind kind, List<SourceEndpoint> endpoints, NetworkMirrorConfig config, DateTimeOffset at)
    {
        var ordered = new List<ProbeResult>(endpoints.Count);
        var pinned = config.Pinned(kind);
        foreach (var endpoint in endpoints.OrderBy
                     (e => string.Equals(e.Id, pinned, StringComparison.Ordinal) ? 0 : 1))
            ordered.Add(new ProbeResult(endpoint, false, endpoint.LastKnownLatencyMs ?? 0, null, null, at));
        return new RankedSourceSet(kind, ordered, at);
    }

    /// <summary>Last known best + every other enabled source, so a timeout still yields a usable fallback chain.</summary>
    private RankedSourceSet BuildDegraded(SourceKind kind)
    {
        var config = _store.Read().Config;
        var endpoints = Selectable(kind, config);
        var results = SourceRanking.Unprobed(endpoints, _time.GetUtcNow());
        return new RankedSourceSet(kind, results, _time.GetUtcNow()) { IsDegraded = true };
    }

    private void Persist(SourceKind kind, ConcurrentDictionary<string, ProbeResult> results)
    {
        // Both kinds persist into one file: read-merge-write under a dedicated gate so the second finish does not
        // overwrite the first one's latencies with a stale snapshot.
        lock (_persistGate)
        {
            try
            {
                var config = _store.Read().Config;
                var npm = kind == SourceKind.Npm ? WithLatency(config.Npm, results) : config.Npm;
                var github = kind == SourceKind.GitHub ? WithLatency(config.GitHub, results) : config.GitHub;
                _store.Write(config with { Npm = npm, GitHub = github, LastProbeUtc = _time.GetUtcNow() });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static List<SourceEndpoint> WithLatency
    (
        IReadOnlyList<SourceEndpoint> endpoints,
        ConcurrentDictionary<string, ProbeResult> results
    )
    {
        var list = new List<SourceEndpoint>(endpoints.Count);
        foreach (var endpoint in endpoints)
            list.Add
                (
                 results.TryGetValue(endpoint.Id, out var result) && result.IsReachable
                     ? endpoint with { LastKnownLatencyMs = result.LatencyMs }
                     : endpoint
                );
        return list;
    }

    /// <summary>One stable line per failed source (no URL, no message); the winner line follows it.</summary>
    private void LogFailures(SourceKind kind, RankedSourceSet set)
    {
        if (_log is null) return;
        foreach (var result in set.Ranked)
        {
            if (result.IsReachable) continue;
            _log
                (
                 "source-probe-failed kind=" + KindName(kind)
                                             + " source=" + Sanitize(result.Endpoint.Id)
                                             + " code=" + Sanitize(result.ErrorCode ?? "PROBE_ERROR")
                );
        }
    }

    private void LogProbe(SourceKind kind, string trigger, RankedSourceSet set)
    {
        if (_log is null) return;
        var winner = set.Best;
        var rtt = 0;
        if (winner is not null)
            foreach (var result in set.Ranked)
                if (ReferenceEquals(result.Endpoint, winner))
                {
                    rtt = result.LatencyMs;
                    break;
                }

        _log
            (
             "source-probe trigger=" + Sanitize(trigger)
                                     + " kind=" + KindName(kind)
                                     + " winner=" + (winner?.Id ?? "none")
                                     + " rtt_ms=" + rtt
                                     + " reachable=" + set.ReachableCount + "/" + set.Ranked.Count
            );
    }

    private static string KindName(SourceKind kind)
    {
        return kind == SourceKind.Npm ? "npm" : "github";
    }

    /// <summary>Diagnostics only: keep the log field a single token (no URLs, no spaces).</summary>
    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "-";
        var chars = value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').Take(48).ToArray();
        return chars.Length == 0 ? "-" : new string(chars);
    }

    private bool IsFresh(RankedSourceSet current)
    {
        return !current.IsDegraded && _time.GetUtcNow() - current.UpdatedAt < Ttl;
    }

    private sealed class State
    {
        public RankedSourceSet? Current { get; set; }

        public DateTimeOffset ProbedAt { get; set; }

        public Task<RankedSourceSet>? InFlight { get; set; }

        public TaskCompletionSource<RankedSourceSet>? FirstPublish { get; set; }
    }
}
