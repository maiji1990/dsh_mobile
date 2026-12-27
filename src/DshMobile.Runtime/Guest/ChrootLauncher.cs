using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using DshMobile.Native;

namespace DshMobile.Runtime.Guest;

/// <summary>ADR-0057. The installed helper prepares the namespace and irrevocably drops
/// privileges before signalling readiness. The guest request never appears in su argv.</summary>
internal sealed class ChrootLauncher(RuntimeLayout layout) : IRootGuestLauncher
{
    internal const string Helper = "libdshmobile_chroot.so";
    internal const string Invalid = "CHROOT_BAD_REQUEST";
    internal const string PathInvalid = "CHROOT_PATH_INVALID";
    internal const string Unavailable = "CHROOT_HELPER_UNAVAILABLE";
    internal const string Denied = "CHROOT_ROOT_DENIED";
    internal const string Failed = "CHROOT_SPAWN_FAILED";
    internal const string Timeout = "CHROOT_TIMEOUT";
    private const int MaxFields = 1536;
    private const int MaxBytes = 256 * 1024;
    private const string Package = "io.github.maiji1990.dshmobile";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public GuestBackend Backend => GuestBackend.Chroot;

    public Task<string?> CheckAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsAndroid()) return Task.FromResult<string?>(Unavailable);
        return Task.FromResult(Prepare(layout));
    }

    // Only the app may create missing mount points, never the elevated helper. It independently
    // opens each component with O_NOFOLLOW and pins both ends before applying any bind.
    internal static string? Prepare(RuntimeLayout layout)
    {
        try
        {
            var home = Path.Combine(layout.LayerDir("base"), "root");
            if (!Directory.Exists(home) || !File.Exists(Path.Combine(layout.LayerDir("base"), "usr", "bin", "bash")))
                return "CHROOT_BASE_MISSING";
            foreach (var dir in new[] { layout.RuntimeDir, layout.RuntimeCurrentDir, layout.LayerDir("base"), home })
                if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) return PathInvalid;
            foreach (var target in new[] { Path.Combine(home, "projects"), Path.Combine(home, ".npm"), layout.NpmCacheDir })
                if (Directory.CreateDirectory(target).Attributes.HasFlag(FileAttributes.ReparsePoint)) return PathInvalid;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return PathInvalid; }
    }

    // Resolve both identities and the command without executing or opening anything.
    internal static (ProcessStartInfo Info, string Binary) StartInfo(RuntimeLayout layout, int uid, string? su)
    {
        var package = Path.GetFileName(Path.GetDirectoryName(layout.FilesDir)) ?? "";
        var user = (uid / 100000).ToString(CultureInfo.InvariantCulture);
        var data = $"/data/user/{user}/{package}";
        if (uid % 100000 is < 10000 or > 19999 || package.Length > 120 ||
            !(package == Package || package.StartsWith(Package + ".", StringComparison.Ordinal)) ||
            package.EndsWith('.') || package.Contains("..", StringComparison.Ordinal) ||
            package.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '.') ||
            layout.FilesDir != data + "/files" || layout.CacheDir != data + "/cache")
            throw new InvalidOperationException("CHROOT_BAD_IDENTITY");

        var policy = new NativeExecutablePolicy(layout.NativeLibraryDir);
        var resolved = policy.ResolveExecutable(Helper);
        if (!resolved.Ok || resolved.Value is not { } binary || !policy.IsExecutableLocation(binary) ||
            !binary.StartsWith("/data/app/", StringComparison.Ordinal) ||
            !binary.Contains("/" + package + "-", StringComparison.Ordinal) ||
            binary != layout.NativeLibraryDir + "/" + Helper || (su is not null && !RootGuest.IsSystemSu(su)))
            throw new InvalidOperationException(Unavailable);
        var psi = new ProcessStartInfo(su ?? binary)
        {
            UseShellExecute = false, WorkingDirectory = "/", StandardInputEncoding = Utf8,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        psi.Environment.Clear();
        psi.Environment["PATH"] = "/system/bin:/system/xbin";
        if (su is null)
        {
            // An explicitly paired adbd-root operator can run the same one-shot helper.
            // No su denial is ever retried using another authorization mechanism.
            psi.ArgumentList.Add("--await");
        }
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("exec " + GuestCommandLine.Join(
                [binary, "--run", uid.ToString(CultureInfo.InvariantCulture), package]));
        }
        return (psi, binary);
    }

    internal static byte[] Request(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> env, string cwd)
    {
        if (argv.Count is 0 or > MaxFields || (argv[0], cwd) is not
            ("/usr/local/bin/node", RuntimeConstants.SandboxWorkspace) and not (ProotCommandBuilder.GuestBash, "/root"))
            throw new InvalidOperationException(Invalid);
        var clean = RootGuest.Environment(env);
        // DSH's loader otherwise copies the pinned layer's .node to our noexec /tmp.
        // Load the original read-only prebuild in place. Keep /tmp non-executable.
        clean["NARB_DISABLE_NATIVE_CACHE"] = "1";
        if (clean.Count > MaxFields - argv.Count) throw new InvalidOperationException(Invalid);
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Utf8);
        writer.Write(0);
        writer.Write(argv.Count);
        writer.Write(clean.Count);
        void Field(string value)
        {
            if (value.Contains('\0') || value.Length > MaxBytes || data.Length + Utf8.GetByteCount(value) + 1 > MaxBytes + 12)
                throw new InvalidOperationException(Invalid);
            writer.Write(Utf8.GetBytes(value));
            writer.Write((byte)0);
        }

        try
        {
            foreach (var arg in argv) Field(arg);
            foreach (var (key, value) in clean)
            {
                if (string.IsNullOrEmpty(key) || key.Contains('=')) throw new InvalidOperationException(Invalid);
                Field(key + "=" + value);
            }
        }
        catch (EncoderFallbackException) { throw new InvalidOperationException(Invalid); }
        data.Position = 0;
        writer.Write(checked((int)data.Length - 12));
        return data.ToArray();
    }

    public async Task<Process> StartAsync(IReadOnlyList<string> guestArgv, IReadOnlyDictionary<string, string> env,
        string cwd, Func<ProcessStartInfo, Process?> start, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsAndroid()) throw new InvalidOperationException(Unavailable);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var request = Request(guestArgv, env, cwd);
            var (info, binary) = StartInfo(layout, Posix.GetUid(), RootGuest.SystemSu());
            if (!File.Exists(binary) || File.GetAttributes(binary).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(Unavailable);
            return await HandshakeAsync(start(info), request, budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(Timeout);
        }
        catch (Exception e) when (e is IOException or Win32Exception or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(Failed);
        }
    }

    internal static async Task<Process> HandshakeAsync(Process? process, byte[] request, CancellationToken ct)
    {
        var p = process ?? throw new InvalidOperationException(Failed);
        async Task Expect(string expected)
        {
            var line = await p.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false);
            if (line == expected) return;
            throw new InvalidOperationException(line switch
            {
                "CHROOT_BAD_IDENTITY" or "CHROOT_NAMESPACE_UNAVAILABLE" or "CHROOT_BIND_FAILED" or
                "CHROOT_MOUNT_FAILED" or "CHROOT_TMPFS_FAILED" or "CHROOT_DEVICE_FAILED" or
                "CHROOT_ENTER_FAILED" or "CHROOT_DROP_FAILED" or "CHROOT_FD_FAILED" or
                "CHROOT_PAIR_FAILED" or "CHROOT_ROOT_REQUIRED" or "CHROOT_EXEC_FAILED" or
                PathInvalid or Denied or Invalid => line,
                null when expected == "CHROOT_READY" => Denied,
                _ => Failed
            });
        }

        try
        {
            await Expect("CHROOT_READY").ConfigureAwait(false);
            await p.StandardInput.BaseStream.WriteAsync(request, ct).ConfigureAwait(false);
            await Expect("CHROOT_STARTED").ConfigureAwait(false);
            return p;
        }
        catch
        {
            RootGuest.Stop(p);
            p.Dispose();
            throw;
        }
    }
}
