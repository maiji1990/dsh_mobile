#region

using DshMobile.Runtime.Plugins;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     ADR-0038 B2：Host-only <c>@dshmobile/sdui-describe</c> 运行时安装器。
///     覆盖文件落盘、cordis 补丁原子追加、幂等、保留既有条目与拒绝破坏非序列文件。
/// </summary>
public sealed class SduiDescribePluginInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine
        (
         Path.GetTempPath(),
         $"dshm-sdui-describe-{Guid.NewGuid():N}"
        );

    private RuntimeLayout Layout => new
        (
         Path.Combine(_root, "files"),
         Path.Combine(_root, "cache"),
         Path.Combine(_root, "native")
        );

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void WebPrimary_OnlyMasksExactManagedPackagesAndNeverChangesUserFiles()
    {
        var layout = Layout;
        var file = GuestPluginService.WebProfilePatchFile(layout);
        Assert.Null(WebPrimaryOverlay.Prepare(layout));
        SduiDescribePluginInstaller.EnsureInstalled(layout);
        SduiAdaptersPluginInstaller.EnsureInstalled(layout);
        var original = File.ReadAllBytes(file);
        var builder = new DshMobile.Runtime.Guest.ProotCommandBuilder(layout);
        var full = builder.DshCommand(webPrimary: true);
        Assert.Contains(WebPrimaryOverlay.GuestPath, full);
        Assert.DoesNotContain(WebPrimaryOverlay.GuestPath, builder.DshCommand());
        Assert.DoesNotContain(WebPrimaryOverlay.GuestPath, builder.DshCommand(trimmedWeb: true));
        Assert.Equal(full, builder.DshCommand(inPlaceRestart: true, webPrimary: true));
        var mask = WebPrimaryOverlay.HostPath(layout);
        Assert.Contains("dshmobile-sdui-describe", File.ReadAllText(mask));
        Assert.Contains("dshmobile-sdui-adapters", File.ReadAllText(mask));
        var user = Path.Combine(SduiDescribePluginInstaller.PackageDirectory(layout), "index.js");
        File.WriteAllText(user, "// user-owned");
        Assert.NotNull(WebPrimaryOverlay.Prepare(layout));
        Assert.DoesNotContain("dshmobile-sdui-describe", File.ReadAllText(mask));
        Assert.Equal("// user-owned", File.ReadAllText(user));
        Assert.Equal(original, File.ReadAllBytes(file));
        var formatted = File.ReadAllText(file).Replace("[typert]", "[ typert ]", StringComparison.Ordinal);
        File.WriteAllText(file, formatted);
        Assert.NotNull(WebPrimaryOverlay.Prepare(layout));
        Assert.Equal(formatted, File.ReadAllText(file));
        File.AppendAllText(file, "      config: { enabled: true }\n");
        Assert.Null(WebPrimaryOverlay.Prepare(layout));
        Assert.DoesNotContain(WebPrimaryOverlay.GuestPath, builder.DshCommand(webPrimary: true));
    }

    [Fact]
    public void EnsureInstalled_WritesEmbeddedPackageAndPatchEntry()
    {
        var layout = Layout;

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.InstalledRestartRequired, result.Status);
        Assert.True(result.Ok);
        Assert.Equal(RuntimeErrorCodes.Ok, result.Code);

        var directory = SduiDescribePluginInstaller.PackageDirectory(layout);
        Assert.Equal
            (
             Path.Combine
                 (
                  GuestPluginService.WebProfileHostDir(layout),
                  "node_modules",
                  "@dshmobile",
                  "sdui-describe"
                 ),
             directory
            );
        var packageJson = File.ReadAllText(Path.Combine(directory, "package.json"));
        Assert.Contains("\"name\": \"@dshmobile/sdui-describe\"", packageJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"dsh\"", packageJson, StringComparison.Ordinal); // Host-only：不得声明 client 面
        var indexJs = File.ReadAllText(Path.Combine(directory, "index.js"));
        Assert.Contains("sduiDescribe", indexJs, StringComparison.Ordinal);
        Assert.Contains("Remote(\"describe\")", indexJs, StringComparison.Ordinal);
        // 根因回归：Remote 调用上下文没有插件声明的 inject，读 this.ctx.typert 会抛
        // "cannot get property ... without inject" 并变成 gateway/internal。
        Assert.DoesNotContain("this.ctx?.typert", indexJs, StringComparison.Ordinal);
        Assert.Contains("registryOf", indexJs, StringComparison.Ordinal);

        var patch = File.ReadAllText(GuestPluginService.WebProfilePatchFile(layout));
        Assert.Equal
            (
             "- insert:\n    - id: dshmobile-sdui-describe\n      name: '@dshmobile/sdui-describe'\n      inject: [typert]\n",
             patch
            );
    }

    [Fact]
    public void EnsureInstalled_IsIdempotent()
    {
        var layout = Layout;
        Assert.Equal
            (
             SduiDescribeInstallStatus.InstalledRestartRequired,
             SduiDescribePluginInstaller.EnsureInstalled(layout).Status
            );

        var second = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.UpToDate, second.Status);
        var patch = File.ReadAllText(GuestPluginService.WebProfilePatchFile(layout));
        Assert.Equal(1, patch.Split("- insert:").Length - 1);
    }

    [Fact]
    public void EnsureInstalled_RewritesChangedFileAndKeepsExistingPatchEntries()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        File.WriteAllText
            (
             patchFile,
             "# user comment\n- id: existing-plugin\n  disabled: true\n- insert:\n    - id: another-plugin\n      name: 'another-plugin'\n"
            );
        var directory = SduiDescribePluginInstaller.PackageDirectory(layout);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "index.js"), "stale");

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.InstalledRestartRequired, result.Status);
        var patch = File.ReadAllText(patchFile);
        Assert.StartsWith("# user comment\n- id: existing-plugin\n  disabled: true\n", patch, StringComparison.Ordinal);
        Assert.Contains("- id: another-plugin", patch, StringComparison.Ordinal);
        Assert.Equal(1, patch.Split("id: dshmobile-sdui-describe").Length - 1);
        Assert.NotEqual("stale", File.ReadAllText(Path.Combine(directory, "index.js")));
    }


    [Fact]
    public void EnsureInstalled_UpgradesLegacyEntryWithTypertInject()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        File.WriteAllText
            (
             patchFile,
             "# user comment\n- insert:\n    - id: dshmobile-sdui-describe\n      name: '@dshmobile/sdui-describe'\n"
            );

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.InstalledRestartRequired, result.Status);
        var patch = File.ReadAllText(patchFile);
        Assert.Contains("inject: [typert]", patch, StringComparison.Ordinal);
        Assert.Equal(1, patch.Split("id: dshmobile-sdui-describe").Length - 1);
        Assert.StartsWith("# user comment\n- insert:\n", patch, StringComparison.Ordinal);

        // 第二次必须是 no-op，避免每次启动都要求重启 DSH。
        Assert.Equal(SduiDescribeInstallStatus.UpToDate, SduiDescribePluginInstaller.EnsureInstalled(layout).Status);
    }

    [Fact]
    public void EnsureInstalled_PreservesExistingInjectEntries()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        File.WriteAllText
            (
             patchFile,
             "- insert:\n    - id: dshmobile-sdui-describe\n      name: '@dshmobile/sdui-describe'\n      inject: [other, typert]\n"
            );

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.InstalledRestartRequired, result.Status);
        var patch = File.ReadAllText(patchFile);
        Assert.Contains("inject: [other, typert]", patch, StringComparison.Ordinal);
    }


    [Fact]
    public void EnsureInstalled_PatchOnlyUpgrade_StillRequiresRestart()
    {
        var layout = Layout;
        Assert.Equal
            (
             SduiDescribeInstallStatus.InstalledRestartRequired,
             SduiDescribePluginInstaller.EnsureInstalled(layout).Status
            );

        // 插件文件已是期望内容，只把补丁回退成旧版（缺 inject）：仍必须要求重启 DSH 才会生效。
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        File.WriteAllText
            (
             patchFile,
             "- insert:\n    - id: dshmobile-sdui-describe\n      name: '@dshmobile/sdui-describe'\n"
            );

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.InstalledRestartRequired, result.Status);
        Assert.Contains("inject: [typert]", File.ReadAllText(patchFile), StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureInstalled_RefusesToRewriteNonSequencePatchFile()
    {
        var layout = Layout;
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patchFile)!);
        const string mapping = "plugins:\n  - name: something\n";
        File.WriteAllText(patchFile, mapping);

        var result = SduiDescribePluginInstaller.EnsureInstalled(layout);

        Assert.Equal(SduiDescribeInstallStatus.Failed, result.Status);
        Assert.False(result.Ok);
        Assert.Equal(SduiDescribePluginInstaller.InstallFailedCode, result.Code);
        Assert.Equal(mapping, File.ReadAllText(patchFile));
    }

    [Fact]
    public void EmbeddedAssets_MatchRepositoryPluginSources()
    {
        var layout = Layout;
        Assert.Equal
            (
             SduiDescribeInstallStatus.InstalledRestartRequired,
             SduiDescribePluginInstaller.EnsureInstalled(layout).Status
            );

        var directory = SduiDescribePluginInstaller.PackageDirectory(layout);
        var repoDirectory = Repo.PathOf("runtime-bundle", "plugins", "dshmobile-sdui-describe");
        Assert.Equal
            (
             File.ReadAllText(Path.Combine(repoDirectory, "package.json")),
             File.ReadAllText(Path.Combine(directory, "package.json"))
            );
        Assert.Equal
            (
             File.ReadAllText(Path.Combine(repoDirectory, "index.js")),
             File.ReadAllText(Path.Combine(directory, "index.js"))
            );
    }
}
