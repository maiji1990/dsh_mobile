#region

using DshMobile.Core.Diagnostics;

#endregion

namespace DshMobile.Runtime.Diagnostics;

/// <summary>Where a diagnostic measurement ends. Timings with different endpoints are never added together.</summary>
public enum ExperimentEndpoint
{
    /// <summary>Host call until the guest process exits.</summary>
    Exit,

    /// <summary>Host call until the first HTTP status from the diagnostic Web profile.</summary>
    Web
}

/// <summary>
///     One fixed experiment variant. Everything is a code constant - the runner never accepts an argv, a command or a path
///     from the caller (docs/STARTUP_EXPERIMENTS.md).
/// </summary>
public sealed record StartupExperimentVariant
(
    string Id,
    string Experiment,
    ExperimentEndpoint Endpoint,
    string Program,
    IReadOnlyList<string> Arguments,
    bool IsolatedWorkspace = false,
    string CacheMode = "unknown",
    bool IncludeRegisteredOverlays = false,
    int TimeoutSeconds = 60,
    string? Marker = null,
    bool PreserveSymlinks = false,
    bool StartupFsCacheShim = false,
    bool ProotSkipCloseIntercept = false,
    bool ProotReadonlyPrefixCache = false
)
{
    public string Kind => Endpoint == ExperimentEndpoint.Exit ? ExperimentRecord.KindExit : ExperimentRecord.KindWeb;
}

/// <summary>
///     The E1-E4, E6 and E7 diagnostic catalogue. Ids are stable: the JSONL report and the docs key on them.
/// </summary>
public static class StartupExperiments
{
    public const string SuiteE1E2 = "E1E2";
    public const string SuiteE2 = "E2";
    public const string SuiteE2Config = "E2-3";
    public const string SuiteE3 = "E3";
    public const string SuiteE4 = "E4";
    public const string SuiteE6 = "E6";
    public const string SuiteE7 = "E7";

    /// <summary>ADR-0030：供 PRoot 只读前缀 dentry 缓存使用的不可变只读层前缀列表。</summary>
    public const string ProotReadonlyCachePrefixes = "/opt/dshapp/runtime:/usr/local";

    public const string Node = "/usr/local/bin/node";
    public const string True = "/bin/true";
    public const string Marker = "DSHM_NODE_READY";

    /// <summary>The fixed marker line of E1-2 / E1-3: a plain stdout line, no path, no environment, no token.</summary>
    public const string MarkerScript = "process.stdout.write(\"DSHM_NODE_READY\\n\")";

    private static readonly string[] DshEntry = ["--expose-internals", RuntimeConstants.GuestDshBin];

    public static IReadOnlyList<StartupExperimentVariant> All { get; } =
        [
            new("E1-0", "E1", ExperimentEndpoint.Exit, True, [], TimeoutSeconds: 30),
            new("E1-1", "E1", ExperimentEndpoint.Exit, Node, ["--version"], TimeoutSeconds: 30),
            new("E1-2", "E1", ExperimentEndpoint.Exit, Node, ["-e", MarkerScript], TimeoutSeconds: 30, Marker: Marker),
            new
                (
                 "E1-3", "E1", ExperimentEndpoint.Exit, Node,
                 ["--import", RuntimeConstants.LinkShimGuestPath, "-e", MarkerScript], TimeoutSeconds: 30,
                 Marker: Marker
                ),
            new("E2-0", "E2", ExperimentEndpoint.Exit, Node, ["-e", "0"], TimeoutSeconds: 30),
            new("E2-1", "E2", ExperimentEndpoint.Exit, Node, [.. DshEntry, "--version"], TimeoutSeconds: 120),
            new("E2-2", "E2", ExperimentEndpoint.Exit, Node, [.. DshEntry, "--help"], TimeoutSeconds: 120),
            new
                (
                 "E2-3", "E2", ExperimentEndpoint.Exit, Node,
                 [.. DshEntry, "--profile", RuntimeConstants.DshWebProfile, "--dump-config"], TimeoutSeconds: 180
                ),
            new("E3-P", "E3", ExperimentEndpoint.Web, Node, [], TimeoutSeconds: 120),
            new("E3-0", "E3", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120),
            new
                (
                 "E3-1", "E3", ExperimentEndpoint.Web, Node, [], true, IncludeRegisteredOverlays: true,
                 TimeoutSeconds: 120
                ),
            new("E4-A", "E4", ExperimentEndpoint.Web, Node, [], true, "off", TimeoutSeconds: 120),
            new("E4-B", "E4", ExperimentEndpoint.Web, Node, [], true, "cold", TimeoutSeconds: 120),
            new("E4-C", "E4", ExperimentEndpoint.Web, Node, [], true, "warm", TimeoutSeconds: 120),
            // E6：P0 启动优化配对对照（基线 / 仅 --preserve-symlinks / 仅只读 FS 缓存垫片 / 组合）。
            new("E6-0", "E6", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120),
            new("E6-1", "E6", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120, PreserveSymlinks: true),
            new("E6-2", "E6", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120, StartupFsCacheShim: true),
            new
                (
                 "E6-3", "E6", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120, PreserveSymlinks: true,
                 StartupFsCacheShim: true
                ),
            // E7：P1 PRoot 启动快路径配对对照（ADR-0030：新 PRoot 基线 / skip-close / ro-prefix-cache / P1 全开 / P1 + P0-2 垫片）。
            new("E7-0", "E7", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120),
            new
                (
                 "E7-1", "E7", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120,
                 ProotSkipCloseIntercept: true
                ),
            new
                (
                 "E7-2", "E7", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120,
                 ProotReadonlyPrefixCache: true
                ),
            new
                (
                 "E7-3", "E7", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120,
                 ProotSkipCloseIntercept: true, ProotReadonlyPrefixCache: true
                ),
            new
                (
                 "E7-4", "E7", ExperimentEndpoint.Web, Node, [], true, TimeoutSeconds: 120, StartupFsCacheShim: true,
                 ProotSkipCloseIntercept: true, ProotReadonlyPrefixCache: true
                )
        ];

    public static bool TryGet(string id, out StartupExperimentVariant variant)
    {
        foreach (var v in All)
            if (string.Equals(v.Id, id, StringComparison.Ordinal))
            {
                variant = v;
                return true;
            }

        variant = null!;
        return false;
    }

    public static IReadOnlyList<StartupExperimentVariant> For(string experiment)
    {
        return All.Where(v => string.Equals(v.Experiment, experiment, StringComparison.Ordinal)).ToList();
    }
}
