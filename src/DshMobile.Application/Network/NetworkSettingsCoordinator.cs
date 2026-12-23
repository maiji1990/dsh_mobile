#region

using DshMobile.Core.Network;
using DshMobile.Runtime;
using DshMobile.Runtime.Network;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Application.Network;

/// <summary>Stable codes of the settings coordinator (shown as-is; never mapped to success).</summary>
public static class NetworkCoordinatorCodes
{
    public const string InvalidSource = "SOURCE_INVALID";
    public const string OfficialProtected = "SOURCE_OFFICIAL_PROTECTED";
    public const string NotFound = "SOURCE_NOT_FOUND";
    public const string Duplicate = "SOURCE_DUPLICATE";
    public const string ProxyInvalid = ProbeCodes.InvalidProxy;
    public const string ProxyUnsupported = ProbeCodes.UnsupportedProxy;
}

/// <summary>One row of the settings page.</summary>
public sealed record NetworkSourceView
(
    string Id,
    string Name,
    SourceKind Kind,
    SourceRouteMode Mode,
    bool Official,
    bool BuiltIn,
    bool Enabled,
    bool Pinned,
    int? LatencyMs,
    bool Reachable,
    string? ErrorCode
);

/// <summary>Everything the settings UI renders; immutable so it can cross threads safely.</summary>
public sealed record NetworkSettingsState
(
    bool AutoProbe,
    bool Probing,
    NetworkProxyConfig? Proxy,
    DateTimeOffset? LastProbeUtc,
    IReadOnlyList<NetworkSourceView> Npm,
    IReadOnlyList<NetworkSourceView> GitHub
)
{
    public static NetworkSettingsState Empty { get; } = new(true, false, null, null, [], []);

    public NetworkSourceView? NpmWinner => Npm.FirstOrDefault(v => v.Reachable);

    public NetworkSourceView? GitHubWinner => GitHub.FirstOrDefault(v => v.Reachable);
}

/// <summary>
///     Orchestrates the network settings (ADR-0040): persists choices, probes through
///     <see cref="SourceSelectionService" />,
///     keeps the guest-managed files in sync and exposes a snapshot for the UI. It never throws for a failed source or a
///     failed write; failures come back as stable codes.
/// </summary>
public sealed class NetworkSettingsCoordinator : ISourceChainProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly RuntimeLayout _layout;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _mutate = new(1, 1);
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly SourceSelectionService _selection;
    private readonly SourceConfigStore _store;
    private readonly TimeProvider _time;
    private NetworkMirrorConfig _config;
    private int _disposed;
    private GuestNetworkEnvironment? _environment;

    public NetworkSettingsCoordinator
    (
        SourceConfigStore store,
        SourceSelectionService selection,
        RuntimeLayout layout,
        TimeProvider? time = null,
        Action<string>? log = null
    )
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _time = time ?? TimeProvider.System;
        _log = log;
        _config = _store.Read().Config;
        SyncGuest();
        State = BuildState();
        _selection.Changed += OnSelectionChanged;
    }

    /// <summary>The environment DSH / terminals should start with (null until the first sync succeeds).</summary>
    public GuestNetworkEnvironment? Environment => Volatile.Read(ref _environment);

    /// <summary>The latest immutable snapshot; never null.</summary>
    public NetworkSettingsState State { get; private set; }

    /// <summary>返回指定类别当前生效的源地址快照（只读），供宿主桥接读取真实 baseUrl。</summary>
    public IReadOnlyDictionary<string, string> SnapshotSourceBaseUrls(SourceKind kind)
    {
        lock (_gate)
            return _config.Sources(kind).ToDictionary(e => e.Id, e => e.BaseUrl, StringComparer.Ordinal);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _selection.Changed -= OnSelectionChanged;
        _mutate.Dispose();
        _refresh.Dispose();
    }

    Task<IReadOnlyList<SourceEndpoint>> ISourceChainProvider.GetChainAsync(SourceKind kind, CancellationToken ct)
    {
        return ((ISourceChainProvider)_selection).GetChainAsync(kind, ct);
    }

    /// <summary>Raised after every state change (UI subscribes on the main thread and re-renders).</summary>
    public event EventHandler? Changed;

    /// <summary>Probes every enabled source unless a fresh result exists (or manual mode is on).</summary>
    public async Task RefreshAsync(bool force, string trigger, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        NetworkMirrorConfig config;
        lock (_gate)
        {
            config = _config;
        }

        if (!config.AutoProbe && !force) return;
        if (!await _refresh.WaitAsync(0, ct).ConfigureAwait(false))
            return; // a probe run is already scheduled; the running one will publish
        try
        {
            await Task.WhenAll
                (
                 _selection.EnsureProbedAsync(SourceKind.Npm, force, trigger, ct),
                 _selection.EnsureProbedAsync(SourceKind.GitHub, force, trigger, ct)
                ).ConfigureAwait(false);
            ReloadConfig();
            SyncGuest();
            Publish(BuildState());
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <summary>
    ///     Before a DSH start: waits at most <paramref name="maxWait" /> for the first answer per kind, re-syncs the managed
    ///     files with the winners and returns the environment. A timeout still returns the degraded chain's best.
    /// </summary>
    public async Task<GuestNetworkEnvironment?> EnsureReadyAsync(TimeSpan maxWait, CancellationToken ct = default)
    {
        RankedSourceSet npm;
        RankedSourceSet github;
        try
        {
            // Start already probes in the background: wait for the full ranking (bounded by maxWait) instead of the
            // first answer, so the file names the real winner; on timeout the partial/cached chain is used.
            var npmTask = ReadySetAsync(SourceKind.Npm, maxWait, ct);
            var githubTask = ReadySetAsync(SourceKind.GitHub, maxWait, ct);
            await Task.WhenAll(npmTask, githubTask).ConfigureAwait(false);
            npm = npmTask.Result;
            github = githubTask.Result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke("source-ready degraded code=PROBE_ERROR");
            return Environment;
        }

        ReloadConfig();
        SyncGuest(npm.Best, github.Best);
        Publish(BuildState());
        return Environment;
    }

    public Task<RankedSourceSet> GetRankedSourcesAsync
        (SourceKind kind, TimeSpan? maxWait = null, CancellationToken ct = default)
    {
        return _selection.GetRankedSourcesAsync(kind, maxWait, ct);
    }

    private async Task<RankedSourceSet> ReadySetAsync(SourceKind kind, TimeSpan maxWait, CancellationToken ct)
    {
        var run = _selection.EnsureProbedAsync(kind, false, "dsh-start", ct);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timeout = Task.Delay(maxWait <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : maxWait, timer.Token);
        var winner = await Task.WhenAny(run, timeout).ConfigureAwait(false);
        if (ReferenceEquals(winner, run))
        {
            timer.Cancel();
            return await run.ConfigureAwait(false);
        }

        return _selection.Current
                   (kind) ?? await _selection.GetRankedSourcesAsync(kind, TimeSpan.Zero, ct).ConfigureAwait(false);
    }

    /// <summary>Probes one endpoint without persisting anything (the custom-source sheet validates before saving).</summary>
    public Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct = default)
    {
        return _selection.ProbeAsync(endpoint, ct);
    }

    public Task<string?> SetAutoProbeAsync(bool enabled)
    {
        return MutateAsync(config => config with { AutoProbe = enabled });
    }

    public Task<string?> SetPinnedSourceAsync(SourceKind kind, string? id)
    {
        return MutateAsync
            (config =>
                 kind == SourceKind.Npm ? config with { PinnedNpm = id } : config with { PinnedGitHub = id }
            );
    }

    public Task<string?> SetProxyAsync(NetworkProxyConfig proxy)
    {
        if (!NetworkHttpClientFactory.TryCreateProxy(proxy, out _, out var code)) return Task.FromResult<string?>(code);
        return MutateAsync(config => config with { Proxy = proxy });
    }

    public Task<string?> SetEndpointEnabledAsync(string id, bool enabled)
    {
        return MutateAsync
            (config =>
             {
                 if (Find(config.Npm, id) is { IsOfficial: true } || Find(config.GitHub, id) is { IsOfficial: true })
                     throw new CoordinatorRejection(NetworkCoordinatorCodes.OfficialProtected);

                 return config with
                 {
                     Npm = Replace(config.Npm, id, e => e with { Enabled = enabled }),
                     GitHub = Replace(config.GitHub, id, e => e with { Enabled = enabled })
                 };
             }
            );
    }

    public Task<string?> RemoveSourceAsync(string id)
    {
        return MutateAsync
            (config =>
             {
                 if (Find(config.Npm, id) is { IsOfficial: true } || Find(config.GitHub, id) is { IsOfficial: true })
                     throw new CoordinatorRejection(NetworkCoordinatorCodes.OfficialProtected);

                 var npm = config.Npm.Where(e => e.Id != id).ToList();
                 var github = config.GitHub.Where(e => e.Id != id).ToList();
                 if (npm.Count == config.Npm.Count && github.Count == config.GitHub.Count)
                     throw new CoordinatorRejection(NetworkCoordinatorCodes.NotFound);

                 return config with
                 {
                     Npm = npm,
                     GitHub = github,
                     PinnedNpm = config.PinnedNpm == id ? null : config.PinnedNpm,
                     PinnedGitHub = config.PinnedGitHub == id ? null : config.PinnedGitHub
                 };
             }
            );
    }

    /// <summary>Validates, normalizes and stores a custom source (add or replace by id).</summary>
    public async Task<string?> AddOrUpdateSourceAsync(SourceEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        NetworkMirrorConfig config;
        lock (_gate)
        {
            config = _config;
        }

        var id = string.IsNullOrWhiteSpace(endpoint.Id) ? "custom-" + Guid.NewGuid().ToString("N") : endpoint.Id.Trim();
        var name = endpoint.Name.Trim();
        if (name.Length is 0 or > 64 || !ValidId(id)) return NetworkCoordinatorCodes.InvalidSource;
        var validation = SourceRoutingPolicy.ValidateCustomEndpoint(endpoint.BaseUrl, config.AllowInsecureLan);
        if (!validation.Ok) return validation.Code ?? NetworkCoordinatorCodes.InvalidSource;
        if (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct)
            return SourceValidationCodes.AuthRouteForbidden;
        var candidate = endpoint with
        {
            Id = id,
            Name = name,
            BaseUrl = validation.NormalizedUrl ?? endpoint.BaseUrl
        };
        return await MutateAsync
                   (current =>
                    {
                        var list = current.Sources(endpoint.Kind).ToList();
                        var existing = list.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                        // A new source is always a custom one; editing an existing source keeps its built-in flag and latency.
                        var normalized = candidate with
                        {
                            IsBuiltIn = existing >= 0 && list[existing].IsBuiltIn,
                            LastKnownLatencyMs = existing >= 0
                                                     ? list[existing].LastKnownLatencyMs
                                                     : candidate.LastKnownLatencyMs,
                            Enabled = existing >= 0 ? list[existing].Enabled : candidate.Enabled
                        };
                        if (existing >= 0)
                            list[existing] = normalized;
                        else
                            list.Add(normalized);
                        return endpoint.Kind == SourceKind.Npm
                                   ? current with { Npm = list }
                                   : current with { GitHub = list };
                    }
                   ).ConfigureAwait(false);
    }

    private async Task<string?> MutateAsync
        (Func<NetworkMirrorConfig, NetworkMirrorConfig> mutate, CancellationToken ct = default)
    {
        await _mutate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            NetworkMirrorConfig next;
            NetworkMirrorConfig previous;
            lock (_gate)
            {
                previous = _config;
                try
                {
                    next = mutate(_config);
                }
                catch (CoordinatorRejection rejection)
                {
                    return rejection.Code;
                }
            }

            var code = _store.Write(next);
            if (code is not null) return code;
            lock (_gate)
            {
                _config = next;
            }

            var changed = InvalidateChangedSources(previous, next);
            if (changed.Count > 0)
                // Re-rank what is left: the entry just removed may have been the current winner, and the page would
                // otherwise show an empty "current source" until the next TTL expiry or a manual probe.
                _ = RefreshKindsInBackgroundAsync(changed);
            SyncGuest();
            Publish(BuildState());
            return null;
        }
        finally
        {
            _mutate.Release();
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        Publish(BuildState());
    }

    /// <summary>
    ///     A ranking is only valid for the source list it was measured from: removing or enabling/disabling a source drops
    ///     that kind's cached chain, so a deleted source cannot stay the chosen one for the rest of the TTL. Returns the kinds
    ///     that changed (the caller re-probes exactly those).
    /// </summary>
    private List<SourceKind> InvalidateChangedSources(NetworkMirrorConfig before, NetworkMirrorConfig after)
    {
        var changed = new List<SourceKind>(2);
        if (!SameSources(before.Npm, after.Npm))
        {
            _selection.Invalidate(SourceKind.Npm);
            changed.Add(SourceKind.Npm);
        }

        if (!SameSources(before.GitHub, after.GitHub))
        {
            _selection.Invalidate(SourceKind.GitHub);
            changed.Add(SourceKind.GitHub);
        }

        return changed;
    }

    /// <summary>
    ///     Re-measures only the kinds whose source list changed; a failure is logged, never surfaced as success or a
    ///     crash.
    /// </summary>
    private async Task RefreshKindsInBackgroundAsync(IReadOnlyList<SourceKind> kinds)
    {
        try
        {
            await Task.WhenAll(kinds.Select(kind => _selection.EnsureProbedAsync(kind, true, "source-config")))
                      .ConfigureAwait(false);
            ReloadConfig();
            SyncGuest();
            Publish(BuildState());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke("source-refresh failed code=PROBE_ERROR");
        }
    }

    private static bool SameSources(IReadOnlyList<SourceEndpoint> before, IReadOnlyList<SourceEndpoint> after)
    {
        return before.Count == after.Count && before.SequenceEqual(after);
    }

    private void Publish(NetworkSettingsState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ReloadConfig()
    {
        lock (_gate)
        {
            _config = _store.Read().Config;
        }
    }

    private void SyncGuest(SourceEndpoint? npmBest = null, SourceEndpoint? gitHubBest = null)
    {
        NetworkMirrorConfig config;
        lock (_gate)
        {
            config = _config;
        }

        var npm = npmBest ?? _selection.Current(SourceKind.Npm)?.Best;
        var github = gitHubBest ?? _selection.Current(SourceKind.GitHub)?.Best;
        // A probe run started before a removal keeps its endpoint list: never write a source that is no longer
        // configured into the guest files — the sync falls back to the current configuration instead.
        if (npm is not null && Find(config.Npm, npm.Id) is null) npm = null;
        if (github is not null && Find(config.GitHub, github.Id) is null) github = null;
        var result = GuestNetworkConfigSync.Sync(_layout, config, npm, github);
        if (result.Code is null)
            Volatile.Write(ref _environment, result.Environment);
        else
            _log?.Invoke("source-sync failed code=" + result.Code);
    }

    private NetworkSettingsState BuildState()
    {
        NetworkMirrorConfig config;
        lock (_gate)
        {
            config = _config;
        }

        return new NetworkSettingsState
            (
             config.AutoProbe,
             _selection.IsProbing(SourceKind.Npm) || _selection.IsProbing(SourceKind.GitHub),
             config.Proxy,
             config.LastProbeUtc,
             Views(config.Npm, config.PinnedNpm, _selection.Current(SourceKind.Npm)),
             Views(config.GitHub, config.PinnedGitHub, _selection.Current(SourceKind.GitHub))
            );
    }

    private static List<NetworkSourceView> Views
    (
        IReadOnlyList<SourceEndpoint> endpoints,
        string? pinned,
        RankedSourceSet? ranked
    )
    {
        // Ranked order first (the winner is the first row), then any endpoint the run did not cover.
        var ordered = new List<SourceEndpoint>(endpoints.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (ranked is not null)
            foreach (var probe in ranked.Ranked)
                if (seen.Add(probe.Endpoint.Id) && Find(endpoints, probe.Endpoint.Id) is { } match)
                    ordered.Add(match);

        foreach (var endpoint in endpoints)
            if (seen.Add(endpoint.Id))
                ordered.Add(endpoint);

        var list = new List<NetworkSourceView>(ordered.Count);
        foreach (var endpoint in ordered)
        {
            ProbeResult? result = null;
            if (ranked is not null)
                foreach (var candidate in ranked.Ranked)
                    if (string.Equals(candidate.Endpoint.Id, endpoint.Id, StringComparison.Ordinal))
                    {
                        result = candidate;
                        break;
                    }

            list.Add
                (
                 new NetworkSourceView
                     (
                      endpoint.Id,
                      endpoint.Name,
                      endpoint.Kind,
                      endpoint.Mode,
                      endpoint.IsOfficial,
                      endpoint.IsBuiltIn,
                      endpoint.Enabled,
                      string.Equals(pinned, endpoint.Id, StringComparison.Ordinal),
                      result is { IsReachable: true } ? result.LatencyMs : endpoint.LastKnownLatencyMs,
                      result?.IsReachable ?? false,
                      result?.ErrorCode
                     )
                );
        }

        return list;
    }

    private static SourceEndpoint? Find(IReadOnlyList<SourceEndpoint> list, string id)
    {
        foreach (var endpoint in list)
            if (string.Equals(endpoint.Id, id, StringComparison.Ordinal))
                return endpoint;

        return null;
    }

    private static List<SourceEndpoint> Replace
        (IReadOnlyList<SourceEndpoint> list, string id, Func<SourceEndpoint, SourceEndpoint> update)
    {
        var result = new List<SourceEndpoint>(list.Count);
        foreach (var endpoint in list)
            result.Add(string.Equals(endpoint.Id, id, StringComparison.Ordinal) ? update(endpoint) : endpoint);
        return result;
    }

    private static bool ValidId(string id)
    {
        return id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    private sealed class CoordinatorRejection(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
