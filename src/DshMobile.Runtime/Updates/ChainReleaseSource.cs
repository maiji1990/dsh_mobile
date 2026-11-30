using DshMobile.Core.Network;

namespace DshMobile.Runtime.Updates;

/// <summary>
/// Fetches a channel's signed manifest through the configured GitHub source chain (ADR-0044, extending ADR-0040's
/// multi-source routing to release discovery). Candidates are tried in the selection service's order — mirror/prefix
/// first, the official GitHub release URL last when the chain does not already contain it — and the first pair that
/// returns is handed back unchanged.
/// </summary>
/// <remarks>
/// Security invariants are unchanged and enforced here as well: every candidate stays https, redirects stay https
/// (checked by <see cref="HttpReleaseSource"/>), no credentials or cookies are sent, and the caller still verifies the
/// detached signature over these bytes before trusting a manifest. A mirror can therefore only deny service, never
/// forge an update.
/// </remarks>
public sealed class ChainReleaseSource : IReleaseSource
{
    private readonly Uri _manifest;
    private readonly ISourceChainProvider? _chain;
    private readonly Func<Uri, IReleaseSource> _sourceFor;

    /// <param name="http">Client used for the real fetches; ignored when <paramref name="sourceFor"/> is supplied.</param>
    /// <param name="manifest">Canonical official manifest URL for the channel.</param>
    /// <param name="chain">Optional source chain (production: the selection service); null keeps the official URL only.</param>
    /// <param name="sourceFor">Test seam: one <see cref="IReleaseSource"/> per candidate URL.</param>
    public ChainReleaseSource(
        HttpClient http,
        Uri manifest,
        ISourceChainProvider? chain = null,
        Func<Uri, IReleaseSource>? sourceFor = null)
    {
        ArgumentNullException.ThrowIfNull(http, nameof(http));
        ArgumentNullException.ThrowIfNull(manifest, nameof(manifest));
        _manifest = manifest;
        _chain = chain;
        _sourceFor = sourceFor ?? (uri => new HttpReleaseSource(http, uri));
    }

    /// <summary>Ordered candidates: enabled, unauthenticated chain endpoints that can represent this URL, then the official URL.</summary>
    public async Task<IReadOnlyList<(string SourceId, Uri Url)>> CandidatesAsync(CancellationToken ct)
    {
        var candidates = new List<(string SourceId, Uri Url)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (_chain is not null)
        {
            IReadOnlyList<SourceEndpoint> endpoints;
            try
            {
                endpoints = await _chain.GetChainAsync(SourceKind.GitHub, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A selection failure must not block release discovery: fall back to the official URL only.
                endpoints = [];
            }

            foreach (var endpoint in endpoints)
            {
                if (!endpoint.Enabled)
                {
                    continue;
                }

                // A manifest fetch never sends credentials, so an authenticated source cannot serve it.
                if (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct)
                {
                    continue;
                }

                if (!SourceRoutingPolicy.TryBuildUrl(endpoint, _manifest, out var routed, out _) || routed is null)
                {
                    continue;
                }

                if (!string.Equals(routed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (seen.Add(routed.AbsoluteUri))
                {
                    candidates.Add((endpoint.Id, routed));
                }
            }
        }

        if (seen.Add(_manifest.AbsoluteUri))
        {
            candidates.Add(("gh-official", _manifest));
        }

        return candidates;
    }

    public async Task<ReleaseFiles> FetchAsync(CancellationToken ct)
    {
        var candidates = await CandidatesAsync(ct).ConfigureAwait(false);
        var failures = new List<string>(candidates.Count);

        foreach (var (sourceId, url) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await _sourceFor(url).FetchAsync(ct).ConfigureAwait(false);
            }
            catch (ReleaseSourceException e) when (!ct.IsCancellationRequested)
            {
                failures.Add(sourceId + ": " + e.Code);
            }
        }

        var detail = failures.Count == 0 ? _manifest.Host : "all sources failed: [" + string.Join(", ", failures) + "]";
        throw new ReleaseSourceException(UpdateErrorCodes.FetchFailed, detail);
    }
}
