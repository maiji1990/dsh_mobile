namespace DshMobile.Runtime.Updates;

/// <summary>
///     What is installed now; null = not installed / unknown. <see cref="AppVersionCode" /> is the installed APK's
///     <c>versionCode</c> (ADR-0049), used to reject downgrades the display version alone cannot catch.
/// </summary>
public sealed record InstalledVersions
    (string App, string? Runtime, string? Node, string? Dsh, long? AppVersionCode = null)
{
    public string? Of(string kind)
    {
        return kind switch
               {
                   ReleaseKinds.App     => App,
                   ReleaseKinds.Runtime => Runtime,
                   ReleaseKinds.Node    => Node,
                   ReleaseKinds.Dsh     => Dsh,
                   _                    => null
               };
    }
}

/// <summary>An artifact as offered on this device, with the reason it cannot be applied (null = applicable).</summary>
public sealed record ReleaseOffer(ReleaseArtifact Artifact, string? BlockedBy);

/// <summary>
///     One row of the catalog: the installed version of a kind, every offer for this device's ABI (newest first), and the
///     newest applicable offer that is newer than what is installed (null = up to date or nothing applicable).
/// </summary>
public sealed record ReleaseChoice
    (string Kind, string? Installed, IReadOnlyList<ReleaseOffer> Offers, ReleaseArtifact? Update);

/// <summary>
///     Read-only version discovery over a verified manifest (ADR-0022): never downloads, installs or switches anything.
///     Constraints are evaluated against what is installed now: <c>minAppVersion</c> against the app, <c>requiresNode</c>
///     (<c>24.x</c> / exact) against the installed Node layer, ABI against the device. Runtime / Node / DSH / App are four
///     independent rows; picking a combination and installing it is a later slice (P0-06).
/// </summary>
public static class ReleaseCatalog
{
    public static IReadOnlyList<ReleaseChoice> Evaluate
        (ReleaseManifest manifest, InstalledVersions installed, string deviceAbi)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentException.ThrowIfNullOrEmpty(deviceAbi);
        var rows = new List<ReleaseChoice>();
        // 先评估 runtime 行：若本次存在可应用的 runtime 更新（或全新安装）且声明了 providesNode，
        // 则后续评估 dsh 行时允许使用该 Node 版本满足 requiresNode（ADR-0029 联合安装）。
        string? pendingRuntimeNode = null;
        foreach (var kind in ReleaseKinds.All)
        {
            var current = installed.Of(kind);
            var offers = manifest.Artifacts
                                 // ADR-0049：app 制品可为通用包（universal），runtime / node / dsh 仍严格按设备 ABI 匹配。
                                 .Where
                                      (a => a.Kind == kind && (kind == ReleaseKinds.App
                                                                   ? a.Abi == deviceAbi ||
                                                                     a.Abi == ReleaseAbis.Universal
                                                                   : a.Abi == deviceAbi))
                                 .OrderByDescending(a => a.Version, Comparer<string>.Create(Versions.Compare))
                                 // 同版本下精确 ABI 排在通用包之前；其他 kind 的次序保持稳定。
                                 .ThenByDescending(a => kind == ReleaseKinds.App && a.Abi == deviceAbi)
                                 .Select
                                      (a => new ReleaseOffer
                                           (
                                            a,
                                            BlockedBy
                                                (a, installed, kind == ReleaseKinds.Dsh ? pendingRuntimeNode : null)
                                           )
                                      )
                                 .ToList();
            var update = offers.FirstOrDefault
                                (o => o.BlockedBy is null && (current is null || Versions.IsNewer
                                                                  (o.Artifact.Version, current))
                                )
                              ?.Artifact;
            if (kind == ReleaseKinds.Runtime) pendingRuntimeNode = update?.ProvidesNode;
            rows.Add(new ReleaseChoice(kind, current, offers, update));
        }

        return rows;
    }

    private static string? BlockedBy(ReleaseArtifact a, InstalledVersions installed, string? pendingRuntimeNode = null)
    {
        // ADR-0049：清单 versionCode 不得回退；同版本或更旧都不给出可升级候选。
        if (a.Kind == ReleaseKinds.App && a.VersionCode is { } targetCode
                                      && installed.AppVersionCode is { } currentCode && targetCode <= currentCode)
            return $"versionCode {targetCode} is not newer than installed {currentCode}";
        if (a.MinAppVersion is { } min && Versions.Compare(installed.App, min) < 0)
            return $"needs app {min} or newer (installed {installed.App})";
        if (a.RequiresNode is { } node && !NodeMatches(node, installed.Node) && !NodeMatches(node, pendingRuntimeNode))
            return $"needs Node {node} (installed {installed.Node ?? "none"})";
        return null;
    }

    /// <summary><c>24.x</c> matches any 24.*; anything else must compare equal.</summary>
    internal static bool NodeMatches(string requirement, string? installed)
    {
        if (installed is null) return false;
        var v = installed.Trim().TrimStart('v');
        if (requirement.EndsWith(".x", StringComparison.Ordinal))
        {
            var major = requirement[..^2].TrimStart('v');
            return v == major || v.StartsWith(major + ".", StringComparison.Ordinal);
        }

        return Versions.Compare(v, requirement) == 0;
    }
}
