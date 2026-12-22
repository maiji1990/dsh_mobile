using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Plugins;
using System.Security.Cryptography;
using System.Text;

namespace DshMobile.Runtime.Tests;

/// <summary>
///     W12 生命周期与异常隔离回归测试：覆盖幂等安装、用户文件与超大 profile 冲突拒绝、
///     官方模块不兼容或本地覆盖时不阻断基础 WebUI 启动、第三方 free 客户端异常包隔离，
///     以及原生开关关闭、不兼容、重新开启时零补丁差异。
/// </summary>
public sealed class ResponsivePluginLifecycleTests : IDisposable
{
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

    private static DshHostOptions Options(Func<bool> useWebTouch, Action<string>? touchStatus = null)
    {
        return new DshHostOptions(TrimmedWeb: false)
        {
            UseWebPrimary = () => true,
            UseWebTouch = useWebTouch,
            TouchStatus = touchStatus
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

    private static void AssertSameArgv(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
            Assert.Equal(expected[index], actual[index]);
    }

    [Fact]
    public void InstallTwice_IsIdempotentProducesSingleEnableEntryAndZeroTempDirectories()
    {
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var target = Path.Combine(modules, ResponsivePlugin.Package);

        Assert.True(ResponsivePlugin.Install(_layout));
        var firstHashes = HashDirectory(target);
        var firstEnable = File.ReadAllText(Path.Combine(target, "enable.yml"));
        Assert.Empty(Directory.GetDirectories(modules, ".touch-*"));

        Assert.True(ResponsivePlugin.Install(_layout));
        var secondHashes = HashDirectory(target);
        var secondEnable = File.ReadAllText(Path.Combine(target, "enable.yml"));

        Assert.Equal
        (
            new[] { "client.js", "enable.yml", "index.js", "package.json" },
            Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(static name => name, StringComparer.Ordinal).ToArray()
        );
        Assert.Equal(firstHashes.Keys, secondHashes.Keys);
        foreach (var (name, hash) in firstHashes)
            Assert.Equal(hash, secondHashes[name]);
        Assert.Equal(firstEnable, secondEnable);
        Assert.Equal(1, secondEnable.Split("id: " + ResponsivePlugin.Package, StringSplitOptions.None).Length - 1);
        Assert.Empty(Directory.GetDirectories(modules, ".touch-*"));
    }

    [Fact]
    public void UserConflictFilesAndOversizedProfiles_RejectWithoutOverwritingBytes()
    {
        // 场景一：node_modules/dshmobile-web-responsive 已是普通文件（非受管目录）。
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        Directory.CreateDirectory(modules);
        var target = Path.Combine(modules, ResponsivePlugin.Package);
        const string userOwned = "user-owned-file";
        File.WriteAllText(target, userOwned);
        Assert.False(ResponsivePlugin.Install(_layout));
        Assert.Equal(userOwned, File.ReadAllText(target));
        File.Delete(target);

        // 场景二：profile 下任意注册或配置文件包含包名或超过体积上限，均拒绝且不创建目标目录。
        var profile = GuestPluginService.WebProfileHostDir(_layout);
        Directory.CreateDirectory(profile);
        var oversizedBytes = new byte[1024 * 1024 + 1];
        Array.Fill(oversizedBytes, (byte)'x');
        var samples = new (string Label, byte[] Bytes)[]
        {
            ("conflict", Encoding.UTF8.GetBytes("- id: " + ResponsivePlugin.Package + "\n")),
            ("oversized", oversizedBytes)
        };
        foreach (var name in new[] { "cordis.patch.yml", "cordis.yml", "package.json" })
        {
            var path = Path.Combine(profile, name);
            foreach (var sample in samples)
            {
                File.WriteAllBytes(path, sample.Bytes);
                var beforeBytes = File.ReadAllBytes(path);
                Assert.False(ResponsivePlugin.Install(_layout));
                Assert.Equal(beforeBytes, File.ReadAllBytes(path));
                Assert.Equal(sample.Bytes.Length, new FileInfo(path).Length);
                Assert.False(Directory.Exists(target));
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void IncompatibleOrLocallyOverriddenOfficialModules_ReturnIncompatibleWithoutBlockingLaunch()
    {
        var runtimeModules = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(_layout), "@deepseek-ai");
        var conversation = Path.Combine(runtimeModules, "dsh-client-ui-conversation", "lib", "client.js");
        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var target = Path.Combine(modules, ResponsivePlugin.Package);
        var builder = new ProotCommandBuilder(_layout);

        void AssertIncompatible()
        {
            var statuses = new List<string>();
            var overlay = ResponsivePlugin.Prepare(_layout, statuses.Add);
            Assert.Null(overlay);
            Assert.Equal(new[] { "WEB_TOUCH_INCOMPATIBLE" }, statuses);
            Assert.False(Directory.Exists(target));

            var launchStatuses = new List<string>();
            var options = Options(() => true, launchStatuses.Add);
            var argv = DshHost.BuildDshArgv(builder, options, inPlaceRestart: false, out _, webPrimary: true);
            Assert.Contains(RuntimeConstants.GuestDshBin, argv);
            var profileIndex = argv.ToList().IndexOf("--profile");
            Assert.True(profileIndex >= 0);
            Assert.Equal(RuntimeConstants.DshWebProfile, argv[profileIndex + 1]);
            Assert.Contains("--no-open", argv);
            Assert.DoesNotContain(ResponsivePlugin.Overlay, argv);
            Assert.DoesNotContain(ResponsivePlugin.Overlay, PatchValues(argv));
        }

        // ① 缺官方 @deepseek-ai/* 模块。
        AssertIncompatible();

        // ② 官方 conversation 模块长度或内容不匹配。
        Directory.CreateDirectory(Path.GetDirectoryName(conversation)!);
        File.WriteAllText(conversation, "wrong-sha");
        AssertIncompatible();

        // ③ 本地 web profile 存在同名覆盖包，即使先保留错误官方模块也应拒绝。
        var localOverride = Path.Combine
            (modules, "@deepseek-ai", "dsh-client-ui-conversation", "lib", "client.js");
        Directory.CreateDirectory(Path.GetDirectoryName(localOverride)!);
        File.WriteAllText(localOverride, "local-override");
        AssertIncompatible();
    }

    [Fact]
    public void InvalidVariantMarkerAndCorruptedThirdPartyPackage_DoNotThrowOrBlockBaseStartup()
    {
        Assert.Throws<InvalidDataException>(() => ResponsivePlugin.FreeVariant(Encoding.UTF8.GetBytes("missing-marker")));

        var modules = GuestPluginService.WebProfileNodeModulesHostDir(_layout);
        var thirdParty = Path.Combine(modules, "dsh-opencode-free-models");
        Directory.CreateDirectory(Path.Combine(thirdParty, "lib"));
        var manifest = Path.Combine(thirdParty, "package.json");
        var client = Path.Combine(thirdParty, "lib", "client.cjs");
        var manifestBytes = Encoding.UTF8.GetBytes("{\"name\":\"dsh-opencode-free-models\"}");
        var clientBytes = Encoding.UTF8.GetBytes("corrupted-client");
        File.WriteAllBytes(manifest, manifestBytes);
        File.WriteAllBytes(client, clientBytes);

        Assert.False(ResponsivePlugin.HasKnownFreeClient(_layout));
        Assert.True(ResponsivePlugin.Install(_layout));

        var installedClient = File.ReadAllText(Path.Combine(modules, ResponsivePlugin.Package, "client.js"));
        Assert.Contains("const verifiedFreeModels = false;", installedClient);
        Assert.DoesNotContain("const verifiedFreeModels = true;", installedClient);
        Assert.Equal(manifestBytes, File.ReadAllBytes(manifest));
        Assert.Equal(clientBytes, File.ReadAllBytes(client));
    }

    [Fact]
    public void NativeOfflineDisableAndReEnable_ProduceZeroPatchDiffAgainstBaseProfile()
    {
        var builder = new ProotCommandBuilder(_layout);
        var baseStatuses = new List<string>();
        var baseOptions = Options(() => false, baseStatuses.Add);
        var expectedRestart = DshHost.BuildDshArgv(builder, baseOptions, inPlaceRestart: true, out _, webPrimary: true);
        var expectedStart = DshHost.BuildDshArgv(builder, baseOptions, inPlaceRestart: false, out _, webPrimary: true);
        Assert.Empty(baseStatuses);
        Assert.DoesNotContain(ResponsivePlugin.Overlay, expectedRestart);
        Assert.DoesNotContain(ResponsivePlugin.Overlay, expectedStart);

        // 原生「更多」开关按 false -> true(不兼容) -> false 变化，全程不依赖运行中进程或 Web 页面。
        var current = false;
        var statuses = new List<string>();
        var options = Options(() => current, statuses.Add);

        current = true;
        var incompatibleRestart = DshHost.BuildDshArgv(builder, options, inPlaceRestart: true, out _, webPrimary: true);
        var incompatibleStart = DshHost.BuildDshArgv(builder, options, inPlaceRestart: false, out _, webPrimary: true);
        Assert.NotEmpty(statuses);
        Assert.All(statuses, status => Assert.Equal("WEB_TOUCH_INCOMPATIBLE", status));
        Assert.DoesNotContain(ResponsivePlugin.Overlay, incompatibleRestart);
        Assert.DoesNotContain(ResponsivePlugin.Overlay, incompatibleStart);

        statuses.Clear();
        current = false;
        var disabledRestart = DshHost.BuildDshArgv(builder, options, inPlaceRestart: true, out _, webPrimary: true);
        var disabledStart = DshHost.BuildDshArgv(builder, options, inPlaceRestart: false, out _, webPrimary: true);

        Assert.Empty(statuses);
        Assert.DoesNotContain(ResponsivePlugin.Overlay, disabledRestart);
        Assert.DoesNotContain(ResponsivePlugin.Overlay, disabledStart);
        AssertSameArgv(expectedRestart, disabledRestart);
        AssertSameArgv(expectedStart, disabledStart);
    }

    public void Dispose()
    {
        if (Directory.Exists(_layout.FilesDir)) Directory.Delete(_layout.FilesDir, true);
    }
}
