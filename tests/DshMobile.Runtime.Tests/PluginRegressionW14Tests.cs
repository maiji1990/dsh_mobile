using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Plugins;
using System.Text;
using System.Text.Json;

namespace DshMobile.Runtime.Tests;

/// <summary>
///     W14 插件回归测试：覆盖隔离插件完整生命周期、损坏或超大清单的兄弟插件隔离、
///     未知版本或篡改第三方免费客户端不触发专项规则，以及关闭移动端增强时对官方与用户配置的零改动保护。
/// </summary>
public sealed class PluginRegressionW14Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-w14-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private RuntimeLayout CreateLayout()
    {
        return new RuntimeLayout
            (
             Path.Combine(_dir, "files"),
             Path.Combine(_dir, "cache"),
             Path.Combine(_dir, "native")
            );
    }

    /// <summary>
    ///     基于临时目录的内存桩商店：响应受控插件命令并真实读写 web profile 的 node_modules。
    /// </summary>
    private sealed class StubPluginStore
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private readonly RuntimeLayout _layout;

        public StubPluginStore(RuntimeLayout layout)
        {
            _layout = layout;
        }

        private string NodeModulesDir => GuestPluginService.WebProfileNodeModulesHostDir(_layout);

        public Task<GuestProcessResult> RunAsync
            (string command, GuestExecutionOptions options, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (command.Contains("'plugin' '--profile' 'web' 'list'", StringComparison.Ordinal))
                return Task.FromResult(HandleList());
            if (command.Contains("'plugin' '--profile' 'web' 'add'", StringComparison.Ordinal))
                return Task.FromResult(HandleAdd(ExtractOperand(command, "'add' '")));
            if (command.Contains("'plugin' '--profile' 'web' 'remove'", StringComparison.Ordinal))
                return Task.FromResult(HandleRemove(ExtractOperand(command, "'remove' '")));
            return Task.FromResult(new GuestProcessResult(false, 1, string.Empty, "unsupported stub command"));
        }

        private static string ExtractOperand(string command, string marker)
        {
            var markerIndex = command.IndexOf(marker, StringComparison.Ordinal);
            if (markerIndex < 0) return string.Empty;
            var start = markerIndex + marker.Length;
            var end = command.IndexOf('\'', start);
            return end < 0 ? string.Empty : command[start..end];
        }

        private static (string Name, string Version) SplitSpec(string spec)
        {
            var at = spec.LastIndexOf('@');
            if (at > 0) return (spec[..at], spec[(at + 1)..]);
            return (spec, "0.0.0");
        }

        private GuestProcessResult HandleAdd(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
                return new GuestProcessResult(false, 1, string.Empty, "missing package spec");
            var (name, version) = SplitSpec(spec);
            var packageDir = Path.Combine
                (NodeModulesDir, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(packageDir);
            var manifest = $$"""
                             {
                               "name": "{{name}}",
                               "version": "{{version}}",
                               "description": "示例插件描述",
                               "dsh": {
                                 "bundle": { "patch": "./cordis.patch.yml" }
                               }
                             }
                             """;
            File.WriteAllText(Path.Combine(packageDir, "package.json"), manifest, Utf8NoBom);
            File.WriteAllText
                (Path.Combine(packageDir, "README.md"), $"# {name}\n\n示例插件说明。", Utf8NoBom);
            return new GuestProcessResult(true, 0, "added", null);
        }

        private GuestProcessResult HandleRemove(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName))
                return new GuestProcessResult(false, 1, string.Empty, "missing package name");
            var packageDir = Path.Combine
                (NodeModulesDir, packageName.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(packageDir)) Directory.Delete(packageDir, true);
            return new GuestProcessResult(true, 0, "removed", null);
        }

        private GuestProcessResult HandleList()
        {
            var dependencies = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (Directory.Exists(NodeModulesDir))
                foreach (var directory in Directory.EnumerateDirectories(NodeModulesDir))
                {
                    var name = Path.GetFileName(directory);
                    if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                    var version = "0.0.0";
                    var manifestPath = Path.Combine(directory, "package.json");
                    if (File.Exists(manifestPath))
                        try
                        {
                            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                                document.RootElement.TryGetProperty("version", out var versionElement) &&
                                versionElement.ValueKind == JsonValueKind.String)
                                version = versionElement.GetString() ?? version;
                        }
                        catch (JsonException)
                        {
                            // 损坏的清单不影响同目录其他包的列表输出。
                        }

                    dependencies[name] = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["version"] = version
                    };
                }

            var payload = new[] { new { name = "web-profile", dependencies } };
            return new GuestProcessResult(true, 0, JsonSerializer.Serialize(payload), null);
        }
    }

    [Fact]
    public async Task IsolatedPluginLifecycle_InstallEnableConfigureDisableReEnableUpgradeAndUninstall_VerifiesLoadVisibilityAndOutcome()
    {
        var layout = CreateLayout();
        var profileDir = GuestPluginService.WebProfileHostDir(layout);
        var modulesDir = GuestPluginService.WebProfileNodeModulesHostDir(layout);
        Directory.CreateDirectory(modulesDir);
        var ct = CancellationToken.None;

        // 预先放置与插件无关的用户文件与保留配置注释。
        var userNotesPath = Path.Combine(profileDir, "user-notes.txt");
        const string userNotesContent = "用户自有笔记，请勿改动。";
        await File.WriteAllTextAsync(userNotesPath, userNotesContent, new UTF8Encoding(false), ct);
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        await File.WriteAllTextAsync(patchFile, "# user-custom\n", new UTF8Encoding(false), ct);

        var store = new StubPluginStore(layout);
        var service = new GuestPluginService(layout, store.RunAsync);
        var packageDir = Path.Combine(modulesDir, "sample-plugin");

        // ① 安装 sample-plugin@1.0.0，分别断言装载、可见与操作成功。
        var install = await service.InstallAsync("sample-plugin@1.0.0", ct);

        // 装载阶段：包清单已真实写入磁盘。
        var manifestPath = Path.Combine(packageDir, "package.json");
        Assert.True(File.Exists(manifestPath));
        using (var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct)))
            Assert.Equal("1.0.0", manifest.RootElement.GetProperty("version").GetString());

        // 可见阶段：列表与本地详情均能看到已安装包。
        var listedAfterInstall = await service.ListInstalledAsync(ct);
        Assert.True(listedAfterInstall.Ok);
        var installedPlugin = Assert.Single(listedAfterInstall.Packages, p => p.Name == "sample-plugin");
        Assert.Equal("1.0.0", installedPlugin.Version);
        var detail = await service.ReadLocalPackageDetailAsync("sample-plugin", "zh-CN", ct);
        Assert.True(detail.Ok);
        Assert.Equal("示例插件描述", detail.Description);
        Assert.Contains("示例插件说明", detail.Markdown ?? string.Empty, StringComparison.Ordinal);

        // 操作成功阶段：变更成功且未误伤用户文件与补丁注释。
        Assert.True(install.Ok);
        Assert.True(install.DeclaredBundleManifest);
        Assert.Equal(userNotesContent, await File.ReadAllTextAsync(userNotesPath, ct));
        Assert.Contains("# user-custom", await File.ReadAllTextAsync(patchFile, ct), StringComparison.Ordinal);

        // ② 启用并写入配置：通过受控补丁编辑器落盘且保留用户注释。
        var enable = await service.SetEnabledAsync("sample:main", "sample-plugin", true, ct);
        Assert.True(enable.Ok);
        var enabledContent = await File.ReadAllTextAsync(patchFile, ct);
        Assert.Contains("# user-custom", enabledContent, StringComparison.Ordinal);
        Assert.Contains("disabled: false", enabledContent, StringComparison.Ordinal);

        // ③ 停用后再启用：验证 disabled 布尔值的往返持久化与重新读取一致。
        var disable = await service.SetEnabledAsync("sample:main", "sample-plugin", false, ct);
        Assert.True(disable.Ok);
        var disabledContent = await File.ReadAllTextAsync(patchFile, ct);
        Assert.Contains("# user-custom", disabledContent, StringComparison.Ordinal);
        Assert.Contains("disabled: true", disabledContent, StringComparison.Ordinal);

        var reEnable = await service.SetEnabledAsync("sample:main", "sample-plugin", true, ct);
        Assert.True(reEnable.Ok);
        var reEnabledContent = await File.ReadAllTextAsync(patchFile, ct);
        Assert.Contains("# user-custom", reEnabledContent, StringComparison.Ordinal);
        Assert.Contains("disabled: false", reEnabledContent, StringComparison.Ordinal);
        Assert.DoesNotContain("disabled: true", reEnabledContent, StringComparison.Ordinal);

        // ④ 更新至 1.1.0：分别验证磁盘装载版本与列表可见版本。
        var upgrade = await service.UpgradeAsync("sample-plugin", "1.1.0", ct);
        Assert.True(upgrade.Ok);

        // 装载阶段：目录内 package.json 版本已变为 1.1.0。
        using (var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct)))
            Assert.Equal("1.1.0", manifest.RootElement.GetProperty("version").GetString());

        // 可见阶段：列表返回的版本同步为 1.1.0。
        var listedAfterUpgrade = await service.ListInstalledAsync(ct);
        Assert.True(listedAfterUpgrade.Ok);
        var upgradedPlugin = Assert.Single(listedAfterUpgrade.Packages, p => p.Name == "sample-plugin");
        Assert.Equal("1.1.0", upgradedPlugin.Version);

        // ⑤ 卸载：分别验证装载清理、可见清理与操作成功。
        var remove = await service.RemoveAsync("sample-plugin", ct);

        // 装载清理：包目录已从磁盘移除。
        Assert.False(Directory.Exists(packageDir));

        // 可见清理：列表不再包含该包。
        var listedAfterRemove = await service.ListInstalledAsync(ct);
        Assert.True(listedAfterRemove.Ok);
        Assert.DoesNotContain(listedAfterRemove.Packages, p => p.Name == "sample-plugin");

        // 操作成功：用户文件与补丁注释原样保留。
        Assert.True(remove.Ok);
        Assert.Equal(userNotesContent, await File.ReadAllTextAsync(userNotesPath, ct));
        Assert.Contains("# user-custom", await File.ReadAllTextAsync(patchFile, ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleBrokenPluginManifestOrOversizedSdui_DoesNotBreakSiblingPluginsOrBaseSession()
    {
        var layout = CreateLayout();
        var modulesDir = GuestPluginService.WebProfileNodeModulesHostDir(layout);
        var ct = CancellationToken.None;

        // 损坏插件：非法 JSON 清单与超过 256 KiB 的扩展清单。
        var brokenDir = Path.Combine(modulesDir, "broken-plugin");
        Directory.CreateDirectory(brokenDir);
        await File.WriteAllTextAsync
            (Path.Combine(brokenDir, "package.json"), "{ 这不是合法的 JSON", new UTF8Encoding(false), ct);
        var oversized = new string('x', GuestPluginService.MaxLocalSduiManifestBytes + 1);
        await File.WriteAllTextAsync
            (
             Path.Combine(brokenDir, GuestPluginService.SduiManifestFileName),
             oversized,
             new UTF8Encoding(false),
             ct
            );

        // 同目录健康插件。
        var healthyDir = Path.Combine(modulesDir, "healthy-plugin");
        Directory.CreateDirectory(healthyDir);
        await File.WriteAllTextAsync
            (
             Path.Combine(healthyDir, "package.json"),
             """
             {
               "name": "healthy-plugin",
               "version": "1.0.0",
               "description": "健康插件",
               "dsh": { "bundle": { "patch": "./cordis.patch.yml" } }
             }
             """,
             new UTF8Encoding(false),
             ct
            );
        await File.WriteAllTextAsync
            (Path.Combine(healthyDir, "README.md"), "# healthy-plugin\n\n健康插件说明。", new UTF8Encoding(false), ct);

        var service = new GuestPluginService(layout, new StubPluginStore(layout).RunAsync);

        // 超大扩展清单稳定失败。
        var sdui = service.ReadLocalSduiManifest("broken-plugin");
        Assert.False(sdui.Ok);
        Assert.Equal(GuestPluginService.SduiManifestTooLargeCode, sdui.Code);

        // 兄弟插件列表与详情不受损坏插件拖累。
        var listed = await service.ListInstalledAsync(ct);
        Assert.True(listed.Ok);
        Assert.Contains(listed.Packages, p => p.Name == "broken-plugin");
        var healthy = Assert.Single(listed.Packages, p => p.Name == "healthy-plugin");
        Assert.Equal("1.0.0", healthy.Version);

        var detail = await service.ReadLocalPackageDetailAsync("healthy-plugin", "zh-CN", ct);
        Assert.True(detail.Ok);
        Assert.Equal("健康插件", detail.Description);
        Assert.Contains("健康插件说明", detail.Markdown ?? string.Empty, StringComparison.Ordinal);

        // 基础 WebUI 启动参数仍可完整生成，不抛异常。
        var options = new DshHostOptions(TrimmedWeb: false)
        {
            UseWebPrimary = () => true,
            UseWebTouch = () => false
        };
        var argv = DshHost.BuildDshArgv
            (new ProotCommandBuilder(layout), options, false, out _, webPrimary: true);
        Assert.Contains(RuntimeConstants.GuestDshBin, argv);
        var profileIndex = argv.ToList().IndexOf("--profile");
        Assert.True(profileIndex >= 0);
        Assert.Equal(RuntimeConstants.DshWebProfile, argv[profileIndex + 1]);
        Assert.Contains("--no-open", argv);
    }

    [Fact]
    public void UnknownOpenCodeFreeVersionOrModifiedBytes_NeverActivatesSpecialRule()
    {
        var layout = CreateLayout();
        var modulesDir = GuestPluginService.WebProfileNodeModulesHostDir(layout);
        var thirdPartyDir = Path.Combine(modulesDir, "dsh-opencode-free-models");
        var libDir = Path.Combine(thirdPartyDir, "lib");
        Directory.CreateDirectory(libDir);
        var manifestPath = Path.Combine(thirdPartyDir, "package.json");
        var clientPath = Path.Combine(libDir, "client.cjs");

        // 情形一：未知版本 0.2.0。
        File.WriteAllText
            (
             manifestPath,
             """{"name":"dsh-opencode-free-models","version":"0.2.0"}""",
             new UTF8Encoding(false)
            );
        File.WriteAllText(clientPath, "unknown-client-bytes", new UTF8Encoding(false));
        Assert.False(ResponsivePlugin.HasKnownFreeClient(layout));

        // 情形二：声明 0.1.0，但客户端大小为已知体积且内容被篡改 1 字节。
        var manifestBytes = new byte[1616];
        var manifestText = Encoding.UTF8.GetBytes
            ("""{"name":"dsh-opencode-free-models","version":"0.1.0"}""");
        Array.Copy(manifestText, manifestBytes, manifestText.Length);
        Array.Fill(manifestBytes, (byte)' ', manifestText.Length, manifestBytes.Length - manifestText.Length);
        var clientBytes = new byte[79184];
        Array.Fill(clientBytes, (byte)'a');
        clientBytes[^1] = (byte)'b';
        File.WriteAllBytes(manifestPath, manifestBytes);
        File.WriteAllBytes(clientPath, clientBytes);
        Assert.False(ResponsivePlugin.HasKnownFreeClient(layout));

        // 安装后的客户端保持默认关闭，且第三方包文件不被覆盖。
        Assert.True(ResponsivePlugin.Install(layout));
        var installedClient = File.ReadAllText
            (Path.Combine(modulesDir, ResponsivePlugin.Package, "client.js"));
        Assert.Contains("const verifiedFreeModels = false;", installedClient, StringComparison.Ordinal);
        Assert.DoesNotContain("const verifiedFreeModels = true;", installedClient, StringComparison.Ordinal);
        Assert.False(ResponsivePlugin.HasKnownFreeClient(layout));
        Assert.Equal(manifestBytes, File.ReadAllBytes(manifestPath));
        Assert.Equal(clientBytes, File.ReadAllBytes(clientPath));
    }

    [Fact]
    public async Task DisablingWebTouch_PreservesOfficialPluginConfigAndBaseWebProfileLaunch()
    {
        var layout = CreateLayout();
        var profileDir = GuestPluginService.WebProfileHostDir(layout);
        Directory.CreateDirectory(profileDir);
        var patchFile = GuestPluginService.WebProfilePatchFile(layout);
        const string patchContent = """
                                    # user-custom: 用户保留备注
                                    - id: official-plugin
                                      disabled: true
                                      config:
                                        theme: dark
                                    - id: user-plugin
                                      disabled: false
                                      config: !!js process.env.W14_FLAG
                                    """;
        var originalBytes = Encoding.UTF8.GetBytes(patchContent);
        await File.WriteAllBytesAsync(patchFile, originalBytes);

        var options = new DshHostOptions(TrimmedWeb: false)
        {
            UseWebPrimary = () => true,
            UseWebTouch = () => false
        };
        var argv = DshHost.BuildDshArgv
            (new ProotCommandBuilder(layout), options, false, out _, webPrimary: true);

        // 关闭移动端增强时不注入增强补丁，但基础 Web profile 启动参数保持完整。
        Assert.DoesNotContain(ResponsivePlugin.Overlay, argv);
        Assert.Contains(RuntimeConstants.GuestDshBin, argv);
        var profileIndex = argv.ToList().IndexOf("--profile");
        Assert.True(profileIndex >= 0);
        Assert.Equal(RuntimeConstants.DshWebProfile, argv[profileIndex + 1]);
        Assert.Contains("--no-open", argv);

        // 官方与用户插件配置字节保持原样，且内容仍可读。
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(patchFile));
        var after = await File.ReadAllTextAsync(patchFile, Encoding.UTF8);
        Assert.Contains("# user-custom: 用户保留备注", after, StringComparison.Ordinal);
        Assert.Contains("- id: official-plugin", after, StringComparison.Ordinal);
        Assert.Contains("disabled: true", after, StringComparison.Ordinal);
        Assert.Contains("- id: user-plugin", after, StringComparison.Ordinal);
        Assert.Contains("disabled: false", after, StringComparison.Ordinal);
        Assert.Contains("config: !!js process.env.W14_FLAG", after, StringComparison.Ordinal);
    }
}
