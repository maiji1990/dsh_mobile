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
        ["package.json"] = "35BBC609A6918FFF7CC87F9585F5BAB32432A68A819DB7DF918C6F285D6AB792",
        ["index.js"] = "633C73EA8BAB25A6B1823AA69A456DC90EE0DDD11E3D7E099264ED042096799A",
        ["client.js"] = "B69F65DA7848F4E93BC42A2C7F56A8B08FB338DA08AEA0B60F62086D8A474764"
    };

    private static bool Previous(string name, string file) => name switch
    {
        "package.json" => Matches(file, 358, "73D5370CED015DC9BDADB52162F37702474FE7104550A8E126D19325FBCBAB9A") ||
                          Matches(file, 358, "7A28C89383105DD33CBC52F3FD87708E70A0BBBA6760867F67D07D3B1EAEEEF3") ||
                          Matches(file, 358, "0CF0330ED307D7ABC24B5896DC35B5A3ADFCB826F13511BE214768FE2BC68194"),
        "client.js" => Matches(file, 1179, "67CC69F9648DDB8F24D4E808F939C284A6E9AFCB2E5BA639F95234011125E7C7") ||
                       Matches(file, 5001, "31002E7AE7215BF327F77738FBF9F05D6441F010864B240FF5B954885B35DD02") ||
                       Matches(file, 4966, "C22DC4328946AA8401DDA850850E814DEDC6B6DC7C6D6B353E6701F50F65831A"),
        _ => false
    };

    private static bool Matches(string file, int size, string hash)
    {
        var info = new FileInfo(file);
        if (info.LinkTarget != null || !info.Exists || info.Length != size) return false;
        using var stream = info.OpenRead();
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Compatible(RuntimeLayout layout)
    {
        var root = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(layout), "@deepseek-ai");
        var local = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(layout), "@deepseek-ai");
        bool Match(string module, int length, string digest) =>
            !Directory.Exists(Path.Combine(local, module)) &&
            Matches(Path.Combine(root, module, "lib", "client.js"), length, digest);
        return Match("dsh-client-ui-conversation", 734837, "6bc8a50d7032c42eca5ba2b16b73777a5cf3624fb1586ee1b98f0df95b623d53") &&
               Match("dsh-client-ui-sidebar", 45515, "740231709ef256538dc9e9fb83b4a8367b2fc96e4d35c98642925c4f92dae65b") &&
               Match("dsh-client-ui-plugin-manager", 421131, "9d75c17b7d3f36420020fa755d2a3d8d0d114db11eefaba7ac974dca90bfe56d") &&
               Match("dsh-client-ui-primitives", 1653580, "61ee51dd5af12681961a3c2f7ad7d98596b721c663afb6682c0c3cb281213d2b");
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
        var target = Path.Combine(path, Package);
        if (new DirectoryInfo(target).LinkTarget != null || File.Exists(target)) return false;
        var upgrade = Directory.Exists(target);
        bool Complete() => new DirectoryInfo(target).LinkTarget == null &&
            Directory.EnumerateFileSystemEntries(target).Take(assets.Count + 1).Count() == assets.Count;
        bool Current(string name) => Matches(Path.Combine(target, name), assets[name].Length,
            Convert.ToHexString(SHA256.HashData(assets[name])));
        if (upgrade)
        {
            if (!Complete()) return false;
            if (assets.Keys.All(Current)) return true;
            // A previous interruption can leave a mix of known versions.
            if (!assets.Keys.All(name => Current(name) || Previous(name, Path.Combine(target, name)))) return false;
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
                if (!Complete() || !Previous(name, file)) return false;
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
