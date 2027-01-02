using System.Security.Cryptography;

namespace DshMobile.Runtime.Plugins;

/// <summary>Each overlay requires a complete, reviewed set of upstream lib/client.js files.</summary>
internal static class DshWebClientPins
{
    internal readonly record struct Module(string Name, int Length, string Sha256);

    private static readonly Module Primitives041Alpha2 = new("primitives", 1745676, "47d661dd88c708604b7f4a73a40f3dee72762852ea0f68b01aa8f15d478c3e2d");
    private static readonly Module Primitives04 = new("primitives", 1732058, "aaf03058e00aa002aa9d680fd3ab1e4032b4bcb8ccb559f0198c3c860c92ee2f");
    private static readonly Module Primitives03 = new("primitives", 1653580, "61ee51dd5af12681961a3c2f7ad7d98596b721c663afb6682c0c3cb281213d2b");

    // DSH 0.4.1-alpha.2.
    private static readonly Module[] Host041Alpha2 =
    [
        new("settings-shell", 10759, "eb924ab1ffe51262777153d764fb3d08a9565e204d3792d63435ee09c3dd47a0"),
        new("settings-general", 100895, "2cd46b820bf0e215c2350f1437f8d0954a94c197feb04d9f59f616f2346451ce"),
        new("open-in-app", 44516, "2e0de86bfe9788519a5305f73b3c40f1d3d1b3921df21e7c971913b7f4d062cf"),
        new("sidebar-files", 129049, "e96cb5050fa4a19de37a5292ecc184abc541d048c4c12754852066e42ba20989"),
        Primitives041Alpha2
    ];

    private static readonly Module[] Touch041Alpha2 =
    [
        new("conversation", 766043, "f63ddcc10d89d0578bc7bbc1e9823dc710089f97fb4dbfeb917aba49a9324434"),
        new("sidebar", 45473, "18fcd5da2ba96c10d25efac3234f3b528d6b5e1eb23e821460898759bce0ac09"),
        new("plugin-manager", 500892, "b4010098dfbfdb7ee2c1251074ce376c2af31f3b15c6f005807f5437faa1b29e"),
        new("connectors", 183173, "316d85f56bb7797d682b8d0a349a6dede12ec5eefe3176c0b99ace1737c5e7ce"),
        new("cordis", 71958, "cf668f5f7f50a3a1a67d8bfbab6a1a5b09c4427183b2a3b89ef6a797d49fb3c2"),
        Primitives041Alpha2
    ];

    // DSH 0.4.0-rc.1. Keep this set separate from the 0.3 clients even when individual hooks match.
    private static readonly Module[] Host04Rc1 =
    [
        new("settings-shell", 10759, "eb924ab1ffe51262777153d764fb3d08a9565e204d3792d63435ee09c3dd47a0"),
        new("settings-general", 101097, "1862aeba996e1656b5ba284460b6a25cd614197f063f1c03bfd7c99166899da2"),
        new("open-in-app", 44516, "2e0de86bfe9788519a5305f73b3c40f1d3d1b3921df21e7c971913b7f4d062cf"),
        new("sidebar-files", 129049, "e96cb5050fa4a19de37a5292ecc184abc541d048c4c12754852066e42ba20989"),
        Primitives04
    ];

    private static readonly Module[] Touch04Rc1 =
    [
        new("conversation", 736747, "35b1769faff40b2a12f1be42a3f94adea6cab73acab75c4d29d4826da0178b32"),
        new("sidebar", 45477, "443c5659d0bf06262343e2cdba8e0e8055aa35ab76b3e4df8bb2a7f8451e96ad"),
        new("plugin-manager", 500044, "840eecfb308c5f6884b806c124cf1e3c73b6e8a47c8b8e7a5b738c1f0614093e"),
        new("connectors", 183149, "5bfd46206128e5f6a59c5b03762ee8fa631623e40037d8bee18e1d701de05c04"),
        new("cordis", 71416, "0c6596edc922fa769c17cce3e95e047ff366e3b98426e694c3b714878665afca"),
        Primitives04
    ];

    // Between 0.3.0-rc.5 and rc.3 only the embedded version strings changed.
    private static Module[] Host03(Module general) =>
    [
        new("settings-shell", 10720, "0eaca76066ddb98bcef399e1fa1f8829cee1d60ae0d714d11af1a54ede433e8b"),
        general,
        new("open-in-app", 44093, "f6560387ffe09f02fad9a516fa5dbaa710d1a90edc43650a9ec7002a1fd5a78f"),
        new("sidebar-files", 126907, "41a853471a596dbbe9b7d1f6988fdabb47a95629c4ba4826499ba80ec87a70fd"),
        Primitives03
    ];

    private static Module[] Touch03(Module sidebar, Module connectors) =>
    [
        new("conversation", 734837, "6bc8a50d7032c42eca5ba2b16b73777a5cf3624fb1586ee1b98f0df95b623d53"),
        sidebar,
        new("plugin-manager", 421131, "9d75c17b7d3f36420020fa755d2a3d8d0d114db11eefaba7ac974dca90bfe56d"),
        connectors,
        new("cordis", 71433, "8a6a24489c98f56969b5106d32e5c13bf4d30e2e4187de2f4d758b189e840122"),
        Primitives03
    ];

    private static readonly Module[] Host03Rc5 = Host03(
        new("settings-general", 102080, "5d71a7bc3985ff9320ea05a6f8808793251b8326176b79d9a89a24625dd6b968"));
    private static readonly Module[] Host03Rc3 = Host03(
        new("settings-general", 102080, "e3652e85705f34221938b962fbcec64e23ded4f3de0ed25f12156d3f5eb8661e"));
    private static readonly Module[] Touch03Rc5 = Touch03(
        new("sidebar", 45515, "209e6e63cace650c4ab34d38e697a8e1a65208d51eed753aa70e0dd28dece6e0"),
        new("connectors", 178369, "f6cd4e79278c74d95c18d721e71e9752c05fb41625bbe7c26938a8caadd45951"));
    private static readonly Module[] Touch03Rc3 = Touch03(
        new("sidebar", 45515, "740231709ef256538dc9e9fb83b4a8367b2fc96e4d35c98642925c4f92dae65b"),
        new("connectors", 178369, "ff8b65238fa37a03923cbad38b1f33574ee81ec1bf3baec07f645d02b282fc65"));

    internal static bool HostBridge(RuntimeLayout layout) =>
        Matches(layout, Host041Alpha2) || Matches(layout, Host04Rc1) || Matches(layout, Host03Rc5) || Matches(layout, Host03Rc3);

    internal static bool Responsive(RuntimeLayout layout) =>
        Matches(layout, Touch041Alpha2) || Matches(layout, Touch04Rc1) || Matches(layout, Touch03Rc5) || Matches(layout, Touch03Rc3);

    internal static bool Matches(RuntimeLayout layout, ReadOnlySpan<Module> modules)
    {
        var root = Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(layout), "@deepseek-ai");
        var local = Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(layout), "@deepseek-ai");
        if (modules.IsEmpty || new DirectoryInfo(root).LinkTarget != null || new DirectoryInfo(local).LinkTarget != null)
            return false;
        foreach (var pin in modules)
        {
            var name = "dsh-client-ui-" + pin.Name;
            // A web-profile override, including a broken link, shadows the verified runtime module.
            var shadow = Path.Combine(local, name);
            if (Directory.Exists(shadow) || File.Exists(shadow) || new DirectoryInfo(shadow).LinkTarget != null ||
                new FileInfo(shadow).LinkTarget != null) return false;
            var package = Path.Combine(root, name);
            var lib = Path.Combine(package, "lib");
            if (new DirectoryInfo(package).LinkTarget != null || new DirectoryInfo(lib).LinkTarget != null)
                return false;
            var file = new FileInfo(Path.Combine(lib, "client.js"));
            if (!file.Exists || file.LinkTarget != null || file.Length != pin.Length) return false;
            using var stream = file.OpenRead();
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}
