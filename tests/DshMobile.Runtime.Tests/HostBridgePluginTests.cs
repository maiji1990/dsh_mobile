using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Plugins;
using System.Security.Cryptography;
using System.Text;

namespace DshMobile.Runtime.Tests;

/// <summary>
///     HostBridge 插件生命周期回归测试：覆盖幂等安装、受管旧版原子升级与篡改拒绝、
///     用户文件与超大 profile 冲突拒绝、官方模块不兼容或本地覆盖时不阻断启动且与触控状态隔离，
///     以及与响应式插件在不同顺序下的独立共存。
/// </summary>
public sealed class HostBridgePluginTests : IDisposable
{
    private static readonly (string Name, int Length, string Sha256)[] ExpectedAssets =
    [
        ("package.json", 563, "95E130B0E87026EB33E39B8E969C19F8774949011180F87170F7917CD8220904"),
        ("index.js", 116, "41F8C669B20426449A9DE33E5D8B9E0C868FEECFA178A4CF5A3EDC84A51512ED"),
        ("client.js", 18693, "174BD737EC4E7B002FB6D0069E967374ACF50BF466824D9830B280BCB95CB5ED")
    ];

    private readonly RuntimeLayout _layout = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), null, "lib");

    private static Dictionary<string, string> HashDirectory(string directory)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(directory).OrderBy(static path => path, StringComparer.Ordinal))
        {
            using var stream = File.OpenRead(file);
            result[Path.GetFileName(file)] = Convert.ToHexString(SHA256.HashData(stream));
        }
        return result;
    }

    private static DshHostOptions Options(Func<bool> useWebTouch, Action<string>? touchStatus = null,
        Action<string>? hostBridgeStatus = null, bool trimmedWeb = false)
    {
        return new DshHostOptions(TrimmedWeb: trimmedWeb)
        {
            UseWebPrimary = () => true,
            UseWebTouch = useWebTouch,
            TouchStatus = touchStatus,
            HostBridgeStatus = hostBridgeStatus
        };
    }

    private static string[] PatchValues(IReadOnlyList<string> argv)
    {
        var result = new List<string>();
        for (var index = 0; index + 1 < argv.Count; index++)
            if (argv[index] == "--patch")
                result.Add(argv[index + 1]);
        return result.ToArray();
    }

    private static void AssertPluginAssetFiles(string target)
    {
        Assert.Equal
        (
            new[] { "client.js", "enable.yml", "index.js", "package.json" },
            Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(static name => name, StringComparer.Ordinal).ToArray()
        );
    }

    [Fact]
    public void InstallTwice_IsIdempotent_ProducesSingleEnableEntry_AndZeroStageDirs()
    {
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var target = Path.Combine(modules, HostBridgePlugin.Package);

        Assert.True(HostBridgePlugin.Install(_layout));
        var firstHashes = HashDirectory(target);
        var firstEnable = File.ReadAllText(Path.Combine(target, "enable.yml"));
        Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));

        Assert.True(HostBridgePlugin.Install(_layout));
        var secondHashes = HashDirectory(target);
        var secondEnable = File.ReadAllText(Path.Combine(target, "enable.yml"));

        AssertPluginAssetFiles(target);
        foreach (var (name, length, sha256) in ExpectedAssets)
        {
            var file = new FileInfo(Path.Combine(target, name));
            Assert.Equal(length, file.Length);
            Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))));
            Assert.Equal(firstHashes[name], secondHashes[name]);
        }

        Assert.Equal(firstEnable, secondEnable);
        Assert.Equal(1, secondEnable.Split("id: " + HostBridgePlugin.Package, StringSplitOptions.None).Length - 1);
        Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));
    }

    [Fact]
    public void Install_UpgradesManagedPreviousFiles_AndRejectsTamperedFiles()
    {
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var target = Path.Combine(modules, HostBridgePlugin.Package);
        Directory.CreateDirectory(target);
        var oldClient = Encoding.UTF8.GetBytes("/* old managed client */");
        var oldManifest = Encoding.UTF8.GetBytes("{\"name\":\"dshmobile-host-bridge\",\"version\":\"0.0.1\"}");
        var oldIndex = Encoding.UTF8.GetBytes("export function apply() {}\n");
        var oldEnable = Encoding.UTF8.GetBytes(
            $"# DSH Mobile managed v1\n- insert:\n    - id: {HostBridgePlugin.Package}\n      name: '{HostBridgePlugin.Package}'\n");
        File.WriteAllBytes(Path.Combine(target, "client.js"), oldClient);
        File.WriteAllBytes(Path.Combine(target, "package.json"), oldManifest);
        File.WriteAllBytes(Path.Combine(target, "index.js"), oldIndex);
        File.WriteAllBytes(Path.Combine(target, "enable.yml"), oldEnable);

        // 未提供历史受管判定时，未知旧字节必须被拒绝且原样保留。
        Assert.False(HostBridgePlugin.Install(_layout));
        Assert.Equal(oldClient, File.ReadAllBytes(Path.Combine(target, "client.js")));
        Assert.Equal(oldManifest, File.ReadAllBytes(Path.Combine(target, "package.json")));
        Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));

        // 提供受管旧版判定后，仅替换已登记的旧版文件，其余当前文件保持不变。
        var previousHashes = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["client.js"] = oldClient,
            ["index.js"] = oldIndex,
            ["package.json"] = oldManifest
        };
        bool IsPreviousManaged(string name, string file) =>
            previousHashes.TryGetValue(name, out var expected) &&
            File.Exists(file) &&
            File.ReadAllBytes(file).AsSpan().SequenceEqual(expected);
        Assert.True(HostBridgePlugin.Install(_layout, IsPreviousManaged));
        foreach (var (name, length, sha256) in ExpectedAssets)
        {
            var file = new FileInfo(Path.Combine(target, name));
            Assert.Equal(length, file.Length);
            Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))));
        }
        AssertPluginAssetFiles(target);
        Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));

        // 目录中多出未知文件时视为被篡改，拒绝升级且不覆盖既有字节。
        var extra = Path.Combine(target, "unexpected.txt");
        File.WriteAllText(extra, "user-data");
        var tamperedClient = Encoding.UTF8.GetBytes("tampered");
        File.WriteAllBytes(Path.Combine(target, "client.js"), tamperedClient);
        Assert.False(HostBridgePlugin.Install(_layout, IsPreviousManaged));
        Assert.Equal(tamperedClient, File.ReadAllBytes(Path.Combine(target, "client.js")));
        Assert.Equal("user-data", File.ReadAllText(extra));
        Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));
    }

    [Fact]
    public void ConflictFilesAndOversizedProfiles_RejectWithoutOverwriting()
    {
        // 场景一：node_modules/dshmobile-host-bridge 已是普通文件。
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        Directory.CreateDirectory(modules);
        var target = Path.Combine(modules, HostBridgePlugin.Package);
        const string userOwned = "user-owned-file";
        File.WriteAllText(target, userOwned);
        Assert.False(HostBridgePlugin.Install(_layout));
        Assert.Equal(userOwned, File.ReadAllText(target));
        File.Delete(target);

        // 场景二：profile 下任意注册或配置文件包含包名或超过体积上限，均返回冲突且不创建目标目录。
        var profile = GuestPluginService.WebProfileHostDir(_layout);
        Directory.CreateDirectory(profile);
        var oversizedBytes = new byte[1024 * 1024 + 1];
        Array.Fill(oversizedBytes, (byte)'x');
        var samples = new (string Label, byte[] Bytes)[]
        {
            ("conflict", Encoding.UTF8.GetBytes("- id: " + HostBridgePlugin.Package + "\n")),
            ("oversized", oversizedBytes)
        };
        foreach (var name in new[] { "cordis.patch.yml", "cordis.yml", "package.json" })
        {
            var path = Path.Combine(profile, name);
            foreach (var sample in samples)
            {
                File.WriteAllBytes(path, sample.Bytes);
                var beforeBytes = File.ReadAllBytes(path);
                var statuses = new List<string>();
                // 注：单测环境无官方模块钉值文件，Prepare 会先返回不兼容；此处以 Install 与通知结果验证不覆盖。
                Assert.Null(HostBridgePlugin.Prepare(_layout, statuses.Add));
                Assert.Equal(new[] { "HOST_BRIDGE_INCOMPATIBLE" }, statuses);
                Assert.False(HostBridgePlugin.Install(_layout));
                Assert.Equal(beforeBytes, File.ReadAllBytes(path));
                Assert.Equal(sample.Bytes.Length, new FileInfo(path).Length);
                Assert.False(Directory.Exists(target));
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void IncompatibleOrOverriddenOfficialModules_SkipWithoutBlockingLaunch_AndIsolateTouchStatus()
    {
        var runtimeModules = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(_layout), "@deepseek-ai");
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var target = Path.Combine(modules, HostBridgePlugin.Package);
        var builder = new ProotCommandBuilder(_layout);
        var officialModules = new[]
        {
            "dsh-client-ui-settings-shell",
            "dsh-client-ui-settings-general",
            "dsh-client-ui-open-in-app",
            "dsh-client-ui-sidebar-files",
            "dsh-client-ui-primitives"
        };

        void AssertIncompatible()
        {
            Assert.False(HostBridgePlugin.Compatible(_layout));
            var statuses = new List<string>();
            var overlay = HostBridgePlugin.Prepare(_layout, statuses.Add);
            Assert.Null(overlay);
            Assert.Equal(new[] { "HOST_BRIDGE_INCOMPATIBLE" }, statuses);
            Assert.False(Directory.Exists(target));

            var touchStatuses = new List<string>();
            var hostBridgeStatuses = new List<string>();
            var options = Options(() => false, touchStatuses.Add, hostBridgeStatuses.Add);
            var argv = DshHost.BuildDshArgv(builder, options, inPlaceRestart: false, out _, webPrimary: true);
            Assert.Contains(RuntimeConstants.GuestDshBin, argv);
            var profileIndex = argv.ToList().IndexOf("--profile");
            Assert.True(profileIndex >= 0);
            Assert.Equal(RuntimeConstants.DshWebProfile, argv[profileIndex + 1]);
            Assert.Contains("--no-open", argv);
            Assert.DoesNotContain(HostBridgePlugin.Overlay, argv);
            Assert.DoesNotContain(HostBridgePlugin.Overlay, PatchValues(argv));
            Assert.Contains("HOST_BRIDGE_INCOMPATIBLE", hostBridgeStatuses);
            Assert.Empty(touchStatuses);
        }

        // ① 缺官方 @deepseek-ai/* 模块。
        AssertIncompatible();

        // ② 逐个写入错误长度的官方模块文件，全部判定为不兼容。
        foreach (var module in officialModules)
        {
            var file = Path.Combine(runtimeModules, module, "lib", "client.js");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "wrong-sha");
            AssertIncompatible();
        }

        // ③ 即使官方模块存在，web profile 存在同名覆盖目录时也必须拒绝。
        var overrideDir = Path.Combine(modules, "@deepseek-ai", "dsh-client-ui-settings-shell");
        Directory.CreateDirectory(overrideDir);
        AssertIncompatible();

        // ④ 原生裁剪模式（TrimmedWeb: true）绝不触发 HostBridge 或携带其叠加层。
        var trimmedTouchStatuses = new List<string>();
        var trimmedHostBridgeStatuses = new List<string>();
        var trimmedOptions = Options(() => true, trimmedTouchStatuses.Add, trimmedHostBridgeStatuses.Add, trimmedWeb: true);
        var trimmedArgv = DshHost.BuildDshArgv(builder, trimmedOptions, inPlaceRestart: false, out _, webPrimary: true);
        Assert.Contains("--profile", trimmedArgv);
        Assert.Contains("--no-open", trimmedArgv);
        Assert.DoesNotContain(HostBridgePlugin.Overlay, trimmedArgv);
        Assert.Empty(trimmedHostBridgeStatuses);
        Assert.Empty(trimmedTouchStatuses);
    }

    [Fact]
    public void CoexistsWithResponsivePlugin_AndPreservesIndependentProfiles()
    {
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var responsive = Path.Combine(modules, ResponsivePlugin.Package);
        var hostBridge = Path.Combine(modules, HostBridgePlugin.Package);

        void AssertBothInstalled()
        {
            Assert.True(Directory.Exists(responsive));
            Assert.True(Directory.Exists(hostBridge));
            Assert.Equal
            (
                new[] { "client.js", "enable.yml", "index.js", "package.json" },
                Directory.GetFiles(responsive).Select(Path.GetFileName).OrderBy(static name => name, StringComparer.Ordinal).ToArray()
            );
            AssertPluginAssetFiles(hostBridge);
            var responsiveEnable = File.ReadAllText(Path.Combine(responsive, "enable.yml"));
            var hostBridgeEnable = File.ReadAllText(Path.Combine(hostBridge, "enable.yml"));
            Assert.Equal(1, responsiveEnable.Split("id: " + ResponsivePlugin.Package, StringSplitOptions.None).Length - 1);
            Assert.Equal(1, hostBridgeEnable.Split("id: " + HostBridgePlugin.Package, StringSplitOptions.None).Length - 1);
            foreach (var (name, length, sha256) in ExpectedAssets)
            {
                var file = new FileInfo(Path.Combine(hostBridge, name));
                Assert.Equal(length, file.Length);
                Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))));
            }
            Assert.Empty(Directory.GetDirectories(modules, ".host-bridge-*"));
            Assert.Empty(Directory.GetDirectories(modules, ".touch-*"));
        }

        // 顺序 A：先响应式再宿主桥接。
        Assert.True(ResponsivePlugin.Install(_layout));
        Assert.True(HostBridgePlugin.Install(_layout));
        AssertBothInstalled();

        // 顺序 B：逆序重装，两者互不干扰且保持完全一致。
        Assert.True(HostBridgePlugin.Install(_layout));
        Assert.True(ResponsivePlugin.Install(_layout));
        AssertBothInstalled();
    }

    [Fact]
    public void Install_UpgradesBuiltInPreviousClientBytes_AndRejectsUnknownTamper()
    {
        Assert.True(HostBridgePlugin.Install(_layout));
        var dir = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(_layout), HostBridgePlugin.Package);
        var clientPath = Path.Combine(dir, "client.js");
        var currentText = File.ReadAllText(clientPath, Encoding.UTF8);
        var previousText = currentText.Replace("const bad = /unavailable|fail|", "const bad = /fail|", StringComparison.Ordinal);
        File.WriteAllBytes(clientPath, Encoding.UTF8.GetBytes(previousText));
        Assert.Equal(18681, new FileInfo(clientPath).Length);

        // 不传自定义测试钩子，仅依靠内置 Previous 哈希表原地升级到最新版。
        Assert.True(HostBridgePlugin.Install(_layout));
        Assert.Equal(18693, new FileInfo(clientPath).Length);
        Assert.Equal("174BD737EC4E7B002FB6D0069E967374ACF50BF466824D9830B280BCB95CB5ED", HashDirectory(dir)["client.js"]);

        // 任意未知篡改仍必须被严格拒绝。
        File.WriteAllText(clientPath, "/* tampered */", Encoding.UTF8);
        Assert.False(HostBridgePlugin.Install(_layout));
    }

    public void Dispose()
    {
        if (Directory.Exists(_layout.FilesDir)) Directory.Delete(_layout.FilesDir, true);
    }
}
