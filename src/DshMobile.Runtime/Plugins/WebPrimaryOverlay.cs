using System.Text;

namespace DshMobile.Runtime.Plugins;

/// <summary>Mask only a verifiable native installation in this launch. Never edit the persistent profile.</summary>
internal static class WebPrimaryOverlay
{
    private const string FileName = "web-primary-managed.yml";
    internal const string GuestPath = RuntimeConstants.GuestCacheDir + "/" + FileName;

    internal static string HostPath(RuntimeLayout layout) => Path.Combine(layout.GuestCacheDir, FileName);

    public static string? Prepare(RuntimeLayout layout)
    {
        var patch = GuestPluginService.WebProfilePatchFile(layout);
        if (!File.Exists(patch)) return null;
        var lines = File.ReadAllLines(patch);
        var overlay = new StringBuilder();
        Add(SduiDescribePluginInstaller.PackageName, "dshmobile-sdui-describe",
            SduiDescribePluginInstaller.PackageDirectory(layout), "SduiDescribe");
        Add(SduiAdaptersPluginInstaller.PackageName, SduiAdaptersPluginInstaller.PatchEntryId,
            SduiAdaptersPluginInstaller.PackageDirectory(layout), "SduiAdapters");
        if (overlay.Length == 0) return null; // Never reuse a stale mask.
        SduiHostPluginInstallerCore.WriteIfChanged(HostPath(layout), overlay.ToString());
        return GuestPath;

        void Add(string package, string id, string directory, string resource)
        {
            // Require the exact four-line stanza emitted by the installer. A second reference,
            // extra configuration or changed package means ownership is ambiguous.
            var index = Array.IndexOf(lines, "    - id: " + id);
            if (index < 1 || index + 2 >= lines.Length || lines[index - 1] != "- insert:" ||
                lines[index + 1] != "      name: '" + package + "'" ||
                lines[index + 2] is not ("      inject: [typert]" or "      inject: [ typert ]") ||
                lines.Count(line => line.Contains(id, StringComparison.Ordinal)) != 1) return;
            var next = lines.Skip(index + 3).FirstOrDefault(line => !string.IsNullOrWhiteSpace(line));
            if (next != null && !next.StartsWith("- ", StringComparison.Ordinal)) return;
            foreach (var file in new[] { "package.json", "index.js" })
            {
                var path = Path.Combine(directory, file);
                var embedded = SduiHostPluginInstallerCore.ReadEmbeddedResource(
                    typeof(WebPrimaryOverlay).Assembly, $"DshMobile.{resource}.{file}");
                if (embedded == null || !File.Exists(path) || new FileInfo(path).LinkTarget != null ||
                    new FileInfo(path).Length != Encoding.UTF8.GetByteCount(embedded) ||
                    File.ReadAllText(path) != embedded) return;
            }
            overlay.Append("- id: ").Append(id).Append("\n  disabled: true\n");
        }
    }
}
