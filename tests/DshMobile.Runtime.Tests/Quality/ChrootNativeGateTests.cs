using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DshMobile.Runtime.Tests.Quality;

/// <summary>Native/managed wire contract and both supported build paths (ADR-0057).</summary>
public sealed class ChrootNativeGateTests
{
    [Fact]
    public void BothAbis_ShipTheSeparatePieViaBothBuildPaths()
    {
        var project = XDocument.Load(Repo.PathOf("src", "DshMobile.Android", "DshMobile.Android.csproj"));
        var expected = Repo.Vectors("chroot.json").GetProperty("helper").GetString()!;
        foreach (var abi in new[] { "arm64-v8a", "x86_64" })
            Assert.Contains(project.Descendants("AndroidNativeLibrary"), item =>
                (string?)item.Attribute("Abi") == abi &&
                (string?)item.Attribute("Include") == $"$(DshNativeDir){abi}\\{expected}");

        foreach (var build in new[] { "build.sh", "build.ps1" })
        {
            var text = File.ReadAllText(Repo.PathOf("native", "dshmobile-native", build));
            Assert.Contains("dshm_chroot.c", text);
            Assert.Contains(expected, text);
            Assert.Contains("-fPIE", text);
            Assert.Contains("-pie", text);
            Assert.Contains("INTERP", text);
            Assert.Contains("max-page-size=16384", text);
        }
    }

    [Fact]
    public void NativeFrameAndErrors_MatchTheManagedVectors()
    {
        var vector = Repo.Vectors("chroot.json");
        var text = File.ReadAllText(Repo.PathOf("native", "dshmobile-native", "src", "dshm_chroot.c"));
        Assert.Contains($"#define MAX_FIELDS {vector.GetProperty("maxFields").GetInt32()}", text);
        Assert.Contains($"#define MAX_FRAME ({vector.GetProperty("maxBytes").GetInt32() / 1024} * 1024)", text);
        Assert.Contains($"#define PACKAGE \"{vector.GetProperty("package").GetString()}\"", text);
        var emitted = Regex.Matches(text, "fail\\(\"(CHROOT_[A-Z_]+)\"\\)", RegexOptions.CultureInvariant)
            .Select(item => item.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(vector.GetProperty("errors").EnumerateArray().Select(code => code.GetString()), emitted);
        Assert.Contains("\"CHROOT_READY\\n\"", text);
        Assert.Contains("\"CHROOT_STARTED\\n\"", text);
    }

    [Fact]
    public void NativeDataRoot_AcceptsOnlyTheRealAppDirectoryWhenUserZeroIsARelocatedSymlink()
    {
        // In an app's private mount namespace Android may expose /data/user/0 as a tmpfs symlink to /data/data
        // (Honor PTP-AN10 / Android 17). Opening only /data/user/0 with O_NOFOLLOW fails with ENOTDIR, so the
        // launcher must try the non-symlink /data/data for primary-user apps and still reject symlinked components.
        var text = File.ReadAllText(Repo.PathOf("native", "dshmobile-native", "src", "dshm_chroot.c"));
        var enter = text.IndexOf("static void enter(const char *pkg)", StringComparison.Ordinal);
        Assert.True(enter >= 0);
        var body = text[enter..text.IndexOf("static void drop(void)", StringComparison.Ordinal)];
        Assert.Contains("if (user == 0) profile = open(\"/data/data\", O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC);", body);
        var fallback = body.IndexOf("snprintf(prefix, sizeof(prefix), \"/data/user/%u\", user);", StringComparison.Ordinal);
        Assert.True(fallback > body.IndexOf("if (profile < 0) {", StringComparison.Ordinal));
        Assert.Contains("profile = open(prefix, O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC);", body);
        Assert.Contains("userdir = directory(profile, pkg, true);", body);
    }

    [Fact]
    public void Pairing_RequiresTrustedBuildAndALocalBoundedWindow()
    {
        var script = File.ReadAllText(Repo.PathOf("tooling", "adb-root-chroot.sh"));
        var hash = script.IndexOf("actual=$(sha256sum \"$helper\")", StringComparison.Ordinal);
        var compare = script.IndexOf("= \"$expected\" ] ||", StringComparison.Ordinal);
        var attach = script.IndexOf("\"$helper\" --attach \"$uid\" \"$pkg\" \"$pid\"", StringComparison.Ordinal);
        var executable = script.IndexOf("[ \"/proc/$pid/exe\" -ef \"$helper\" ] || continue", StringComparison.Ordinal);
        Assert.True(hash >= 0 && compare > hash && executable > compare && attach > executable);
        Assert.Contains("[ \"$duration\" -le 1800 ]", script);
        Assert.Contains("while [ \"$SECONDS\" -lt \"$end\" ]", script);
        Assert.DoesNotContain("setenforce", script);
        Assert.DoesNotContain("eval ", script);
    }
}
