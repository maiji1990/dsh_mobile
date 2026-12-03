#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Guest;
using System.Text;

#endregion

namespace DshMobile.Runtime.Network;

/// <summary>Host and guest paths of the managed npm / git configuration (ADR-0040 decision 6).</summary>
public static class GuestNetworkPaths
{
    /// <summary>Guest view of <see cref="HostDir" /> (the workspace is bound at <c>/root/projects</c>).</summary>
    public const string GuestDir = "/root/projects/.dsh/dshmobile/network";

    private const string NpmrcName = "npmrc";
    private const string GitConfigName = "gitconfig";

    public static string NpmrcGuestPath => GuestDir + "/" + NpmrcName;
    public static string GitConfigGuestPath => GuestDir + "/" + GitConfigName;

    /// <summary>Host directory under <c>user-data</c>; nothing is written into the runtime layers.</summary>
    public static string HostDir(RuntimeLayout layout)
    {
        return Path.Combine(layout.UserDataDir, ".dsh", "dshmobile", "network");
    }

    public static string NpmrcHostPath(RuntimeLayout layout)
    {
        return Path.Combine(HostDir(layout), NpmrcName);
    }

    public static string GitConfigHostPath(RuntimeLayout layout)
    {
        return Path.Combine(HostDir(layout), GitConfigName);
    }

    /// <summary>The installed rootfs (layered base, else a legacy single rootfs), or null when nothing is installed.</summary>
    public static string? Rootfs(RuntimeLayout layout)
    {
        var baseLayer = Path.Combine(layout.RuntimeCurrentDir, "base");
        if (Directory.Exists(baseLayer)) return baseLayer;
        var legacy = Path.Combine(layout.RuntimeCurrentDir, "debian");
        return Directory.Exists(legacy) ? legacy : null;
    }

    /// <summary>The guest's own <c>~/.npmrc</c> exists: the user owns the registry for pnpm, so we must not replace it.</summary>
    public static bool UserNpmrcPresent(RuntimeLayout layout)
    {
        return Rootfs(layout) is { } rootfs && File.Exists(Path.Combine(rootfs, "root", ".npmrc"));
    }
}

/// <summary>
///     The guest-side view of the network configuration, translated into environment variables at PRoot start. It carries
///     only paths and a registry URL (no credentials); the values live in the managed files and are hot-swappable except
///     for the pnpm snapshot described in ADR-0040 decision 6.
/// </summary>
public sealed record GuestNetworkEnvironment
(
    string NpmrcGuestPath,
    string GitConfigGuestPath,
    bool UserNpmrcPresent,
    string? NpmRegistrySnapshot,
    NetworkProxyConfig? Proxy
)
{
    /// <summary>
    ///     Environment entries to merge into the DSH / terminal process.
    ///     <list type="bullet">
    ///         <item>
    ///             git: <c>GIT_CONFIG_SYSTEM</c> points at the managed file (system-level, so <c>~/.gitconfig</c> still
    ///             wins);
    ///         </item>
    ///         <item>
    ///             npm: without a user <c>~/.npmrc</c>, <c>npm_config_userconfig</c> points at the managed file — both npm and
    ///             pnpm read it and stay hot; with one, npm uses <c>NPM_CONFIG_GLOBALCONFIG</c> and pnpm gets the registry
    ///             snapshot
    ///             (a pnpm change needs a DSH restart, ADR-0040 revision);
    ///         </item>
    ///         <item>proxy: both cases plus lowercase aliases; loopback is always excluded and never configurable.</item>
    ///     </list>
    /// </summary>
    public IReadOnlyDictionary<string, string> Build()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_SYSTEM"] = GitConfigGuestPath
        };
        if (UserNpmrcPresent)
        {
            env["NPM_CONFIG_GLOBALCONFIG"] = NpmrcGuestPath;
            if (!string.IsNullOrWhiteSpace(NpmRegistrySnapshot)) env["npm_config_registry"] = NpmRegistrySnapshot;
        }
        else
        {
            env["npm_config_userconfig"] = NpmrcGuestPath;
        }

        if (Proxy is { IsActive: true, Url: { } proxyUrl })
        {
            env["HTTP_PROXY"] = proxyUrl;
            env["HTTPS_PROXY"] = proxyUrl;
            env["http_proxy"] = proxyUrl;
            env["https_proxy"] = proxyUrl;
            const string loopback = "127.0.0.1,localhost,::1";
            env["NO_PROXY"] = loopback;
            env["no_proxy"] = loopback;
        }

        return env;
    }
}

/// <summary>Outcome of a guest network sync; <see cref="Environment" /> is null only when the caller passed none.</summary>
public sealed record GuestNetworkSyncResult
(
    string? Code,
    int FilesWritten,
    string NpmRegistry,
    string GitMode,
    GuestNetworkEnvironment Environment
);

/// <summary>
///     Writes the managed npm / git configuration into <c>user-data</c> (ADR-0040 decision 6): npm gets
///     <c>registry=&lt;chosen&gt;/</c>, git gets an <c>insteadOf</c> prefix or an empty file for direct. Files are written
///     atomically and only when their bytes change; a failure returns a stable code and never throws.
/// </summary>
public static class GuestNetworkConfigSync
{
    public const string WriteFailed = "GUEST_SYNC_WRITE_FAILED";

    /// <summary>Selects the endpoints and rewrites the managed files. Never throws.</summary>
    public static GuestNetworkSyncResult Sync
    (
        RuntimeLayout layout,
        NetworkMirrorConfig config,
        SourceEndpoint? npmEndpoint = null,
        SourceEndpoint? gitHubEndpoint = null
    )
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(config);
        var npm = npmEndpoint ?? Choose(config, SourceKind.Npm);
        var gitHub = gitHubEndpoint ?? Choose(config, SourceKind.GitHub);
        var registry = RegistryUrl(npm);
        var gitMode = GitMode(gitHub);
        var userNpmrc = GuestNetworkPaths.UserNpmrcPresent(layout);

        var written = 0;
        string? code = null;
        try
        {
            if (WriteText(GuestNetworkPaths.NpmrcHostPath(layout), NpmrcText(registry))) written++;
            if (WriteText
                    (GuestNetworkPaths.GitConfigHostPath(layout), GitConfigText(layout, gitHub, gitMode)))
                written++;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            code = WriteFailed + ": " + e.Message;
        }

        var environment = new GuestNetworkEnvironment
            (
             GuestNetworkPaths.NpmrcGuestPath,
             GuestNetworkPaths.GitConfigGuestPath,
             userNpmrc,
             userNpmrc ? registry : null,
             config.Proxy
            );
        return new GuestNetworkSyncResult(code, written, registry, gitMode, environment);
    }

    /// <summary>Chooses the endpoint the sync should write: explicit, pinned (manual mode), else fastest known / official.</summary>
    private static SourceEndpoint? Choose(NetworkMirrorConfig config, SourceKind kind)
    {
        var list = config.Sources(kind);
        if (!config.AutoProbe && BuiltInSources.Find(list, config.Pinned(kind)) is { } pinned && pinned.Enabled)
            return pinned;
        SourceEndpoint? best = null;
        foreach (var endpoint in list)
        {
            if (!endpoint.Enabled || (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct))
                continue;
            if (best is null || Better(endpoint, best)) best = endpoint;
        }

        return best;
    }

    private static bool Better(SourceEndpoint candidate, SourceEndpoint current)
    {
        var candidateLatency = candidate.LastKnownLatencyMs ?? int.MaxValue;
        var currentLatency = current.LastKnownLatencyMs ?? int.MaxValue;
        if (candidateLatency != currentLatency) return candidateLatency < currentLatency;
        if (candidate.IsOfficial != current.IsOfficial) return candidate.IsOfficial;
        return string.CompareOrdinal(candidate.Id, current.Id) < 0;
    }

    /// <summary>The registry URL npm should use (a source base is a registry root; always ends with one slash).</summary>
    private static string RegistryUrl(SourceEndpoint? endpoint)
    {
        return (endpoint?.BaseUrl ?? BuiltInSources.Npm[0].BaseUrl).TrimEnd('/') + "/";
    }

    public static string GitMode(SourceEndpoint? endpoint)
    {
        return endpoint?.Mode switch
               {
                   SourceRouteMode.PrefixProxy => "prefix",
                   SourceRouteMode.MirrorBase  => "mirror",
                   _                           => "direct"
               };
    }

    private static string NpmrcText(string registry)
    {
        return "# Managed by DSH Mobile (do not edit; user overrides belong in ~/.npmrc)\nregistry=" + registry + "\n";
    }

    /// <summary>
    ///     Empty for a direct GitHub route; otherwise a system-level <c>insteadOf</c>. The original
    ///     <c>/etc/gitconfig</c> is included first when the base layer has one, so replacing GIT_CONFIG_SYSTEM loses nothing.
    /// </summary>
    private static string GitConfigText(RuntimeLayout layout, SourceEndpoint? endpoint, string? mode = null)
    {
        var text = new StringBuilder();
        if (GuestNetworkPaths.Rootfs(layout) is { } rootfs && File.Exists(Path.Combine(rootfs, "etc", "gitconfig")))
            text.Append("[include]\n\tpath = /etc/gitconfig\n");
        mode ??= GitMode(endpoint);
        if (endpoint is not null && mode is "prefix" or "mirror")
        {
            var baseUrl = endpoint.BaseUrl.TrimEnd('/') + "/";
            var routed = mode == "prefix"
                             ? baseUrl + "https://github.com/"
                             : baseUrl + "github.com/";
            text.Append("[url \"").Append(routed).Append("\"]\n\tinsteadOf = https://github.com/\n");
        }

        return text.ToString();
    }

    private static bool WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return GuestAssetProvisioner.WriteIfDifferent(path, Encoding.UTF8.GetBytes(content));
    }
}

/// <summary>Best-effort startup hook: reads the persisted config, syncs the files and returns the guest environment.</summary>
public static class GuestNetworkBootstrap
{
    /// <summary>Null when the sync failed; the app then starts DSH with the default environment (still direct).</summary>
    public static GuestNetworkEnvironment? Start(RuntimeLayout layout, NetworkMirrorConfig? config = null)
    {
        try
        {
            var effective = config ?? new SourceConfigStore(layout).Read().Config;
            var result = GuestNetworkConfigSync.Sync(layout, effective);
            return result.Code is null ? result.Environment : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
