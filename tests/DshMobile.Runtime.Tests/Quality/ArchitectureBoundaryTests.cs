#region

using System.Xml.Linq;

#endregion

namespace DshMobile.Runtime.Tests.Quality;

public sealed class ArchitectureBoundaryTests
{
    private static readonly string[] PureManagedProjects =
    [
        "src/DshMobile.Core",
        "src/DshMobile.Native",
        "src/DshMobile.Runtime",
        "src/DshMobile.Application"
    ];

    private static readonly string[] ForbiddenUiLayerTokens =
    [
        "ProotGuestProcess",
        "ProotSdkProcess",
        "Process.Start(",
        "ClientWebSocket",
        "JsonRpcLineTransport"
    ];

    [Fact]
    public void PureManagedProjects_TargetNet11AndHaveNoAndroidReferences()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        foreach (var projDir in PureManagedProjects)
        {
            var csproj = Directory.EnumerateFiles(Path.Combine(repoRoot, projDir), "*.csproj").Single();
            var doc = XDocument.Load(csproj);
            var tfm = doc.Descendants("TargetFramework").Single().Value;
            Assert.Equal("net11.0", tfm);

            var refs = doc.Descendants("PackageReference")
                          .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                          .Concat
                               (
                                doc.Descendants("ProjectReference").Select
                                    (e => e.Attribute("Include")?.Value ?? string.Empty)
                               )
                          .ToList();

            foreach (var r in refs)
            {
                Assert.DoesNotContain("Android", r, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Xamarin", r, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void AndroidUiScreens_DoNotReferenceLowLevelProcessOrTransportTypes()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        var uiDirs = new[]
        {
            "src/DshMobile.Android/Files",
            "src/DshMobile.Android/Remote",
            "src/DshMobile.Android/RuntimeUi",
            "src/DshMobile.Android/Ui",
            "src/DshMobile.Android/Portal",
            "src/DshMobile.Android/Terminal",
            "src/DshMobile.Android/Network",
            "src/DshMobile.Android/Automation"
        };

        var files = uiDirs.SelectMany(d => RepoLocator.EnumerateSourceFiles(d)).ToList();
        var mainActivity = Path.Combine(repoRoot, "src/DshMobile.Android/MainActivity.cs");
        if (File.Exists(mainActivity)) files.Add(mainActivity);
        var mainActivityLaunch = Path.Combine(repoRoot, "src/DshMobile.Android/MainActivity.Launch.cs");
        if (File.Exists(mainActivityLaunch)) files.Add(mainActivityLaunch);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenUiLayerTokens) Assert.DoesNotContain(token, text, StringComparison.Ordinal);
        }
    }
}
