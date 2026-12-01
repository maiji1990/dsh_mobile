using System.Collections.Frozen;

namespace DshMobile.Runtime.Terminal;

/// <summary>
/// Index of the guest's <c>\$PATH</c> executables, scanned on the host side of the PRoot rootfs once per app session.
/// It feeds the input highlighter's "is this a real command?" check; a missing runtime yields an empty set, which the
/// lexer treats as unknown and never paints red.
/// </summary>
public static class GuestCommandIndex
{
    /// <summary>The directories the guest shell searches (matches <c>TerminalCommandBuilder.GuestPath</c> minus /system).</summary>
    public static readonly IReadOnlyList<string> DefaultBinDirectories =
        ["/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"];

    /// <summary>
    /// Enumerates regular executable files of <paramref name="directories"/> inside <paramref name="rootfs"/>. Missing
    /// directories and unreadable entries are skipped; the result is ordinal-case-sensitive like the guest filesystem.
    /// </summary>
    public static IReadOnlySet<string> Scan(string? rootfs, IReadOnlyList<string>? directories = null)
    {
        if (string.IsNullOrWhiteSpace(rootfs) || !Directory.Exists(rootfs))
        {
            return FrozenSet<string>.Empty;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in directories ?? DefaultBinDirectories)
        {
            var hostDirectory = Path.Combine(rootfs, directory.TrimStart('/'));
            try
            {
                if (!Directory.Exists(hostDirectory))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(hostDirectory))
                {
                    var name = Path.GetFileName(file);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (!OperatingSystem.IsWindows() && !IsExecutable(file))
                    {
                        continue;
                    }

                    names.Add(name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // A missing or unreadable directory simply contributes no names.
            }
        }

        return names.ToFrozenSet(StringComparer.Ordinal);
    }

    private static bool IsExecutable(string path)
    {
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return true; // Unreadable mode: keep the name instead of hiding a command that exists.
        }
    }
}
