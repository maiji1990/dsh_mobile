using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Plugins;
using System.Text;

namespace DshMobile.Runtime.Tests;

public sealed class WebMobileRevisionTests : IDisposable
{
    private readonly RuntimeLayout _layout = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), null, "lib");

    [Fact]
    public void ProbeAcceptsOnlyFixedFieldsAndSuccessfulExit()
    {
        var vectors = Repo.Vectors("web-guest-sandbox.json");
        Assert.True(vectors.GetArrayLength() >= 10);
        foreach (var row in vectors.EnumerateArray())
        {
            var line = "DSH_SANDBOX_V1 " + row[0].GetString();
            var result = GuestSandboxProbe.Parse(new(true, 0, "noise\n" + line + "\r\n", null));
            Assert.Equal(row[1].GetString(), result.Code);
            Assert.Equal("SANDBOX_UNKNOWN", GuestSandboxProbe.Parse(new(false, 1, line, null)).Code);
            Assert.Equal("SANDBOX_UNKNOWN", GuestSandboxProbe.Parse(new(true, 0, line + "\n" + line, null)).Code);
        }
        Assert.Contains("read-only", GuestSandboxProbe.Script);
        Assert.DoesNotContain("danger-full-access", GuestSandboxProbe.Script);
    }

    [Fact]
    public void OnlyAnAlreadyLandedDocumentSurvivesHealthLossInTheSameGeneration()
    {
        var vectors = Repo.Vectors("web-page-lifetime.json");
        Assert.Equal(8, vectors.GetArrayLength());
        foreach (var row in vectors.EnumerateArray())
        {
            var readiness = new WebReadiness(TimeProvider.System);
            var process = readiness.Begin();
            readiness.Rotate(process);
            readiness.Health(process, true, 200);
            var mounted = readiness.Read().Key;
            var landed = row[0].GetBoolean();
            if (landed) Assert.True(readiness.Page(mounted, false));
            readiness.Health(process, true, null);
            Assert.False(readiness.Read().CanIssue);
            Assert.False(readiness.Page(mounted, false));
            switch (row[1].GetString())
            {
                case "recover": readiness.Health(process, true, 200); break;
                case "error": readiness.Health(process, true, 503); break;
                case "rotate": readiness.Rotate(process); break;
                case "stop": readiness.End(); break;
                case "restart": readiness.Begin(); break;
                case "timeout": break;
                default: throw new InvalidDataException();
            }
            Assert.Equal(row[2].GetString(), readiness.Read().PageState(mounted, landed).ToString());
        }
    }

    [Theory]
    [InlineData("0.1.0")]
    [InlineData("0.2.2")]
    [InlineData("0.3.0")]
    [InlineData("0.3.1")]
    [InlineData("0.3.2")]
    [InlineData("0.4.0")]
    [InlineData("0.4.1")]
    [InlineData("0.4.2")]
    public void KnownPartialUpgradeIsRepairableButUnknownContentPreventsAnyWrites(string oldVersion)
    {
        Assert.True(ResponsivePlugin.Install(_layout));
        var dir = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(_layout), ResponsivePlugin.Package);
        var manifest = Path.Combine(dir, "package.json");
        var current = File.ReadAllText(manifest);
        var previous = current.Replace("0.4.3", oldVersion, StringComparison.Ordinal);
        Assert.NotEqual(previous, current);
        File.WriteAllText(manifest, previous);
        var extra = Path.Combine(dir, "user.txt");
        File.WriteAllText(extra, "user");
        Assert.False(ResponsivePlugin.Install(_layout));
        Assert.Equal(previous, File.ReadAllText(manifest));
        File.Delete(extra);
        Assert.True(ResponsivePlugin.Install(_layout));
        Assert.Equal(current, File.ReadAllText(manifest));
    }

    [Fact]
    public void PackageIsIdempotentAndUserEditsBlockActivation()
    {
        Assert.True(ResponsivePlugin.Install(_layout));
        Assert.True(ResponsivePlugin.Install(_layout));
        var dir = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(_layout), ResponsivePlugin.Package);
        var script = Path.Combine(dir, "client.js");
        File.WriteAllText(script, "owned by user");
        Assert.False(ResponsivePlugin.Install(_layout));
        Assert.Equal("owned by user", File.ReadAllText(script));
        Assert.False(File.Exists(GuestPluginService.WebProfilePatchFile(_layout)));
    }

    [Fact]
    public void UnknownFreeClientSkipsOnlyItsRuleAndStaleVariantIsRemoved()
    {
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var pkg = Path.Combine(modules, "dsh-opencode-free-models");
        Directory.CreateDirectory(Path.Combine(pkg, "lib"));
        File.WriteAllBytes(Path.Combine(pkg, "package.json"), new byte[1616]);
        File.WriteAllBytes(Path.Combine(pkg, "lib", "client.cjs"), new byte[79184]);
        Assert.False(ResponsivePlugin.HasKnownFreeClient(_layout));
        Assert.True(ResponsivePlugin.Install(_layout));
        var file = Path.Combine(modules, ResponsivePlugin.Package, "client.js");
        var standard = File.ReadAllBytes(file);
        var variant = ResponsivePlugin.FreeVariant(standard);
        Assert.Contains("const verifiedFreeModels = true;", Encoding.UTF8.GetString(variant));
        File.WriteAllBytes(file, variant);
        Assert.True(ResponsivePlugin.Install(_layout));
        Assert.Equal(standard, File.ReadAllBytes(file));
        File.WriteAllBytes(file, [..variant, 32]);
        Assert.False(ResponsivePlugin.Install(_layout));
        Assert.Equal(variant.Length + 1, new FileInfo(file).Length);
    }

    [Fact]
    public void ForeignRegistrationBlocksInstallation()
    {
        Directory.CreateDirectory(GuestPluginService.WebProfileHostDir(_layout));
        var file = GuestPluginService.WebProfilePatchFile(_layout);
        File.WriteAllText(file, "- id: " + ResponsivePlugin.Package);
        Assert.False(ResponsivePlugin.Install(_layout));
        Assert.Equal("- id: " + ResponsivePlugin.Package, File.ReadAllText(file));
    }

    [Fact]
    public void NoPatchOnNativeTrimmedOffOrUnreviewed()
    {
        var builder = new ProotCommandBuilder(_layout);
        foreach (var (web, trim, enable) in new[] { (false, false, true), (true, true, true), (true, false, false), (true, false, true) })
        {
            string? status = null;
            var argv = builder.DshCommand(false, trim, web, enable, code => status = code);
            Assert.DoesNotContain(ResponsivePlugin.Overlay, argv);
            Assert.Equal(web && !trim && enable ? "WEB_TOUCH_INCOMPATIBLE" : null, status);
        }
    }

    [Fact]
    public async Task RejectsModifiedOrDynamicBootResources()
    {
        var path = Path.Combine(_layout.LayerDir("dsh"), "node_modules", "@deepseek-ai", "dsh-web-frontend", "dist", "assets");
        Directory.CreateDirectory(path);
        await File.WriteAllBytesAsync(Path.Combine(path, "index-B-Ft6Qw2.css"), new byte[4242]);
        await File.WriteAllBytesAsync(Path.Combine(path, "index-am_p8ytg.css"), new byte[4365]);
        foreach (var (name, size) in new[]
        {
            ("index-DhwETCdw.js", 459556),
            ("index-BhM5BQUM.js", 460942),
            ("index-BXElyIaA.js", 464161)
        })
        {
            var doc = Encoding.UTF8.GetBytes($"<script type=\"module\" crossorigin src=\"./assets/{name}\"></script>" +
                "<script>globalThis[\"__DSH_BOOT__\"] = {};</script>");
            Assert.Empty(await PortalBootAsset.ScriptPolicyAsync(null, doc, default));
            Assert.Empty(await PortalBootAsset.ScriptPolicyAsync(_layout, doc, default));
            await File.WriteAllBytesAsync(Path.Combine(path, name), new byte[size]);
            Assert.Empty(await PortalBootAsset.ScriptPolicyAsync(_layout, doc, default));
        }
        foreach (var target in new[] { "/", "/api/", "/plugins/a", "/assets/index-B-Ft6Qw2.css", "/assets/index-am_p8ytg.css",
                     "/assets/index-B-Ft6Qw2.css?token=synthetic", "/assets/index-next.js", "/assets/../index-DhwETCdw.js" })
            Assert.Null(await PortalBootAsset.ReadAsync(_layout, target, default));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("\"old\"", false)]
    [InlineData("\"pin\"", true)]
    public async Task RevalidationUsesExactTagAndNoBodyOn304(string? tag, bool unchanged)
    {
        using var output = new MemoryStream();
        await new PortalBootAsset("text/css", "\"pin\"", "body"u8.ToArray()).SendAsync(output, tag, default);
        var text = Encoding.ASCII.GetString(output.ToArray());
        Assert.StartsWith(unchanged ? "HTTP/1.1 304 " : "HTTP/1.1 200 ", text);
        Assert.Contains("private, no-cache, must-revalidate", text);
        Assert.EndsWith(unchanged ? "\r\n\r\n" : "\r\n\r\nbody", text);
    }

    public void Dispose()
    {
        if (Directory.Exists(_layout.FilesDir)) Directory.Delete(_layout.FilesDir, true);
    }
}
