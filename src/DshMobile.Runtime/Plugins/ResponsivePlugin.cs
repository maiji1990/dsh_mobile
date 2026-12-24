using System.Security.Cryptography;
using System.Text;

namespace DshMobile.Runtime.Plugins;

/// <summary>Optional local Web client. Activation is a launch argument, never a persistent profile edit.</summary>
internal static class ResponsivePlugin
{
    internal const string Package = "dshmobile-web-responsive";
    internal const string Overlay = "/root/projects/.dsh/profiles/web/node_modules/" + Package + "/enable.yml";
    private static readonly Dictionary<string, string> Pins = new()
    {
        ["package.json"] = "57B2B07AAEA4AB81233E3E7BA062F7197E8282FEFA21782D286DF5098C7B8B22",
        ["index.js"] = "633C73EA8BAB25A6B1823AA69A456DC90EE0DDD11E3D7E099264ED042096799A",
        ["client.js"] = "B932E0C4513CDC5894529D9BF33171F60BA2618EAD581BE3178CE32AFA237EDF"
    };

    private static bool Previous(string name, string file) => name switch
    {
        "package.json" => Matches(file, 358, "73D5370CED015DC9BDADB52162F37702474FE7104550A8E126D19325FBCBAB9A") ||
                          Matches(file, 358, "7A28C89383105DD33CBC52F3FD87708E70A0BBBA6760867F67D07D3B1EAEEEF3") ||
                          Matches(file, 358, "0CF0330ED307D7ABC24B5896DC35B5A3ADFCB826F13511BE214768FE2BC68194") ||
                          Matches(file, 358, "35BBC609A6918FFF7CC87F9585F5BAB32432A68A819DB7DF918C6F285D6AB792") ||
                          Matches(file, 358, "52299ECB77A54D1B4C4D60F9B8DB9B5F69397648FEDB41511C5A4D0CB7453D78") ||
                          Matches(file, 358, "AE15C5AE8E16D9F9AD2531831E485B67EBE833306DA7ABDA22F0706E4E82F653") ||
                          Matches(file, 358, "C5A4B96833E1333437FB81AEAD2C87B2A42F03981FE7445A8F382079AB4517B1") ||
                          Matches(file, 358, "BA970E30769B51D49F801DAB16D6A8F08C92D6AD716CA84D9FD68E55B5DC8F10") ||
                          Matches(file, 358, "2BFC9758205D3DF9BBB502780C7249832C0D6165C2F1178B317569DA0797E291"),
        "client.js" => Matches(file, 1179, "67CC69F9648DDB8F24D4E808F939C284A6E9AFCB2E5BA639F95234011125E7C7") ||
                       Matches(file, 5001, "31002E7AE7215BF327F77738FBF9F05D6441F010864B240FF5B954885B35DD02") ||
                       Matches(file, 4966, "C22DC4328946AA8401DDA850850E814DEDC6B6DC7C6D6B353E6701F50F65831A") ||
                       Matches(file, 5835, "B69F65DA7848F4E93BC42A2C7F56A8B08FB338DA08AEA0B60F62086D8A474764") ||
                       Matches(file, 13878, "BA07A630D3443207494C277C847488A35A622010E3A1B1F1AA29AF14738987AF") ||
                       Matches(file, 14228, "5B74CD82DA5EF66F641B5116D30D056E04DDDA3D1D2B532A54DE81D600D6268A") ||
                       Matches(file, 14828, "057D6507DB0B36150860EBBA14F2438F68C06AA1C5E698A9D497550679DC4B60") ||
                       Matches(file, 18787, "92F1E704278D57DA4A9A841DB43F1FBB3DF2BD62762E3AE9D23FF82511320BF1") ||
                       Matches(file, 18786, "B37D3CA34464699FEDE054CA7B190D81F7A74D4F6348D1C81B46AF1A0ED19404") ||
                       Matches(file, 20142, "23E52039A7F839A7E42A610BC513121B1EF27DFA416127A5F248BE9788CCFEDF") ||
                       Matches(file, 20141, "0A551894B6D82C96F4D11DF8565A159405EDC88923146906BBDA1244A896EB43"),
        _ => false
    };

    private static bool Matches(string file, int size, string hash)
    {
        var info = new FileInfo(file);
        if (info.LinkTarget != null || !info.Exists || info.Length != size) return false;
        using var stream = info.OpenRead();
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    private const string FreePackage = "dsh-opencode-free-models";

    // This checks the optional presentation target, never enables or installs the third-party provider.
    internal static bool HasKnownFreeClient(RuntimeLayout layout)
    {
        try
        {
            var modules = GuestPluginService.WebProfileNodeModulesHostDir(layout);
            var root = Path.Combine(modules, FreePackage);
            var link = new DirectoryInfo(root).LinkTarget;
            if (link != null)
            {
                // Only the profile's own pnpm store is eligible, not a linked development checkout.
                var store = Path.Combine(modules, ".pnpm");
                var version = Path.Combine(store, FreePackage + "@0.1.0");
                var nested = Path.Combine(version, "node_modules");
                var real = Path.Combine(nested, FreePackage);
                if (Path.GetFullPath(link, modules) != real ||
                    new DirectoryInfo(store).LinkTarget != null || new DirectoryInfo(version).LinkTarget != null ||
                    new DirectoryInfo(nested).LinkTarget != null || new DirectoryInfo(real).LinkTarget != null)
                    return false;
                root = real;
            }
            var lib = Path.Combine(root, "lib");
            return new DirectoryInfo(lib).LinkTarget == null &&
                Matches(Path.Combine(root, "package.json"), 1616, "B4DA9654ABDB5FFE16E671D867D03EABAA7591F2E03CB7D3C9E2B6852A3B5F4E") &&
                Matches(Path.Combine(lib, "client.cjs"), 79184, "B65EC168A4130494C5E97838ECF926A4956F298EDAED5BA0A9982E36B286B4D4");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static byte[] FreeVariant(byte[] verifiedBase)
    {
        const string marker = "const verifiedFreeModels = false;";
        var code = Encoding.UTF8.GetString(verifiedBase);
        if (!code.Contains(marker, StringComparison.Ordinal)) throw new InvalidDataException();
        return Encoding.UTF8.GetBytes(code.Replace(marker, "const verifiedFreeModels = true;", StringComparison.Ordinal));
    }

    private static bool Compatible(RuntimeLayout layout)
    {
        var root = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(layout), "@deepseek-ai");
        var local = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(layout), "@deepseek-ai");
        bool MatchAny(string module, params (int Length, string Digest)[] candidates)
        {
            if (Directory.Exists(Path.Combine(local, module))) return false;
            var filePath = Path.Combine(root, module, "lib", "client.js");
            foreach (var (length, digest) in candidates)
                if (Matches(filePath, length, digest))
                    return true;
            return false;
        }
        return MatchAny("dsh-client-ui-conversation", (734837, "6bc8a50d7032c42eca5ba2b16b73777a5cf3624fb1586ee1b98f0df95b623d53")) &&
               MatchAny("dsh-client-ui-sidebar",
                   // DSH 0.3.0-rc.5 与 0.3.0-rc.3 仅内置构建版本字符串不同，侧栏 DOM 与样式契约一致。
                   (45515, "209e6e63cace650c4ab34d38e697a8e1a65208d51eed753aa70e0dd28dece6e0"),
                   (45515, "740231709ef256538dc9e9fb83b4a8367b2fc96e4d35c98642925c4f92dae65b")) &&
               MatchAny("dsh-client-ui-plugin-manager", (421131, "9d75c17b7d3f36420020fa755d2a3d8d0d114db11eefaba7ac974dca90bfe56d")) &&
               MatchAny("dsh-client-ui-connectors",
                   // DSH 0.3.0-rc.5 与 0.3.0-rc.3 仅版本号字面量不同，连接器面板结构一致。
                   (178369, "f6cd4e79278c74d95c18d721e71e9752c05fb41625bbe7c26938a8caadd45951"),
                   (178369, "ff8b65238fa37a03923cbad38b1f33574ee81ec1bf3baec07f645d02b282fc65")) &&
               MatchAny("dsh-client-ui-cordis", (71433, "8a6a24489c98f56969b5106d32e5c13bf4d30e2e4187de2f4d758b189e840122")) &&
               MatchAny("dsh-client-ui-primitives", (1653580, "61ee51dd5af12681961a3c2f7ad7d98596b721c663afb6682c0c3cb281213d2b"));
    }

    public static string? Prepare(RuntimeLayout layout, Action<string>? notify)
    {
        string? Skip(string code) { notify?.Invoke(code); return null; }
        try
        {
            if (!Compatible(layout)) return Skip("WEB_TOUCH_INCOMPATIBLE");
            if (!Install(layout)) return Skip("WEB_TOUCH_CONFLICT");
            notify?.Invoke("WEB_TOUCH_STAGED");
            return Overlay;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Skip("WEB_TOUCH_INSTALL_FAILED");
        }
    }

    internal static bool Install(RuntimeLayout layout)
    {
        var path = layout.UserDataDir;
        foreach (var part in new[] { ".dsh", "profiles", RuntimeConstants.DshWebProfile, "node_modules" })
        {
            path = Path.Combine(path, part);
            if (new DirectoryInfo(path).LinkTarget != null) return false;
        }
        var profile = GuestPluginService.WebProfileHostDir(layout);
        foreach (var name in new[] { "cordis.patch.yml", "cordis.yml", "package.json" })
        {
            var file = new FileInfo(Path.Combine(profile, name));
            if (file.LinkTarget != null || file.Exists && (file.Length > 1024 * 1024 ||
                File.ReadAllText(file.FullName).Contains(Package, StringComparison.Ordinal))) return false;
        }

        var assets = new Dictionary<string, byte[]>();
        foreach (var (name, digest) in Pins)
        {
            using var resource = typeof(ResponsivePlugin).Assembly.GetManifestResourceStream("DshMobile.Touch." + name);
            if (resource == null) return false;
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            var bytes = buffer.ToArray();
            if (Convert.ToHexString(SHA256.HashData(bytes)) != digest) return false;
            assets.Add(name, bytes);
        }
        assets.Add("enable.yml", Encoding.UTF8.GetBytes(
            $"# DSH Mobile managed v1\n- insert:\n    - id: {Package}\n      name: '{Package}'\n"));
        var standard = assets["client.js"];
        var free = FreeVariant(standard);
        var matchFree = HasKnownFreeClient(layout);
        var other = matchFree ? standard : free;
        if (matchFree) assets["client.js"] = free;
        var target = Path.Combine(path, Package);
        if (new DirectoryInfo(target).LinkTarget != null || File.Exists(target)) return false;
        var upgrade = Directory.Exists(target);
        bool Complete() => new DirectoryInfo(target).LinkTarget == null &&
            Directory.EnumerateFileSystemEntries(target).Take(assets.Count + 1).Count() == assets.Count;
        bool Current(string name) => Matches(Path.Combine(target, name), assets[name].Length,
            Convert.ToHexString(SHA256.HashData(assets[name])));
        bool Managed(string name) => Previous(name, Path.Combine(target, name)) ||
            name == "client.js" && Matches(Path.Combine(target, name), other.Length, Convert.ToHexString(SHA256.HashData(other)));
        if (upgrade)
        {
            if (!Complete()) return false;
            if (assets.Keys.All(Current)) return true;
            // A previous interruption can leave a mix of known versions.
            if (!assets.Keys.All(name => Current(name) || Managed(name))) return false;
        }

        var stage = Path.Combine(path, ".touch-" + Guid.NewGuid().ToString("N"));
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
            foreach (var name in new[] { "client.js", "package.json" })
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
