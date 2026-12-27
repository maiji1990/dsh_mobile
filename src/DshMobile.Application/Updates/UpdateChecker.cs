#region

using DshMobile.Runtime;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Application.Updates;

/// <summary>
///     Platform facts the checker needs: the app's own version (PackageInfo.VersionName), the device ABI and, when the
///     platform exposes it, the app's <c>versionCode</c> (ADR-0049) used to reject APK downgrades.
/// </summary>
public sealed record UpdateCheckOptions(string AppVersion, string DeviceAbi, long? AppVersionCode = null);

/// <summary>The version labels and the offer must come from the same read of the installed layers.</summary>
public sealed class UpdateSnapshot
{
    internal UpdateSnapshot(InstalledVersions installed, ReleaseDiscoveryResult? check)
    {
        Installed = installed;
        Check = check;
        if (check is { Ok: true, Release: not null }) Plan = UpdatePlanner.Plan(check.Choices);
    }

    public InstalledVersions Installed { get; }
    public ReleaseDiscoveryResult? Check { get; }
    public UpdatePlan? Plan { get; }

    /// <summary>Only the exact artifacts displayed in the native confirmation may be downloaded.</summary>
    public ReleaseDiscoveryResult? Confirm(UpdateSnapshot displayed, bool appOnly)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        if (Plan is null || displayed.Plan is not { } previous ||
            !string.Equals(Check?.Release?.Manifest.Channel, displayed.Check?.Release?.Manifest.Channel,
                StringComparison.Ordinal)) return null;

        var matches = appOnly
            ? Plan.App is not null && Plan.App == previous.App
            : Plan.HasLayerWork && Plan.Runtime == previous.Runtime && Plan.Dsh == previous.Dsh;
        return matches ? Check : null;
    }
}

/// <summary>
///     Read-only update check (vNext PR-02 on top of ADR-0022): installed versions → the channel's anti-replay floor →
///     <see cref="ReleaseDiscovery" /> (trust, fetch, verify, catalog) → record the accepted <c>generatedAt</c>. Downloads
///     nothing but the two manifest files, installs nothing. Every failure is returned with its stable code; a check whose
///     acceptance could not be recorded is a failure (its offers are withheld, the replay floor would be lost). Checks are
///     serialized.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RuntimeLayout _layout;
    private readonly UpdateCheckOptions _options;
    private readonly Func<string, IReleaseSource> _sourceFor;
    private readonly ReleaseAcceptanceStore _store;
    private readonly TimeProvider _time;
    private readonly ReleaseTrust _trust;
    private sealed record LastCheck(string Channel, ReleaseDiscoveryResult Result);
    private LastCheck? _last;

    /// <param name="layout">运行时目录布局。</param>
    /// <param name="trust">发布信任配置。</param>
    /// <param name="options">更新检查选项。</param>
    /// <param name="time">时间源（可测试）。</param>
    /// <param name="sourceFor">
    ///     The source of a channel's manifest; production: <see cref="HttpReleaseSource" /> on
    ///     <see cref="ReleaseEndpoints.ManifestUrl" />.
    /// </param>
    public UpdateChecker
    (
        RuntimeLayout layout,
        ReleaseTrust trust,
        Func<string, IReleaseSource> sourceFor,
        UpdateCheckOptions options,
        TimeProvider time
    )
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _trust = trust ?? throw new ArgumentNullException(nameof(trust));
        _sourceFor = sourceFor ?? throw new ArgumentNullException(nameof(sourceFor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _store = new ReleaseAcceptanceStore(layout);
    }

    public void Dispose()
    {
        _gate.Dispose();
    }

    public async Task<ReleaseDiscoveryResult> CheckAsync(string channel, CancellationToken ct)
    {
        if (!ReleaseEndpoints.IsChannel(channel))
            return Fail(RuntimeErrorCodes.BadRequest, $"unknown release channel '{channel}' (stable / preview)");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Publish inside the check lock so a late automatic check cannot overwrite a manual retry.
            // Cancellation or an exception must not leave the previous install action enabled.
            Volatile.Write(ref _last, null);
            var result = await DiscoverAsync(channel, ct).ConfigureAwait(false);
            Volatile.Write(ref _last, new LastCheck(channel, result));
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private InstalledVersions ReadInstalled() =>
        InstalledVersionsReader.Read(_layout, _options.AppVersion, _options.AppVersionCode);

    private async Task<ReleaseDiscoveryResult> DiscoverAsync(string channel, CancellationToken ct)
    {
        var floor = _store.Read(channel);
        if (!floor.Ok) return Fail(floor.Code, floor.Message);
        var check = await ReleaseDiscovery.CheckAsync(_sourceFor(channel), _trust, channel, ReadInstalled(),
            _options.DeviceAbi, floor.GeneratedAt, _time, ct).ConfigureAwait(false);
        if (!check.Ok) return check;
        var accepted = _store.Accept(channel, check.Release!.Manifest.GeneratedAt);
        // A silent check can overlap an import or rollback while fetching the signed manifest.
        return accepted.Ok ? Evaluate(check, ReadInstalled()) : Fail(accepted.Code, accepted.Message);
    }

    /// <summary>Re-evaluate the verified manifest locally after any import, rollback or online install.</summary>
    public UpdateSnapshot ReadCurrent(string channel)
    {
        var installed = ReadInstalled();
        var last = Volatile.Read(ref _last);
        if (last is null || !string.Equals(last.Channel, channel, StringComparison.Ordinal))
            return new UpdateSnapshot(installed, null);
        return new UpdateSnapshot(installed, last.Result.Ok ? Evaluate(last.Result, installed) : last.Result);
    }

    private ReleaseDiscoveryResult Evaluate(ReleaseDiscoveryResult check, InstalledVersions installed)
    {
        var manifest = check.Release!.Manifest;
        if (manifest.ExpiresAt <= _time.GetUtcNow())
            return Fail(UpdateErrorCodes.Expired, $"expired at {manifest.ExpiresAt:O}");
        return check with { Choices = ReleaseCatalog.Evaluate(manifest, installed, _options.DeviceAbi) };
    }

    private static ReleaseDiscoveryResult Fail(string code, string? message)
    {
        return new ReleaseDiscoveryResult(false, code, message, null, null, []);
    }

    /// <summary>One log line per row, plus the outcome; never "up to date" for a failed check.</summary>
    public static IEnumerable<string> Describe(string channel, ReleaseDiscoveryResult r)
    {
        if (!r.Ok)
        {
            yield return $"update check ({channel}) FAILED {r.Code}: {r.Message}";
            yield break;
        }

        yield return
            $"update check ({channel}): manifest {r.Manifest!.GeneratedAt:O} signed by {r.KeyId}, expires {r.Manifest.ExpiresAt:O}";
        foreach (var c in r.Choices)
        {
            var update = c.Update is { } u
                             ? $"update to {u.Version} ({u.Size / (1024 * 1024)} MiB, sha256 {u.Sha256[..12]}…)"
                             : "no applicable update";
            var blocked = c.Offers.Where(o => o.BlockedBy is not null).Select
                (o => $"{o.Artifact.Version}: {o.BlockedBy}").ToList();
            yield return
                $"  {c.Kind}: installed {c.Installed ?? "none"}; {c.Offers.Count} offer(s); {update}{(blocked.Count == 0 ? "" : "; blocked " + string.Join("; ", blocked))}";
        }
    }
}
