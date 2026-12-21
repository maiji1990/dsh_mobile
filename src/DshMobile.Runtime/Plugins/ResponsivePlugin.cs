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
        ["package.json"] = "73D5370CED015DC9BDADB52162F37702474FE7104550A8E126D19325FBCBAB9A",
        ["index.js"] = "633C73EA8BAB25A6B1823AA69A456DC90EE0DDD11E3D7E099264ED042096799A",
        ["client.js"] = "67CC69F9648DDB8F24D4E808F939C284A6E9AFCB2E5BA639F95234011125E7C7"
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
        return Match("dsh-client-ui-plugin-manager", 421131, "9d75c17b7d3f36420020fa755d2a3d8d0d114db11eefaba7ac974dca90bfe56d") &&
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
        if (Directory.Exists(target))
            return Directory.EnumerateFileSystemEntries(target).Take(assets.Count + 1).Count() == assets.Count &&
                assets.All(pair => Matches(Path.Combine(target, pair.Key), pair.Value.Length,
                    Convert.ToHexString(SHA256.HashData(pair.Value))));

        var stage = Path.Combine(path, ".touch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var (name, bytes) in assets)
            {
                using var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write);
                output.Write(bytes);
            }
            Directory.Move(stage, target);
            return true;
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
