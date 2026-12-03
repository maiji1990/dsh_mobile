#region

using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     ADR-0023 / ADR-0049：永久包标识集中在一个文件，csproj 只导入不重复声明；versionCode 由
///     PackageIdentity.props 推导（正式版 / preview / rc 三种槽位），发布签名由 ReleaseSigning.props 强校验。
///     除 XML 契约外，还用临时 MSBuild 工程实际求值，避免只检查文本却算错版本号。
/// </summary>
public sealed class PackageIdentityTests
{
    private static readonly string Props = Repo.PathOf("src", "DshMobile.Android", "PackageIdentity.props");
    private static readonly string Csproj = Repo.PathOf("src", "DshMobile.Android", "DshMobile.Android.csproj");
    private static readonly string ReleaseSigningProps = Repo.PathOf("src", "DshMobile.Android", "ReleaseSigning.props");

    private static IEnumerable<XElement> Properties(string file, string name)
    {
        return XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == name);
    }

    [Fact]
    public void ApplicationId_IsThePermanentOne()
    {
        var id = Assert.Single(Properties(Props, "ApplicationId"));
        Assert.Equal("io.github.maiji1990.dshmobile", id.Value);
        Assert.DoesNotContain("dshbox", id.Value, StringComparison.OrdinalIgnoreCase); // AGENTS.md 规则 4
    }

    [Fact]
    public void Csproj_ImportsTheIdentity_AndDoesNotRedeclareIt()
    {
        Assert.Contains
            (
             XDocument.Load(Csproj).Root!.Elements().Where(e => e.Name.LocalName == "Import"),
             e => (string?)e.Attribute("Project") == "PackageIdentity.props"
            );
        foreach (var name in (string[])["ApplicationId", "ApplicationVersion", "ApplicationDisplayVersion"])
            Assert.Empty(Properties(Csproj, name));
    }

    [Fact]
    public void Csproj_ImportsReleaseSigning_ImmediatelyAfterPackageIdentity()
    {
        var imports = XDocument.Load(Csproj).Root!.Elements()
                              .Where(e => e.Name.LocalName == "Import")
                              .Select(e => (string?)e.Attribute("Project"))
                              .ToList();
        var identityIndex = imports.IndexOf("PackageIdentity.props");
        Assert.True(identityIndex >= 0, "csproj 必须导入 PackageIdentity.props");
        Assert.Equal("ReleaseSigning.props", imports[identityIndex + 1]);
    }

    [Fact]
    public void VersionCode_IsDerivedFromVersionAndSlot()
    {
        var code = Assert.Single(Properties(Props, "ApplicationVersion"));
        Assert.Contains("$(_DshVersionMajor)", code.Value, StringComparison.Ordinal);
        Assert.Contains("$(_DshVersionSlot)", code.Value, StringComparison.Ordinal);

        var stableSlot = Assert.Single
            (
             Properties(Props, "_DshVersionSlot"),
             e => ((string?)e.Attribute("Condition"))?.Contains("stable", StringComparison.Ordinal) == true
            );
        Assert.Contains("[MSBuild]::Add(90, $(DshVersionBuild))", stableSlot.Value, StringComparison.Ordinal);
        Assert.Matches
            (@"^\d{1,3}\.\d{1,2}\.\d{1,2}$", Assert.Single(Properties(Props, "ApplicationDisplayVersion")).Value);
    }

    [Fact]
    public void PackageIdentity_AllowsOverridesAndDeclaresAllThreeVersionForms()
    {
        var displayVersion = Assert.Single(Properties(Props, "ApplicationDisplayVersion"));
        Assert.Equal("'$(ApplicationDisplayVersion)' == ''", (string?)displayVersion.Attribute("Condition"));
        var build = Assert.Single(Properties(Props, "DshVersionBuild"));
        Assert.Equal("'$(DshVersionBuild)' == ''", (string?)build.Attribute("Condition"));

        var text = File.ReadAllText(Props);
        Assert.Contains(@"-preview\.([1-9]|[1-7][0-9])", text, StringComparison.Ordinal);
        Assert.Contains(@"-rc\.([1-9]|10)", text, StringComparison.Ordinal);
        Assert.Contains("_DshVersionValid", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseSigningProps_RejectsEveryMissingSigningInput()
    {
        var document = XDocument.Load(ReleaseSigningProps);
        var require = Assert.Single(Properties(ReleaseSigningProps, "DshRequireReleaseSigning"));
        Assert.Equal("false", require.Value);
        Assert.NotNull(require.Attribute("Condition"));

        var androidKeyStore = Assert.Single(Properties(ReleaseSigningProps, "AndroidKeyStore"));
        Assert.Equal("true", androidKeyStore.Value);
        Assert.Contains("DshRequireReleaseSigning", (string?)androidKeyStore.Attribute("Condition"));

        var target = Assert.Single(document.Descendants(), e => e.Name.LocalName == "Target");
        Assert.Equal("DshCheckReleaseSigning", (string?)target.Attribute("Name"));
        Assert.Equal("PrepareForBuild", (string?)target.Attribute("BeforeTargets"));
        Assert.Equal("'$(DshRequireReleaseSigning)' == 'true'", (string?)target.Attribute("Condition"));

        var errors = target.Elements().Where(e => e.Name.LocalName == "Error").ToList();
        Assert.True(errors.Count >= 5, $"必须为 keystore / alias / 两个密码 / 文件存在性分别报错，实际 {errors.Count} 条");
        foreach (var property in (string[])["AndroidSigningKeyStore", "AndroidSigningKeyAlias", "AndroidSigningStorePass", "AndroidSigningKeyPass"])
        {
            Assert.Contains
                (
                 errors,
                 e => ((string?)e.Attribute("Condition"))?.Contains($"'{property}'", StringComparison.Ordinal) == true
                 || ((string?)e.Attribute("Text"))?.Contains(property, StringComparison.Ordinal) == true
                );
        }
        Assert.Contains(errors, e => ((string?)e.Attribute("Text"))?.Contains("拒绝回退到调试签名", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void VersionCode_RulesMatchTheAdrForStablePreviewAndRc()
    {
        var cases = new (string? DisplayVersion, string? Build, string Expected)[]
        {
            (null, null, "10090"),
            ("0.1.0", "0", "10090"),
            ("0.1.0", "9", "10099"),
            ("0.1.1-preview.1", "0", "10101"),
            ("0.1.1-preview.79", "0", "10179"),
            ("0.1.1-rc.1", "0", "10180"),
            ("0.1.1-rc.10", "0", "10189"),
            ("0.1.1", "0", "10190"),
            ("0.1.1", "1", "10191"),
            ("0.1.2-preview.1", "0", "10201"),
        };

        foreach (var (displayVersion, build, expected) in cases)
        {
            var (exitCode, output) = RunIdentityCheck(displayVersion, build);
            Assert.True(exitCode == 0, $"{displayVersion ?? "<default>"} / {build ?? "<default>"}: {output}");
            var match = Regex.Match(output, @"versionCode (\d+)");
            Assert.True(match.Success, output);
            Assert.Equal(expected, match.Groups[1].Value);
        }
    }

    [Fact]
    public void InvalidVersions_FailInDshCheckPackageIdentity()
    {
        var cases = new (string DisplayVersion, string Build)[]
        {
            ("0.1.1-preview.0", "0"),
            ("0.1.1-preview.80", "0"),
            ("0.1.1-rc.0", "0"),
            ("0.1.1-rc.11", "0"),
            ("0.1.0", "10"),
            ("0.1.1-preview.1", "1"),
            ("0.1.1-rc.1", "1"),
            ("latest", "0"),
            ("0.1", "0"),
            ("1.2.3.4", "0"),
        };

        foreach (var (displayVersion, build) in cases)
        {
            var (exitCode, output) = RunIdentityCheck(displayVersion, build);
            Assert.NotEqual(0, exitCode);
            Assert.Contains("ApplicationDisplayVersion", output, StringComparison.Ordinal);
            Assert.Contains("ADR-0023", output, StringComparison.Ordinal);
        }
    }

    private static (int ExitCode, string Output) RunIdentityCheck(string? displayVersion, string? build)
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "dshm-package-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var projectPath = Path.Combine(tempDirectory, "identity.proj");
            new XElement
                (
                 "Project",
                 new XElement("Import", new XAttribute("Project", Props))
                )
               .Save(projectPath);

            var startInfo = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in (string[])["msbuild", projectPath, "-nologo", "-nodeReuse:false", "-t:DshCheckPackageIdentity"])
                startInfo.ArgumentList.Add(argument);
            if (displayVersion is not null) startInfo.ArgumentList.Add($"-p:ApplicationDisplayVersion={displayVersion}");
            if (build is not null) startInfo.ArgumentList.Add($"-p:DshVersionBuild={build}");

            using var process = Process.Start(startInfo)!;
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException($"dotnet msbuild 超时：{displayVersion} / {build}");
            }
            var output = (standardOutput.GetAwaiter().GetResult() + standardError.GetAwaiter().GetResult()).Trim();
            return (process.ExitCode, output);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }
}
