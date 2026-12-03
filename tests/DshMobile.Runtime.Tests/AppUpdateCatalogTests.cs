#region

using DshMobile.Runtime.Updates;
using System.Text;
using System.Text.Json.Nodes;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     ADR-0049 决策 3：清单 <c>versionCode</c> 的严格解析、<c>abi: "universal"</c> 的 App 专用匹配、精确 ABI
///     优先、versionCode 防降级，以及 <see cref="UpdatePhases.HandedOff" /> 作为终态不被误结算为中断。
/// </summary>
public sealed class AppUpdateCatalogTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-appcatalog-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    private static JsonObject Artifact(string kind, string version, string abi = "arm64")
    {
        return new JsonObject
        {
            ["kind"] = kind,
            ["version"] = version,
            ["abi"] = abi,
            ["archive"] = $"{kind}-{version}.apk",
            ["url"] = $"https://github.com/maiji1990/dsh_mobile/releases/download/{kind}-{version}/{kind}-{version}.apk",
            ["sha256"] = new string('a', 64),
            ["size"] = 4096
        };
    }

    private static JsonObject AppArtifact
        (string version, string abi = ReleaseAbis.Universal, int? versionCode = null)
    {
        var artifact = Artifact(ReleaseKinds.App, version, abi);
        if (versionCode is not null) artifact["versionCode"] = versionCode.Value;
        return artifact;
    }

    private static ReleaseManifest Parsed(params JsonObject[] artifacts)
    {
        var manifest = new JsonObject
        {
            ["schema"] = 1,
            ["channel"] = "stable",
            ["generatedAt"] = "2026-11-16T00:00:00Z",
            ["expiresAt"] = "2026-12-16T00:00:00Z",
            ["artifacts"] = new JsonArray(artifacts.Select(a => (JsonNode)a).ToArray())
        };
        return ReleaseManifestParser.Parse(Encoding.UTF8.GetBytes(manifest.ToJsonString()));
    }

    private static ReleaseChoice AppChoice
        (ReleaseManifest manifest, string deviceAbi, string installedApp = "0.1.0", long? appVersionCode = null)
    {
        return ReleaseCatalog.Evaluate
            (manifest, new InstalledVersions(installedApp, null, null, null, appVersionCode), deviceAbi)
            .Single(r => r.Kind == ReleaseKinds.App);
    }

    // ------------------------------------------------------------------ versionCode strict parsing

    [Fact]
    public void VersionCode_PositiveInteger_IsParsed()
    {
        var artifact = Assert.Single(Parsed(AppArtifact("0.1.1", versionCode: 10190)).Artifacts);
        Assert.Equal(10190, artifact.VersionCode);
    }

    [Fact]
    public void VersionCode_AbsentOrExplicitNull_IsNull()
    {
        Assert.Null(Assert.Single(Parsed(AppArtifact("0.1.1")).Artifacts).VersionCode);

        var explicitNull = AppArtifact("0.1.1");
        explicitNull["versionCode"] = null;
        Assert.Null(Assert.Single(Parsed(explicitNull).Artifacts).VersionCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.5)]
    [InlineData("10190")]
    [InlineData(2147483648.0)]
    public void VersionCode_NotAPositiveInt32_IsSchemaInvalid(object invalidValue)
    {
        var artifact = AppArtifact("0.1.1");
        artifact["versionCode"] = JsonValue.Create(invalidValue);
        var exception = Assert.Throws<ReleaseManifestException>(() => Parsed(artifact));
        Assert.Contains("versionCode must be a positive integer", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ReleaseKinds.Runtime)]
    [InlineData(ReleaseKinds.Node)]
    [InlineData(ReleaseKinds.Dsh)]
    public void VersionCode_OnANonAppArtifact_IsRefused(string kind)
    {
        var artifact = Artifact(kind, "0.2.0");
        if (kind == ReleaseKinds.Dsh)
        {
            artifact["sourceRepo"] = "deepseek-ai/deepseek-harness";
            artifact["sourceTag"] = "dsh-v0.2.0";
            artifact["sourceCommit"] = new string('b', 40);
        }

        artifact["versionCode"] = 10190;
        var exception = Assert.Throws<ReleaseManifestException>(() => Parsed(artifact));
        Assert.Contains("only valid for app artifacts", exception.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ universal ABI

    [Theory]
    [InlineData("arm64")]
    [InlineData("x86_64")]
    public void UniversalAppArtifact_MatchesEveryDeviceAbi(string deviceAbi)
    {
        var choice = AppChoice(Parsed(AppArtifact("0.1.1", versionCode: 10190)), deviceAbi);
        Assert.Equal(ReleaseAbis.Universal, Assert.Single(choice.Offers).Artifact.Abi);
        Assert.Equal("0.1.1", choice.Update?.Version);
    }

    [Fact]
    public void UniversalAbi_DoesNotApplyToLayerArtifacts()
    {
        var runtime = Artifact(ReleaseKinds.Runtime, "0.2.0", ReleaseAbis.Universal);
        var choice = ReleaseCatalog.Evaluate
                (Parsed(runtime), new InstalledVersions("0.1.0", "0.1.0", null, null), "arm64")
            .Single(r => r.Kind == ReleaseKinds.Runtime);
        Assert.Empty(choice.Offers);
        Assert.Null(choice.Update);
    }

    [Fact]
    public void ExactAbi_IsPreferredOverUniversal_AtTheSameVersion()
    {
        var universal = AppArtifact("0.1.1", ReleaseAbis.Universal, 10190);
        var exact = AppArtifact("0.1.1", "arm64", 10190);
        var choice = AppChoice(Parsed(universal, exact), "arm64");
        Assert.Equal(["arm64", ReleaseAbis.Universal], choice.Offers.Select(o => o.Artifact.Abi));
        Assert.Equal("arm64", choice.Update?.Abi);
    }

    [Fact]
    public void ExactAbiForAnotherDevice_DoesNotMatch()
    {
        var x86Only = AppArtifact("0.1.1", "x86_64", 10190);
        var choice = AppChoice(Parsed(x86Only), "arm64");
        Assert.Empty(choice.Offers);
        Assert.Null(choice.Update);
    }

    // ------------------------------------------------------------------ versionCode anti-downgrade

    [Fact]
    public void NewerVersionCode_IsOffered()
    {
        var choice = AppChoice(Parsed(AppArtifact("0.1.1", versionCode: 10191)), "arm64", "0.1.0", 10190);
        Assert.Null(Assert.Single(choice.Offers).BlockedBy);
        Assert.Equal("0.1.1", choice.Update?.Version);
    }

    [Fact]
    public void InstalledVersionCode_BlocksSameOrOlderTarget_AndThePlannerExplainsIt()
    {
        var sameVersion = AppArtifact("0.1.0", versionCode: 10190);
        var newerVersionOlderCode = AppArtifact("0.1.1", versionCode: 10000);
        var choices = ReleaseCatalog.Evaluate
            (
             Parsed(sameVersion, newerVersionOlderCode),
             new InstalledVersions("0.1.0", null, null, null, 10190),
             "arm64"
            );
        var app = choices.Single(r => r.Kind == ReleaseKinds.App);
        Assert.All(app.Offers, offer => Assert.NotNull(offer.BlockedBy));
        Assert.Null(app.Update);

        var plan = UpdatePlanner.Plan(choices);
        Assert.Null(plan.App);
        Assert.False(plan.HasAppUpdate);
        // 与已装版本相同的 0.1.0 不算更新；版本更高但 versionCode 回退的 0.1.1 必须如实说明。
        Assert.Single(plan.Notes);
        Assert.Contains("app 0.1.1: versionCode 10000 is not newer than installed 10190", plan.Notes);
    }

    [Fact]
    public void UnknownInstalledVersionCode_DoesNotBlockByVersionCode()
    {
        var choice = AppChoice(Parsed(AppArtifact("0.1.1", versionCode: 10000)), "arm64", "0.1.0");
        Assert.Null(Assert.Single(choice.Offers).BlockedBy);
        Assert.Equal("0.1.1", choice.Update?.Version);
    }

    // ------------------------------------------------------------------ preview -> stable

    [Fact]
    public void PreviewToStable_OrdersBySemver_AndOffersStable()
    {
        Assert.True(Versions.IsNewer("0.1.1", "0.1.1-preview.1"));
        var preview = AppArtifact("0.1.1-preview.1", versionCode: 10101);
        var stable = AppArtifact("0.1.1", versionCode: 10190);
        var choice = AppChoice(Parsed(preview, stable), "arm64", "0.1.1-preview.1", 10101);
        Assert.Equal(["0.1.1", "0.1.1-preview.1"], choice.Offers.Select(o => o.Artifact.Version));
        Assert.Equal("0.1.1", choice.Update?.Version);
    }

    // ------------------------------------------------------------------ terminal phases

    [Fact]
    public void HandedOff_IsTerminal_AndIsNotSettledAsInterrupted()
    {
        var store = new UpdateStateStore(new RuntimeLayout(_dir, null, "/lib"));
        var handedOff = new UpdateState
            (UpdatePhases.HandedOff, ReleaseKinds.App, "0.1.1", new string('a', 64), "preview", Now, Now, null, null);
        store.Write(handedOff);

        Assert.True(UpdatePhases.IsTerminal(UpdatePhases.HandedOff));
        Assert.Null(store.SettleInterrupted(Now.AddMinutes(1)));
        Assert.Equal(handedOff, store.Read());

        // INSTALLING 尚未移交完成：进程若在此死亡，仍应如实结算为中断。
        store.Write(handedOff with { Phase = UpdatePhases.Installing });
        var settled = store.SettleInterrupted(Now.AddMinutes(2));
        Assert.Equal((UpdatePhases.Failed, UpdateTransactionCodes.Interrupted), (settled!.Phase, settled.Code));
    }
}
