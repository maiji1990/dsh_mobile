#region

using System.Globalization;

#endregion

namespace DshMobile.Core.Network;

/// <summary>
///     What a source serves: the npm registry (guest packages, plugin installs) or GitHub (release assets, git
///     remotes).
/// </summary>
public enum SourceKind
{
    Npm = 0,
    GitHub = 1
}

/// <summary>
///     How a source is addressed. The canonical URL is always the official one (<c>https://github.com/...</c>,
///     <c>https://registry.npmjs.org/...</c>); a route only says how to reach it.
/// </summary>
public enum SourceRouteMode
{
    /// <summary>The canonical URL, unchanged.</summary>
    Direct = 0,

    /// <summary>A prefix reverse proxy: <c>{base}/{canonical}</c> (ADR-0040 decision 2).</summary>
    PrefixProxy = 1,

    /// <summary>An independent mirror root: <c>{base}/{host}/{path}</c> (self-hosted storage / CDN).</summary>
    MirrorBase = 2
}

/// <summary>
///     One configurable source. <see cref="Id" /> is the persisted primary key and is never reused for a different source
///     (built-ins are fixed; custom sources use <c>custom-&lt;32 hex&gt;</c>).
/// </summary>
public sealed record SourceEndpoint
(
    string Id,
    string Name,
    SourceKind Kind,
    string BaseUrl,
    SourceRouteMode Mode,
    bool IsOfficial = false,
    bool IsBuiltIn = true,
    bool Enabled = true,
    bool RequiresAuthentication = false
)
{
    /// <summary>Last measured latency, used as the 0 ms fallback before the first probe of a start (ADR-0040 decision 4).</summary>
    public int? LastKnownLatencyMs { get; init; }
}

/// <summary>
///     Outcome of one probe. <see cref="ErrorCode" /> is a stable code (see <see cref="ProbeCodes" />), never a
///     message.
/// </summary>
public sealed record ProbeResult
(
    SourceEndpoint Endpoint,
    bool IsReachable,
    int LatencyMs,
    int? StatusCode,
    string? ErrorCode,
    DateTimeOffset ProbedAt
)
{
    /// <summary>Host that actually answered (after at most one redirect); diagnostics only, never a URL with credentials.</summary>
    public string? FinalHost { get; init; }

    public static ProbeResult Unreachable(SourceEndpoint endpoint, string code, DateTimeOffset at, int? status = null)
    {
        return new ProbeResult(endpoint, false, 0, status, code, at);
    }
}

/// <summary>Stable probe codes (ADR-0040 decision 3); shown as-is, never mapped to success.</summary>
public static class ProbeCodes
{
    public const string Ok = "OK";
    public const string Timeout = "PROBE_TIMEOUT";
    public const string Dns = "PROBE_DNS";
    public const string Tls = "PROBE_TLS_FAILED";
    public const string Connect = "PROBE_CONNECT";
    public const string Html = "PROBE_HTML_RESPONSE";
    public const string EmptyBody = "PROBE_EMPTY_BODY";
    public const string InsecureRedirect = "PROBE_REDIRECT_INSECURE";
    public const string TooManyRedirects = "PROBE_REDIRECT_LOOP";
    public const string Cancelled = "PROBE_CANCELLED";
    public const string Unrepresentable = "PROBE_ROUTE_UNREPRESENTABLE";
    public const string UnsupportedProxy = "NET_PROXY_UNSUPPORTED";
    public const string InvalidProxy = "NET_PROXY_INVALID";

    public static string Http(int status)
    {
        return "PROBE_HTTP_" + status.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
///     The ordered list of every enabled source of one kind (not just the winner): downloads fall through it when a
///     stream breaks (ADR-0040 decision 4). <see cref="Best" /> is only the first reachable entry.
/// </summary>
public sealed record RankedSourceSet
(
    SourceKind Kind,
    IReadOnlyList<ProbeResult> Ranked,
    DateTimeOffset UpdatedAt
)
{
    /// <summary>True when the answer came from the degraded path (probe still running / timed out).</summary>
    public bool IsDegraded { get; init; }

    public SourceEndpoint? Best => Ranked.FirstOrDefault(r => r.IsReachable)?.Endpoint;

    public int ReachableCount
    {
        get
        {
            var n = 0;
            foreach (var r in Ranked)
                if (r.IsReachable)
                    n++;

            return n;
        }
    }

    public static RankedSourceSet Empty(SourceKind kind, DateTimeOffset at)
    {
        return new RankedSourceSet(kind, [], at);
    }
}

/// <summary>Optional global HTTP/SOCKS proxy (ADR-0040 decision 7); loopback is always bypassed.</summary>
public sealed record NetworkProxyConfig(bool Enabled, string? Url = null)
{
    public static NetworkProxyConfig Disabled { get; } = new(false);

    /// <summary>The value is only meaningful when <see cref="Enabled" /> is true.</summary>
    public bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Url);
}

/// <summary>
///     Everything the network layer persists (<c>files/dshmobile-runtime/network-sources.json</c>, schema 1). It holds no
///     credentials; the proxy URL is user input and is validated by <see cref="SourceRoutingPolicy" />.
/// </summary>
public sealed record NetworkMirrorConfig
(
    bool AutoProbe,
    IReadOnlyList<SourceEndpoint> Npm,
    IReadOnlyList<SourceEndpoint> GitHub,
    NetworkProxyConfig? Proxy = null,
    string? PinnedNpm = null,
    string? PinnedGitHub = null,
    DateTimeOffset? LastProbeUtc = null,
    bool AllowInsecureLan = false
)
{
    public const int CurrentSchema = 1;

    /// <summary>
    ///     Built-in defaults: the official source plus the long-lived vendor npm mirrors; zero third-party GitHub
    ///     prefixes.
    /// </summary>
    public static NetworkMirrorConfig Default { get; } = new
        (
         true,
         BuiltInSources.Npm,
         BuiltInSources.GitHub
        );

    public IReadOnlyList<SourceEndpoint> Sources(SourceKind kind)
    {
        return kind == SourceKind.Npm ? Npm : GitHub;
    }

    public string? Pinned(SourceKind kind)
    {
        return kind == SourceKind.Npm ? PinnedNpm : PinnedGitHub;
    }
}

/// <summary>
///     The built-in source list (ADR-0040). npm presets are vendor-run and long-lived; GitHub ships the official direct
///     route only — third-party prefixes are opt-in user additions (<see cref="ExperimentalGitHubPrefixes" />), because
///     none of the measured public prefixes is stable (docs/native/NETWORK_ROUTING_BASELINE.md).
/// </summary>
public static class BuiltInSources
{
    public const string NpmOfficialId = "npm-official";
    public const string GitHubOfficialId = "gh-official";

    public static IReadOnlyList<SourceEndpoint> Npm { get; } =
        [
            new(NpmOfficialId, "npm 官方源", SourceKind.Npm, "https://registry.npmjs.org/", SourceRouteMode.Direct, true),
            new
                (
                 "npm-npmmirror", "npmmirror", SourceKind.Npm, "https://registry.npmmirror.com/", SourceRouteMode.Direct
                ),
            new("npm-tencent", "腾讯云", SourceKind.Npm, "https://mirrors.cloud.tencent.com/npm/", SourceRouteMode.Direct),
            new
                (
                 "npm-huawei", "华为云", SourceKind.Npm, "https://repo.huaweicloud.com/repository/npm/",
                 SourceRouteMode.Direct
                )
        ];

    public static IReadOnlyList<SourceEndpoint> GitHub { get; } =
        [
            new(GitHubOfficialId, "GitHub 官方直连", SourceKind.GitHub, "https://github.com/", SourceRouteMode.Direct, true)
        ];

    public static SourceEndpoint? Find(IReadOnlyList<SourceEndpoint> list, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var s in list)
            if (string.Equals(s.Id, id, StringComparison.Ordinal))
                return s;

        return null;
    }
}

/// <summary>
///     Third-party GitHub prefixes measured on 2026-11-29. They are <b>not</b> enabled by default and are never added
///     automatically: the UI offers them as an explicit, clearly labelled opt-in (ADR-0040 revision).
/// </summary>
public static class ExperimentalGitHubPrefixes
{
    public static IReadOnlyList<SourceEndpoint> All { get; } =
        [
            new
                (
                 "gh-prefix-gh-proxy", "gh-proxy.com（第三方，可能随时失效）", SourceKind.GitHub, "https://gh-proxy.com/",
                 SourceRouteMode.PrefixProxy, IsBuiltIn: false, Enabled: false
                ),
            new
                (
                 "gh-prefix-ghfast", "ghfast.top（第三方，可能随时失效）", SourceKind.GitHub, "https://ghfast.top/",
                 SourceRouteMode.PrefixProxy, IsBuiltIn: false, Enabled: false
                )
        ];
}
