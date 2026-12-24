using System.Security.Cryptography;
using System.Text;

namespace DshMobile.Runtime.Plugins;

/// <summary>可选的本机宿主桥接插件；仅作为启动叠加层启用，绝不改写持久化配置。</summary>
internal static class HostBridgePlugin
{
    internal const string Package = "dshmobile-host-bridge";
    internal const string Overlay = "/root/projects/.dsh/profiles/web/node_modules/" + Package + "/enable.yml";

    // 嵌入资源钉值：资源前缀统一为 DshMobile.HostBridge.，与 csproj 的逻辑名一致。
    private const string ResourcePrefix = "DshMobile.HostBridge.";

    private static readonly Dictionary<string, string> Pins = new()
    {
        ["package.json"] = "95E130B0E87026EB33E39B8E969C19F8774949011180F87170F7917CD8220904",
        ["index.js"] = "41F8C669B20426449A9DE33E5D8B9E0C868FEECFA178A4CF5A3EDC84A51512ED",
        ["client.js"] = "8DF4490E8CC871ADF79309B0D881551576FBE536DB64D699D3E5CACDC61D2971"
    };

    // 历史受管版本哈希：覆盖升级 APK 时允许原地原子替换已知旧版受管资源，拒绝未知/篡改文件。
    private static bool Previous(string name, string file) => name switch
    {
        "client.js" => Matches(file, 100342, "407B349EB6BEC788DD55DE6D74B97D1B3124690BC83679A3590AF8679A57F09E") ||
                       Matches(file, 93896, "6B9DB507AC40CF70AF249E5C60E546966F2C61728F084DADC982D6016794B859") ||
                       Matches(file, 26833, "0E452BDB6CD440AD23201CDC8F3D8C4F5973285A62D885185B27759DFAAA9175") ||
                       Matches(file, 26272, "89AF5AA9B080B09E36CDE71822A8A0CF47A60A93C9A03F6757C64CC64BBB5324") ||
                       Matches(file, 26183, "B1463B832639BEBDB7800FBEEB522694F83C37BC037B0CE4B35187CA927F143F") ||
                       Matches(file, 25885, "9C5B784344F27C82C1AD335D7F1CE74AF96AD1509EB4A0E379AF89ED7C622DEF") ||
                       Matches(file, 18693, "174BD737EC4E7B002FB6D0069E967374ACF50BF466824D9830B280BCB95CB5ED") ||
                       Matches(file, 18681, "15F2350B9E13998C688282A9690A4DF6317A9803066B9B34C320037F814BE04D") ||
                       Matches(file, 18555, "00B0DB8826DE1B8CFD3517BFD1BEE5F82E46538B824B1038106FC7B700D3B8B4"),
        _ => false
    };

    private static bool Matches(string file, int size, string hash)
    {
        var info = new FileInfo(file);
        if (info.LinkTarget != null || !info.Exists || info.Length != size) return false;
        using var stream = info.OpenRead();
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Compatible(RuntimeLayout layout)
    {
        var root = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(layout), "@deepseek-ai");
        var local = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(layout), "@deepseek-ai");
        bool MatchAny(string module, params (int Length, string Digest)[] candidates)
        {
            // web profile 下存在同名模块覆盖目录或符号链接时一律判定为不兼容。
            var overrideDir = Path.Combine(local, module);
            if (Directory.Exists(overrideDir) || new DirectoryInfo(overrideDir).LinkTarget != null ||
                new FileInfo(overrideDir).LinkTarget != null) return false;
            var filePath = Path.Combine(root, module, "lib", "client.js");
            foreach (var (length, digest) in candidates)
                if (Matches(filePath, length, digest))
                    return true;
            return false;
        }
        return MatchAny("dsh-client-ui-settings-shell", (10720, "0eaca76066ddb98bcef399e1fa1f8829cee1d60ae0d714d11af1a54ede433e8b")) &&
               MatchAny("dsh-client-ui-settings-general",
                   // DSH 0.3.0-rc.5 与 0.3.0-rc.3 仅版本号字面量不同，宿主设置挂载契约一致。
                   (102080, "5d71a7bc3985ff9320ea05a6f8808793251b8326176b79d9a89a24625dd6b968"),
                   (102080, "e3652e85705f34221938b962fbcec64e23ded4f3de0ed25f12156d3f5eb8661e")) &&
               MatchAny("dsh-client-ui-open-in-app", (44093, "f6560387ffe09f02fad9a516fa5dbaa710d1a90edc43650a9ec7002a1fd5a78f")) &&
               MatchAny("dsh-client-ui-sidebar-files", (126907, "41a853471a596dbbe9b7d1f6988fdabb47a95629c4ba4826499ba80ec87a70fd")) &&
               MatchAny("dsh-client-ui-primitives", (1653580, "61ee51dd5af12681961a3c2f7ad7d98596b721c663afb6682c0c3cb281213d2b"));
    }

    public static string? Prepare(RuntimeLayout layout, Action<string>? notify)
    {
        string? Skip(string code) { notify?.Invoke(code); return null; }
        try
        {
            if (!Compatible(layout)) return Skip("HOST_BRIDGE_INCOMPATIBLE");
            if (!Install(layout)) return Skip("HOST_BRIDGE_CONFLICT");
            notify?.Invoke("HOST_BRIDGE_STAGED");
            return Overlay;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Skip("HOST_BRIDGE_INSTALL_FAILED");
        }
    }

    internal static bool Install(RuntimeLayout layout) => Install(layout, null);

    internal static bool Install(RuntimeLayout layout, Func<string, string, bool>? isPreviousManaged)
    {
        var path = layout.UserDataDir;
        // 逐级检查到 node_modules 的每一层目录，任何一层是符号链接都拒绝写入。
        foreach (var part in new[] { ".dsh", "profiles", RuntimeConstants.DshWebProfile, "node_modules" })
        {
            path = Path.Combine(path, part);
            if (new DirectoryInfo(path).LinkTarget != null) return false;
        }

        // 检查 profile 级配置文件：禁止符号链接、超过 1 MiB 的体积，或已含本插件标识。
        var profile = GuestPluginService.WebProfileHostDir(layout);
        foreach (var name in new[] { "cordis.patch.yml", "cordis.yml", "package.json" })
        {
            var file = new FileInfo(Path.Combine(profile, name));
            if (file.LinkTarget != null || file.Exists && (file.Length > 1024 * 1024 ||
                File.ReadAllText(file.FullName).Contains(Package, StringComparison.Ordinal))) return false;
        }

        // 读取嵌入资源并做 SHA-256 自检，任何缺失或篡改都直接失败。
        var assets = new Dictionary<string, byte[]>();
        foreach (var (name, digest) in Pins)
        {
            using var resource = typeof(HostBridgePlugin).Assembly.GetManifestResourceStream(ResourcePrefix + name);
            if (resource == null) return false;
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            var bytes = buffer.ToArray();
            if (Convert.ToHexString(SHA256.HashData(bytes)) != digest) return false;
            assets.Add(name, bytes);
        }
        assets.Add("enable.yml", Encoding.UTF8.GetBytes(
            $"# DSH Mobile managed v1\n- insert:\n    - id: {Package}\n      name: '{Package}'\n"));

        var target = Path.Combine(path, Package);
        if (new DirectoryInfo(target).LinkTarget != null || File.Exists(target)) return false;
        var upgrade = Directory.Exists(target);
        bool Complete() => new DirectoryInfo(target).LinkTarget == null &&
            Directory.EnumerateFileSystemEntries(target).Take(assets.Count + 1).Count() == assets.Count;
        bool Current(string name) => Matches(Path.Combine(target, name), assets[name].Length,
            Convert.ToHexString(SHA256.HashData(assets[name])));
        // 仅单元测试可注入历史受管判定，生产路径始终只认 Previous 白名单。
        bool Managed(string name) => Previous(name, Path.Combine(target, name)) ||
            isPreviousManaged?.Invoke(name, Path.Combine(target, name)) == true;
        if (upgrade)
        {
            if (!Complete()) return false;
            if (assets.Keys.All(Current)) return true;
            // 上次中断可能留下已知版本文件混合；仅当全部为当前或历史已知哈希时才允许原地升级。
            if (!assets.Keys.All(name => Current(name) || Managed(name))) return false;
        }

        // 先写入带随机后缀的暂存目录，再整目录移动或逐文件替换，避免出现半成品目录。
        var stage = Path.Combine(path, ".host-bridge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var (name, bytes) in assets)
            {
                using var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write);
                output.Write(bytes);
            }
            if (!upgrade)
            {
                Directory.Move(stage, target);
                return true;
            }
            foreach (var name in assets.Keys)
            {
                if (Current(name)) continue;
                var file = Path.Combine(target, name);
                if (!Complete() || !Managed(name)) return false;
                File.Move(Path.Combine(stage, name), file, overwrite: true);
            }
            return Complete() && assets.Keys.All(Current);
        }
        finally
        {
            if (Directory.Exists(stage) && new DirectoryInfo(stage).LinkTarget == null)
            {
                foreach (var name in assets.Keys) File.Delete(Path.Combine(stage, name));
                Directory.Delete(stage);
            }
        }
    }
}
