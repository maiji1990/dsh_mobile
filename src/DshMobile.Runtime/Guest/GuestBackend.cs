namespace DshMobile.Runtime.Guest;

/// <summary>ADR-0056/0057. Only a native, user-confirmed choice can select a local Root backend.</summary>
public enum GuestBackend
{
    PRoot,
    Droidspaces,
    Chroot
}

/// <summary>
/// Commands can also originate outside RuntimeCoordinator (Git, plugins and the sandbox probe).
/// Pin the selected backend for the entire command. Never re-read a preference in the middle of a launch.
/// </summary>
public sealed class GuestBackendSelection
{
    private readonly Lock _gate = new();
    private GuestBackend _current;
    private int _active;

    public GuestBackend Current
    {
        get { lock (_gate) return _current; }
    }

    // Read-only device capability check. A denied or filtered /proc listing is inconclusive.
    // Starting Droidspaces always requires the separate, authoritative CLI check.
    public static string? CheckKernel()
    {
        if (!OperatingSystem.IsAndroid()) return null;
        try
        {
            return CheckNamespaces(Directory.GetFileSystemEntries("/proc/self/ns")
                .Select(path => Path.GetFileName(path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? CheckNamespaces(IEnumerable<string> names)
    {
        var present = names.ToHashSet(StringComparer.Ordinal);
        return present.Contains("mnt") && present.Contains("uts") &&
               (!present.Contains("pid") || !present.Contains("ipc"))
            ? DroidspacesLauncher.KernelUnsupported : null;
    }

    public bool TrySelect(GuestBackend backend)
    {
        lock (_gate)
        {
            if (_active != 0 || !Enum.IsDefined(backend)) return false;
            _current = backend;
            return true;
        }
    }

    internal Lease Acquire()
    {
        lock (_gate)
        {
            _active++;
            return new Lease(this, _current);
        }
    }

    internal sealed class Lease(GuestBackendSelection owner, GuestBackend backend) : IDisposable
    {
        private int _released;
        public GuestBackend Backend { get; } = backend;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (owner._gate) owner._active--;
        }
    }
}
