using System.ComponentModel;
using System.Diagnostics;

namespace DshMobile.Runtime.Guest;

internal interface IRootGuestLauncher
{
    GuestBackend Backend { get; }
    Task<string?> CheckAsync(CancellationToken ct);
    Task<Process> StartAsync(IReadOnlyList<string> guestArgv, IReadOnlyDictionary<string, string> env,
        string cwd, Func<ProcessStartInfo, Process?> start, CancellationToken ct);
}

/// <summary>Shared staging and environment for the local Root host and one-shot commands.</summary>
internal static class RootGuest
{
    private static readonly string[] SuPaths = ["/system/bin/su", "/system/xbin/su", "/sbin/su", "/debug_ramdisk/su"];
    internal static string? SystemSu() => SuPaths.FirstOrDefault(File.Exists);
    internal static bool IsSystemSu(string path) => Array.IndexOf(SuPaths, path) >= 0;

    internal static IRootGuestLauncher? Create(RuntimeLayout layout, GuestBackend backend) => backend switch
    {
        GuestBackend.PRoot => null,
        GuestBackend.Droidspaces => new DroidspacesLauncher(layout),
        GuestBackend.Chroot => new ChrootLauncher(layout),
        _ => throw new ArgumentOutOfRangeException(nameof(backend))
    };

    public static async Task<string?> CheckAsync(RuntimeLayout layout, IRootGuestLauncher launcher, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(layout.PilotEntryDir);
        Directory.CreateDirectory(layout.GuestCacheDir);
        Directory.CreateDirectory(layout.UserDataDir);
        if (!Directory.Exists(layout.ShimDir)) return launcher.Backend == GuestBackend.Chroot
            ? "CHROOT_ASSETS_MISSING" : "DROIDSPACES_ASSETS_MISSING";
        return await launcher.CheckAsync(ct).ConfigureAwait(false);
    }

    public static string Error(GuestBackend backend, Exception error)
    {
        var prefix = backend == GuestBackend.Chroot ? "CHROOT_" : "DROIDSPACES_";
        return error is InvalidOperationException && error.Message.StartsWith(prefix, StringComparison.Ordinal) &&
            error.Message.Length <= 80 && error.Message.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
                ? error.Message : prefix + "SPAWN_FAILED";
    }

    public static Dictionary<string, string> Environment(IReadOnlyDictionary<string, string> source)
    {
        // Android loader paths belong only to the PRoot process. Never give them to su or guest Node.
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in source)
            if (!key.StartsWith("PROOT_", StringComparison.Ordinal) && !key.StartsWith("LD_", StringComparison.Ordinal))
                result[key] = value;
        result["DSH_PERMISSION_MODE"] = "workspace-write";
        return result;
    }

    internal static void Stop(Process process)
    {
        try
        {
            if (process.HasExited) return;
            // Even a disconnected input must not skip waiting for the client.
            try { process.StandardInput.Close(); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
            if (!process.WaitForExit(3000))
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            // The owner checks HasExited before releasing process ownership.
        }
    }
}
