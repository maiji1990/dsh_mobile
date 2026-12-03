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
            var floor = _store.Read(channel);
            if (!floor.Ok) return Fail(floor.Code, floor.Message);
            var installed = InstalledVersionsReader.Read
                (_layout, _options.AppVersion, _options.AppVersionCode);
            var r = await ReleaseDiscovery.CheckAsync
                                           (
                                            _sourceFor(channel), _trust, channel, installed, _options.DeviceAbi,
                                            floor.GeneratedAt, _time, ct
                                           )
                                          .ConfigureAwait(false);
            if (!r.Ok) return r;
            var accepted = _store.Accept(channel, r.Manifest!.GeneratedAt);
            return accepted.Ok ? r : Fail(accepted.Code, accepted.Message);
        }
        finally
        {
            _gate.Release();
        }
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
