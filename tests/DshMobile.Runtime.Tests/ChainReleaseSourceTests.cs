#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     ADR-0044: the signed channel manifest is fetched through the configured GitHub source chain (ADR-0040) so a network
///     that blocks github.com can still verify updates through a prefix/mirror. Trust is unchanged: the caller verifies
///     the
///     detached signature over the returned bytes, and every candidate must stay https.
/// </summary>
public sealed class ChainReleaseSourceTests
{
    private static readonly Uri Canonical = new
        (
         "https://github.com/maiji1990/dsh_mobile/releases/download/channel-stable/release-manifest.json"
        );

    private static readonly ReleaseFiles Payload = new([1, 2, 3], [4, 5, 6]);

    private static SourceEndpoint Prefix(string id, string baseUrl, bool enabled = true, bool requiresAuth = false)
    {
        return new SourceEndpoint
            (
             id, id, SourceKind.GitHub, baseUrl, SourceRouteMode.PrefixProxy, Enabled: enabled,
             RequiresAuthentication: requiresAuth
            );
    }

    private static SourceEndpoint Official()
    {
        return new SourceEndpoint
            (
             "gh-official", "GitHub", SourceKind.GitHub, "https://github.com", SourceRouteMode.Direct, true
            );
    }

    private static ChainReleaseSource Build
    (
        ISourceChainProvider? chain,
        out List<string> requested,
        params string?[] failuresByPosition
    )
    {
        var calls = new List<string>();
        requested = calls;
        var index = 0;
        return new ChainReleaseSource
            (
             new HttpClient(),
             Canonical,
             chain,
             uri =>
             {
                 calls.Add(uri.AbsoluteUri);
                 var fail = failuresByPosition is { } failures && index < failures.Length ? failures[index] : null;
                 index++;
                 return new StubSource(failCode: fail);
             }
            );
    }

    [Fact]
    public async Task Candidates_ChainFirst_ThenOfficial()
    {
        var source = Build(new StubChain([Prefix("gh-proxy", "https://gh-proxy.com/"), Official()]), out _);

        var candidates = await source.CandidatesAsync(CancellationToken.None);

        Assert.Equal(2, candidates.Count);
        Assert.Equal("gh-proxy", candidates[0].SourceId);
        Assert.Equal
            (
             "https://gh-proxy.com/https://github.com/maiji1990/dsh_mobile/releases/download/channel-stable/release-manifest.json",
             candidates[0].Url.AbsoluteUri
            );
        Assert.Equal("gh-official", candidates[1].SourceId);
        Assert.Equal(Canonical.AbsoluteUri, candidates[1].Url.AbsoluteUri);
    }

    [Fact]
    public async Task Candidates_SkipDisabledAuthenticatedAndInsecure()
    {
        var source = Build
            (
             new StubChain
                 (
                  [
                      Prefix("disabled", "https://gh-proxy.com/", false),
                      Prefix("auth", "https://mirror.example/", requiresAuth: true),
                      Prefix("insecure", "http://192.168.1.9/")
                  ]
                 ),
             out _
            );

        var candidates = await source.CandidatesAsync(CancellationToken.None);

        var only = Assert.Single(candidates);
        Assert.Equal("gh-official", only.SourceId);
        Assert.Equal(Canonical.AbsoluteUri, only.Url.AbsoluteUri);
    }

    [Fact]
    public async Task Fetch_FallsThroughToNextSource()
    {
        var source = Build
            (
             new StubChain([Prefix("gh-proxy", "https://gh-proxy.com/"), Official()]),
             out var requested,
             "MANIFEST_FETCH_FAILED",
             null
            );

        var files = await source.FetchAsync(CancellationToken.None);

        Assert.Equal(Payload.Manifest, files.Manifest);
        Assert.Equal(Payload.Signature, files.Signature);
        Assert.Equal(2, requested.Count);
        Assert.StartsWith("https://gh-proxy.com/", requested[0], StringComparison.Ordinal);
        Assert.Equal(Canonical.AbsoluteUri, requested[1]);
    }

    [Fact]
    public async Task Fetch_AllSourcesFail_ReportsEverySource()
    {
        var source = Build
            (
             new StubChain([Prefix("gh-proxy", "https://gh-proxy.com/"), Official()]),
             out _,
             "MANIFEST_FETCH_FAILED",
             "MANIFEST_FETCH_FAILED"
            );

        var error = await Assert.ThrowsAsync<ReleaseSourceException>(() => source.FetchAsync(CancellationToken.None));

        Assert.Equal(UpdateErrorCodes.FetchFailed, error.Code);
        Assert.Contains("gh-proxy: MANIFEST_FETCH_FAILED", error.Message, StringComparison.Ordinal);
        Assert.Contains("gh-official: MANIFEST_FETCH_FAILED", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_ChainUnavailable_FallsBackToOfficial()
    {
        var source = Build(new StubChain([], true), out var requested, null);

        var files = await source.FetchAsync(CancellationToken.None);

        Assert.Equal(Payload.Manifest, files.Manifest);
        var only = Assert.Single(requested);
        Assert.Equal(Canonical.AbsoluteUri, only);
    }

    private sealed class StubChain(IReadOnlyList<SourceEndpoint> endpoints, bool throws = false) : ISourceChainProvider
    {
        public Task<IReadOnlyList<SourceEndpoint>> GetChainAsync(SourceKind kind, CancellationToken ct)
        {
            return throws
                       ? Task.FromException<IReadOnlyList<SourceEndpoint>>
                           (new InvalidOperationException("probe failed"))
                       : Task.FromResult(endpoints);
        }
    }

    private sealed class StubSource(ReleaseFiles? files = null, string? failCode = null) : IReleaseSource
    {
        public Task<ReleaseFiles> FetchAsync(CancellationToken ct)
        {
            return failCode is null
                       ? Task.FromResult(files ?? Payload)
                       : Task.FromException<ReleaseFiles>(new ReleaseSourceException(failCode, "stub failure"));
        }
    }
}
