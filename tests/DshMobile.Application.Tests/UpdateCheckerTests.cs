#region

using DshMobile.Application.Updates;
using DshMobile.Runtime;
using DshMobile.Runtime.Updates;
using Microsoft.Extensions.Time.Testing;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>
///     vNext PR-02: the read-only update check end to end (installed versions → anti-replay floor → fetch → verify →
///     catalog → record acceptance), with a throwaway Ed25519 key. Replays are refused across restarts; every failure
///     keeps
///     its stable code; nothing outside the host state directory is written.
/// </summary>
public sealed class UpdateCheckerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-update-").FullName;
    private readonly Ed25519PrivateKeyParameters _key;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));

    public UpdateCheckerTests()
    {
        var g = new Ed25519KeyPairGenerator();
        g.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        _key = (Ed25519PrivateKeyParameters)g.GenerateKeyPair().Private;
    }

    private RuntimeLayout Layout => new(Path.Combine(_dir, "files"), null, "/lib");

    private ReleaseTrust Trust => new([_key.GeneratePublicKey().GetEncoded()]);

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    private static byte[] Manifest(string channel, string generatedAt, string dshVersion = "0.2.2")
    {
        return Encoding.UTF8.GetBytes
            (
             $$"""
               {"schema":1,"channel":"{{channel}}","generatedAt":"{{generatedAt}}","expiresAt":"2026-12-16T00:00:00Z","artifacts":[
                 {"kind":"dsh","version":"{{dshVersion}}","abi":"arm64","archive":"dsh-{{dshVersion}}.tar.zst",
                  "url":"https://github.com/maiji1990/dsh_mobile/releases/download/dsh-{{dshVersion}}/dsh-{{dshVersion}}.tar.zst",
                  "sha256":"{{new string('c', 64)}}","size":1048576,"requiresNode":"24.x",
                  "sourceRepo":"deepseek-ai/deepseek-harness","sourceTag":"dsh-v{{dshVersion}}","sourceCommit":"{{new string('d', 40)}}"}]}
               """
            );
    }

    private ReleaseFiles Signed(byte[] manifest)
    {
        var message = Encoding.ASCII.GetBytes(ReleaseManifestVerifier.Domain).Concat(manifest).ToArray();
        var s = new Ed25519Signer();
        s.Init(true, _key);
        s.BlockUpdate(message, 0, message.Length);
        var keyId = ReleaseTrust.KeyId(_key.GeneratePublicKey().GetEncoded());
        var envelope =
            $$"""{"schema":1,"signatures":[{"alg":"ed25519","keyId":"{{keyId}}","sig":"{{Convert.ToBase64String(s.GenerateSignature())}}"}]}""";
        return new ReleaseFiles(manifest, Encoding.UTF8.GetBytes(envelope));
    }

    private UpdateChecker Checker(Func<string, IReleaseSource> sources, ReleaseTrust? trust = null)
    {
        return new UpdateChecker(Layout, trust ?? Trust, sources, new UpdateCheckOptions("0.1.0", "arm64"), _time);
    }

    private void InstallNode24AndDsh(string dsh) => SetInstalled("0.2.0", "24.19.0", dsh);

    private void SetInstalled(string runtime, string node, string dsh)
        => SetInstalled(Layout, runtime, node, dsh);

    private static void SetInstalled(RuntimeLayout layout, string runtime, string node, string dsh)
    {
        Directory.CreateDirectory(layout.RuntimeCurrentDir);
        File.WriteAllText
            (
             Path.Combine(layout.RuntimeCurrentDir, "runtime-profile.json"),
             $$$"""{"bundle":{"version":"{{{runtime}}}"},"layers":[{"name":"node","version":"{{{node}}}"}]}"""
            );
        Directory.CreateDirectory(Path.Combine(layout.LayerDir("dsh"), ".dshmobile"));
        File.WriteAllText(Path.Combine(layout.LayerDir("dsh"), ".dshmobile", "version"), dsh);
    }

    private static JsonDocument UpdateVectors() => JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "update-recheck.json")));

    [Fact]
    public async Task LaunchCheck_OffersAppAndLayersIndependently_WithoutInstallingEither()
    {
        using var vectors = UpdateVectors();
        var files = Signed(Encoding.UTF8.GetBytes(vectors.RootElement.GetProperty("manifest").GetRawText()));
        var cases = vectors.RootElement.GetProperty("launchChecks");
        Assert.Equal(5, cases.GetArrayLength());
        foreach (var row in cases.EnumerateArray())
        {
            var installed = row.GetProperty("layersInstalled").GetBoolean();
            var code = row.GetProperty("versionCode").GetInt32();
            var layout = new RuntimeLayout(Path.Combine(_dir, $"{code}-{installed}"), null, "/lib");
            if (installed) SetInstalled(layout, "0.2.5", "26.15.1", "0.4.0-rc.1");
            var source = new FakeSource(() => files);
            var options = new UpdateCheckOptions(row.GetProperty("app").GetString()!, "arm64", code);
            using var checker = new UpdateChecker(layout, Trust, _ => source, options, _time);
            var before = InstalledVersionsReader.Read(layout, options.AppVersion, code);
            var check = await checker.CheckAsync("preview", TestContext.Current.CancellationToken);
            Assert.True(check.Ok, check.Message);
            var snapshot = checker.ReadCurrent("preview");
            Assert.Equal(before, snapshot.Installed);
            Assert.Equal(1, source.Fetches);
            var plan = Assert.IsType<UpdatePlan>(snapshot.Plan);
            Assert.Equal(row.GetProperty("offerApp").GetBoolean(), plan.HasAppUpdate);
            Assert.Equal(row.GetProperty("offerLayers").GetBoolean(), plan.HasLayerWork);
            Assert.Equal(row.GetProperty("hasNotes").GetBoolean(), plan.Notes.Count > 0);
            Assert.Equal(plan.HasAppUpdate, snapshot.Confirm(snapshot, appOnly: true) is not null);
            Assert.Equal(plan.HasLayerWork, snapshot.Confirm(snapshot, appOnly: false) is not null);
            Assert.Null(checker.ReadCurrent("stable").Plan);
        }
    }

    [Fact]
    public async Task ImportAndRollback_ReevaluateLayersAndJointNodeRequirementWithoutAnotherFetch()
    {
        using var vectors = UpdateVectors();
        var files = Signed(Encoding.UTF8.GetBytes(vectors.RootElement.GetProperty("manifest").GetRawText()));
        var source = new FakeSource(() => files);
        // Version name alone would offer the app. Its code must also be checked on every refresh.
        using var checker = new UpdateChecker(Layout, Trust, _ => source,
            new UpdateCheckOptions("0.2.0-preview.9", "arm64", 20010), _time);
        Assert.Null(checker.ReadCurrent("preview").Check);
        var check = await checker.CheckAsync("preview", TestContext.Current.CancellationToken);
        Assert.True(check.Ok, check.Message);
        var displayed = checker.ReadCurrent("preview");
        Assert.True(displayed.Plan!.HasLayerWork);
        Assert.Null(checker.ReadCurrent("stable").Plan);
        var transitions = vectors.RootElement.GetProperty("transitions");
        Assert.True(transitions.GetArrayLength() >= 7);
        foreach (var row in transitions.EnumerateArray())
        {
            SetInstalled(row[0].GetString()!, row[1].GetString()!, row[2].GetString()!);
            var current = checker.ReadCurrent("preview");
            var plan = Assert.IsType<UpdatePlan>(current.Plan);
            Assert.Same(check.Release, current.Check!.Release);
            Assert.Equal(row[0].GetString(), current.Installed.Runtime);
            Assert.Equal(row[2].GetString(), current.Installed.Dsh);
            Assert.Equal(row[3].GetBoolean(), plan.Runtime is not null);
            Assert.Equal(row[4].GetBoolean(), plan.Dsh is not null);
            Assert.Null(plan.App);
            Assert.Equal(row[3].GetBoolean() && row[4].GetBoolean(),
                current.Confirm(displayed, appOnly: false) is not null);
        }
        Assert.Equal(1, source.Fetches);
    }

    [Fact]
    public async Task ImportDuringFetch_AndChangedOfferAfterConfirmation_UseTheCurrentSelection()
    {
        using var vectors = UpdateVectors();
        var content = vectors.RootElement.GetProperty("manifest").GetRawText();
        var source = new FakeSource(() =>
        {
            SetInstalled("0.2.5", "26.15.1", "0.4.0-rc.1");
            return Signed(Encoding.UTF8.GetBytes(content));
        });
        using var checker = Checker(_ => source);
        var result = await checker.CheckAsync("preview", TestContext.Current.CancellationToken);
        Assert.True(result.Ok, result.Message);
        Assert.False(UpdatePlanner.Plan(result.Choices).HasLayerWork);
        var original = checker.ReadCurrent("preview");
        Assert.True(original.Plan!.HasAppUpdate);
        Assert.NotNull(original.Confirm(original, appOnly: true));
        Assert.Null(original.Confirm(original, appOnly: false));
        content = content.Replace(new string('d', 64), new string('e', 64), StringComparison.Ordinal);
        Assert.True((await checker.CheckAsync("preview", TestContext.Current.CancellationToken)).Ok);
        var changed = checker.ReadCurrent("preview");
        Assert.True(changed.Plan!.HasAppUpdate);
        Assert.Null(changed.Confirm(original, appOnly: true));
        content = content.Replace("\"preview\"", "\"stable\"", StringComparison.Ordinal);
        Assert.True((await checker.CheckAsync("stable", TestContext.Current.CancellationToken)).Ok);
        Assert.Null(checker.ReadCurrent("stable").Confirm(changed, appOnly: true));
    }

    [Fact]
    public async Task FailedCheckOrExpiredManifest_NoLongerOffersOrConfirmsPreviousUpdate()
    {
        InstallNode24AndDsh("0.2.1");
        var fetchFails = false;
        var source = new FakeSource(() => fetchFails
            ? throw new ReleaseSourceException(UpdateErrorCodes.FetchFailed, "offline")
            : Signed(Manifest("preview", "2026-11-16T00:00:00Z")));
        using var checker = Checker(_ => source);
        var ct = TestContext.Current.CancellationToken;
        Assert.True((await checker.CheckAsync("preview", ct)).Ok);
        var before = checker.ReadCurrent("preview");
        Assert.True(before.Plan!.HasLayerWork);
        fetchFails = true;
        Assert.False((await checker.CheckAsync("preview", ct)).Ok);
        var failed = checker.ReadCurrent("preview");
        Assert.Equal(UpdateErrorCodes.FetchFailed, failed.Check!.Code);
        Assert.Null(failed.Plan);
        Assert.Null(failed.Confirm(before, appOnly: false));
        fetchFails = false;
        Assert.True((await checker.CheckAsync("preview", ct)).Ok);
        Assert.NotNull(checker.ReadCurrent("preview").Confirm(before, appOnly: false));
        _time.SetUtcNow(before.Check!.Manifest!.ExpiresAt);
        var expired = checker.ReadCurrent("preview");
        Assert.Equal(UpdateErrorCodes.Expired, expired.Check!.Code);
        Assert.Null(expired.Plan);
        Assert.Null(expired.Confirm(before, appOnly: false));
    }

    [Fact]
    public async Task VerifiedManifest_IsEvaluatedAgainstWhatIsInstalled_AndAccepted()
    {
        InstallNode24AndDsh("0.2.1-rc.5");
        var source = new FakeSource(() => Signed(Manifest("stable", "2026-11-16T00:00:00Z")));
        var r = await Checker(_ => source).CheckAsync("stable", CancellationToken.None);
        Assert.True(r.Ok, $"{r.Code} {r.Message}");
        var dsh = r.Choices.Single(c => c.Kind == ReleaseKinds.Dsh);
        Assert.Equal(("0.2.1-rc.5", "0.2.2"), (dsh.Installed, dsh.Update?.Version));
        Assert.Equal
            (
             new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero),
             new ReleaseAcceptanceStore(Layout).Read("stable").GeneratedAt
            );
        var lines = UpdateChecker.Describe("stable", r).ToList();
        Assert.Contains
            (
             lines, l => l.Contains("dsh: installed 0.2.1-rc.5; 1 offer(s); update to 0.2.2", StringComparison.Ordinal)
            );
        // Only the host state directory was written.
        Assert.Equal
            (
             [Path.Combine(Layout.HostStateDir, ReleaseAcceptanceStore.FileName)],
             Directory.EnumerateFiles(Layout.FilesDir, "*", SearchOption.AllDirectories).Where
                 (f => !f.StartsWith(Layout.RuntimeCurrentDir, StringComparison.Ordinal))
            );
    }

    [Fact]
    public async Task OlderManifest_IsARollback_EvenAfterARestart()
    {
        var current = Manifest("stable", "2026-11-16T00:00:00Z");
        var old = Manifest("stable", "2026-11-10T00:00:00Z", "0.2.1");
        var serve = current;
        var source = new FakeSource(() => Signed(serve));
        Assert.True((await Checker(_ => source).CheckAsync("stable", CancellationToken.None)).Ok);

        serve = old; // a validly signed but older manifest replayed by the host or a man in the middle
        var r = await Checker(_ => source).CheckAsync
                    ("stable", CancellationToken.None); // a new checker = an app restart
        Assert.Equal(UpdateErrorCodes.Rollback, r.Code);
        Assert.Empty(r.Choices);
        Assert.Equal
            (
             new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero),
             new ReleaseAcceptanceStore(Layout).Read("stable").GeneratedAt
            );

        serve = current; // the same manifest again is fine
        Assert.True((await Checker(_ => source).CheckAsync("stable", CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task ChannelsHaveIndependentFloors_AndAPreviewManifestCannotPassAsStable()
    {
        var preview = new FakeSource(() => Signed(Manifest("preview", "2026-11-16T06:00:00Z")));
        var checker = Checker(channel => preview);
        Assert.True((await checker.CheckAsync("preview", CancellationToken.None)).Ok);
        Assert.Equal
            (UpdateErrorCodes.ChannelMismatch, (await checker.CheckAsync("stable", CancellationToken.None)).Code);
        Assert.Null(new ReleaseAcceptanceStore(Layout).Read("stable").GeneratedAt);
    }

    [Fact]
    public async Task NoTrustedKey_IsReported_WithoutGoingOnline()
    {
        var source = new FakeSource(() => throw new InvalidOperationException("must not fetch"));
        var r = await Checker(_ => source, ReleaseTrust.FromBase64()).CheckAsync("stable", CancellationToken.None);
        Assert.Equal(UpdateErrorCodes.NoTrustedKeys, r.Code);
        Assert.Equal(0, source.Fetches);
        Assert.Equal
            (
             "update check (stable) FAILED UPDATE_NO_TRUSTED_KEYS: this build pins no release public key; online updates are unavailable",
             Assert.Single(UpdateChecker.Describe("stable", r))
            );
    }

    [Fact]
    public async Task UnreadableState_RefusesBeforeFetching_AndUnrecordableAcceptance_WithholdsTheOffers()
    {
        var source = new FakeSource(() => Signed(Manifest("stable", "2026-11-16T00:00:00Z")));
        Directory.CreateDirectory(Layout.HostStateDir);
        var state = Path.Combine(Layout.HostStateDir, ReleaseAcceptanceStore.FileName);
        File.WriteAllText(state, "garbage");
        var r = await Checker(_ => source).CheckAsync("stable", CancellationToken.None);
        Assert.Equal(UpdateErrorCodes.StateUnreadable, r.Code);
        Assert.Equal(0, source.Fetches);

        // A state path that cannot be written (a directory where the file should be).
        File.Delete(state);
        Directory.CreateDirectory(state);
        r = await Checker(_ => source).CheckAsync("stable", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains(r.Code, (string[])[UpdateErrorCodes.StateWriteFailed, UpdateErrorCodes.StateUnreadable]);
        Assert.Empty(r.Choices);
    }

    [Fact]
    public async Task TamperedOrExpiredManifests_KeepTheirCodes_AndRecordNothing()
    {
        var good = Signed(Manifest("stable", "2026-11-16T00:00:00Z"));
        var tampered = new ReleaseFiles(Manifest("stable", "2026-11-16T00:00:00Z", "6.6.6"), good.Signature);
        Assert.Equal
            (
             UpdateErrorCodes.SignatureInvalid,
             (await Checker(_ => new FakeSource(() => tampered)).CheckAsync("stable", CancellationToken.None)).Code
            );

        _time.SetUtcNow(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal
            (
             UpdateErrorCodes.Expired,
             (await Checker(_ => new FakeSource(() => good)).CheckAsync("stable", CancellationToken.None)).Code
            );
        Assert.False(File.Exists(Path.Combine(Layout.HostStateDir, ReleaseAcceptanceStore.FileName)));
    }

    [Fact]
    public async Task UnknownChannel_IsABadRequest()
    {
        var r = await Checker(_ => throw new InvalidOperationException()).CheckAsync("latest", CancellationToken.None);
        Assert.Equal(RuntimeErrorCodes.BadRequest, r.Code);
    }

    private sealed class FakeSource(Func<ReleaseFiles> files) : IReleaseSource
    {
        public int Fetches { get; private set; }

        public Task<ReleaseFiles> FetchAsync(CancellationToken ct)
        {
            Fetches++;
            return Task.FromResult(files());
        }
    }
}
