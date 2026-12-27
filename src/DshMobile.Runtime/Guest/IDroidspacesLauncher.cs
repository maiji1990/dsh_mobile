using System.Diagnostics;

namespace DshMobile.Runtime.Guest;

internal interface IDroidspacesLauncher
{
    Task<string?> CheckAsync(CancellationToken ct);
    Task<Process> StartAsync(IReadOnlyList<string> guestArgv, IReadOnlyDictionary<string, string> env,
        string cwd, Func<ProcessStartInfo, Process?> start, CancellationToken ct);
}

/// <summary>Shared staging and environment for the local Droidspaces host and one-shot commands.</summary>
internal static class DroidspacesGuest
{
    public static async Task<string?> CheckAsync(RuntimeLayout layout, IDroidspacesLauncher launcher, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(layout.PilotEntryDir);
        Directory.CreateDirectory(layout.GuestCacheDir);
        Directory.CreateDirectory(layout.UserDataDir);
        if (!Directory.Exists(layout.ShimDir)) return "DROIDSPACES_ASSETS_MISSING";
        return await launcher.CheckAsync(ct).ConfigureAwait(false);
    }

    public static string Error(Exception error) =>
        error is InvalidOperationException && error.Message.StartsWith("DROIDSPACES_", StringComparison.Ordinal) &&
        error.Message.Length <= 80 && error.Message.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
            ? error.Message : "DROIDSPACES_SPAWN_FAILED";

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
}
