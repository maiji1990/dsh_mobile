using DshMobile.Runtime.Plugins;

namespace DshMobile.Runtime.Tests;

/// <summary>
/// ADR-0047：Host-only <c>@dshmobile/sdui-adapters</c> 运行时安装器。
/// 覆盖文件落盘、cordis 补丁追加、幂等与拒绝破坏非序列 YAML。
/// </summary>
public sealed class SduiAdaptersPluginInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"dshm-sdui-adapters-{Guid.NewGuid():N}");

    private RuntimeLayout Layout => new(
        Path.Combine(_root, "files"),
        Path.Combine(_root, "cache"),
        Path.Combine(_root, "native"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void EnsureInstalled_WritesEmbeddedPackageAndPatchEntry()
    {
        var layout = Layout;

        var result = SduiAdaptersPluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiAdaptersInstallStatus.InstalledRestartRequired, result.Status);
        Assert.True(result.Ok);
        Assert.Equal(RuntimeErrorCodes.Ok, result.Code);

        var directory = SduiAdaptersPluginInstaller.PackageDirectory(layout);
        Assert.Equal(
            Path.Combine(
                GuestPluginService.WebProfileHostDir(layout),
                "node_modules",
                "@dshmobile",
                "sdui-adapters"),
            directory);

        var packageJson = File.ReadAllText(Path.Combine(directory, "package.json"));
        Assert.Contains("\"name\": \"@dshmobile/sdui-adapters\"", packageJson, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"module\"", packageJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"dsh\"", packageJson, StringComparison.Ordinal); // Host-only：不得声明 client 面

        var indexJs = File.ReadAllText(Path.Combine(directory, "index.js"));
        Assert.Contains("dshmobileLiveSdui", indexJs, StringComparison.Ordinal);
        Assert.Contains("Remote(\"render\")", indexJs, StringComparison.Ordinal);
        Assert.Contains("Remote(\"dispatch\")", indexJs, StringComparison.Ordinal);
        Assert.Contains("supportsPackage", indexJs, StringComparison.Ordinal);
        Assert.Contains("namespaceFor", indexJs, StringComparison.Ordinal);

        // 原子写入不得残留临时文件。
        Assert.Empty(Directory.GetFiles(directory, "*.tmp-*"));

        var patch = File.ReadAllText(GuestPluginService.WebProfilePatchFile(layout));
        Assert.Equal(
            "- insert:\n    - id: dshmobile-sdui-adapters\n      name: '@dshmobile/sdui-adapters'\n      inject: [typert]\n",
            patch);
    }

    [Fact]
    public void EnsureInstalled_IsIdempotent()
    {
        var layout = Layout;
        Assert.Equal(
            SduiAdaptersInstallStatus.InstalledRestartRequired,
            SduiAdaptersPluginInstaller.EnsureInstalled(layout).Status);

        var second = SduiAdaptersPluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiAdaptersInstallStatus.UpToDate, second.Status);
        Assert.True(second.Ok);
        var patch = File.ReadAllText(GuestPluginService.WebProfilePatchFile(layout));
        Assert.Equal(1, patch.Split("id: dshmobile-sdui-adapters", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void EnsureInstalled_AppendsAdapterEntry_AndKeepsExistingDescribeEntry()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        const string existing =
            "# 用户自定义补丁\n" +
            "- insert:\n" +
            "    - id: dshmobile-sdui-describe\n" +
            "      name: '@dshmobile/sdui-describe'\n" +
            "      inject: [typert]\n";
        File.WriteAllText(patchFile, existing);

        var result = SduiAdaptersPluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiAdaptersInstallStatus.InstalledRestartRequired, result.Status);
        var patch = File.ReadAllText(patchFile);
        Assert.StartsWith(existing, patch, StringComparison.Ordinal);
        Assert.Contains("id: dshmobile-sdui-describe", patch, StringComparison.Ordinal);
        Assert.Contains("id: dshmobile-sdui-adapters", patch, StringComparison.Ordinal);
        Assert.Contains("name: '@dshmobile/sdui-adapters'", patch, StringComparison.Ordinal);
        Assert.Contains("inject: [typert]", patch, StringComparison.Ordinal);
        Assert.Equal(1, patch.Split("id: dshmobile-sdui-adapters", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void EnsureInstalled_RefusesToRewriteNonSequencePatchFile()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        const string mapping = "plugins:\n  - name: something\n";
        File.WriteAllText(patchFile, mapping);

        var result = SduiAdaptersPluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiAdaptersInstallStatus.Failed, result.Status);
        Assert.False(result.Ok);
        Assert.Equal(SduiAdaptersPluginInstaller.InstallFailedCode, result.Code);
        Assert.Equal(mapping, File.ReadAllText(patchFile));
    }
}
