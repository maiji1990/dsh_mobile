using DshMobile.Native;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DshMobile.Runtime.Guest;

/// <summary>
/// ADR-0056. Only three fixed root commands exist. The launcher's standard input is a private,
/// two-stage protocol. No caller data reaches a command line before the drop to the ordinary account.
/// </summary>
internal sealed class DroidspacesLauncher(RuntimeLayout layout) : IDroidspacesLauncher
{
    internal const string Unavailable = "DROIDSPACES_UNAVAILABLE";
    internal const string KernelUnsupported = "DROIDSPACES_KERNEL_UNSUPPORTED";
    internal const string VersionUnsupported = "DROIDSPACES_VERSION_UNSUPPORTED";
    internal const string RootDenied = "DROIDSPACES_ROOT_DENIED";
    internal const string InfoFailed = "DROIDSPACES_INFO_FAILED";
    internal const string UnsafeContainer = "DROIDSPACES_UNSAFE_CONTAINER";
    internal const string BadIdentity = "DROIDSPACES_IDENTITY_MISMATCH";
    internal const string BadBindings = "DROIDSPACES_BIND_MISMATCH";
    internal const string LaunchFailed = "DROIDSPACES_LAUNCH_FAILED";
    internal const string TimedOut = "DROIDSPACES_TIMEOUT";
    private const string Binary = "/data/local/Droidspaces/bin/droidspaces";
    private const int MaxRequestBytes = 256 * 1024;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);
    private static readonly string[] SuPaths = ["/system/bin/su", "/system/xbin/su", "/sbin/su", "/debug_ramdisk/su"];

    // v7.6.0 container/exec.c: --user builds a quoted command for login su in a 4096-byte buffer.
    // The script is a fixed stdio/Unix process adapter. Never evaluate the input as source or shell text.
    // Stop on input EOF (including app death), signal only this invocation's process group, reap the
    // leader, and preserve the command's exit status. The daemon may be a separate process from su.
    internal const string Supervisor = """
        import os,sys,json,signal,select,subprocess,threading,shutil,time
        def fail(reason):
            print(reason)
            sys.exit(125)
        def read():
            raw=sys.stdin.buffer.readline(262145)
            if not raw.endswith(b"\n"):
                sys.exit(125)
            return json.loads(raw)
        def identity(path):
            st=os.stat(path)
            return f"{st.st_dev}:{st.st_ino}"
        uid,net,paths,node,dsh=read()
        status=dict(line.strip().split(":",1) for line in open("/proc/self/status") if ":" in line)
        if (uid<=0 or os.getresuid()!=(uid,uid,uid) or 0 in os.getresgid() or 0 in os.getgroups()
            or int(status["NoNewPrivs"])!=1 or any(int(status[k],16) for k in ("CapEff","CapPrm","CapAmb","CapInh"))
            or os.readlink("/proc/self/ns/net")!=net):
            fail("DROIDSPACES_IDENTITY_MISMATCH")
        try:
            mounts={m[4]:m[5].split(",") for m in map(str.split,open("/proc/self/mountinfo"))}
            for path,stamp,mode in paths:
                if (identity(path)!=stamp or mode not in mounts.get(path,[]) or os.path.islink(path)
                    or not os.access(path,os.X_OK | os.R_OK | (os.W_OK if mode=="rw" else 0))):
                    fail("DROIDSPACES_BIND_MISMATCH")
            if not os.access(node,os.X_OK) or not os.access(dsh,os.R_OK):
                fail("DROIDSPACES_BIND_MISMATCH")
        except OSError:
            fail("DROIDSPACES_BIND_MISMATCH")
        print("DSHM_READY")
        request=read()
        if not request:
            sys.exit(0)
        argv,env,cwd=request
        stop=False
        def cancel(*args):
            global stop
            stop=True
        for sig in (signal.SIGTERM,signal.SIGHUP,signal.SIGINT):
            signal.signal(sig,cancel)
        if stop or select.select([0],[],[],0)[0]:
            sys.exit(125)
        try:
            p=subprocess.Popen(argv,env=env,cwd=cwd,stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,bufsize=0,start_new_session=True)
        except (OSError,ValueError):
            fail("DROIDSPACES_LAUNCH_FAILED")
        def send(sig):
            try:
                os.killpg(p.pid,sig)
            except ProcessLookupError:
                pass
        def done():
            return os.waitid(os.P_PID,p.pid,os.WEXITED|os.WNOHANG|os.WNOWAIT)
        try:
            print("DSHM_STARTED")
            pipe=threading.Thread(target=shutil.copyfileobj,args=(p.stdout,sys.stdout.buffer),daemon=True)
            pipe.start()
            while not stop and not done() and not select.select([0],[],[],.1)[0]:
                pass
        finally:
            send(signal.SIGTERM)
            for i in range(20):
                if done():
                    break
                time.sleep(.05)
            send(signal.SIGKILL)
            code=p.wait()
        pipe.join(1)
        sys.exit(code if code>=0 else 128-code)
        """;

    internal static readonly string CheckCommand = "exec " + GuestCommandLine.Join([Binary, "--json", "check"]);
    internal static readonly string InfoCommand = "exec " + GuestCommandLine.Join([Binary, "--name=dshmobile", "--json", "info"]);
    internal static readonly string RunCommand = "exec " + GuestCommandLine.Join([
        Binary, "--name=dshmobile", "--user=dsh", "--stdin", "run", "--",
        "/usr/bin/setpriv", "--no-new-privs", "--", "/usr/bin/python3", "-I", "-S", "-u", "-c",
        Supervisor.ReplaceLineEndings("\n")
    ]);

    internal (string Host, string Guest, string Mode)[] Bindings =>
    [
        (layout.LayerDir("node"), "/usr/local", "ro"),
        (layout.LayerDir("dsh"), "/opt/dshapp/runtime", "ro"),
        (layout.ShimDir, RuntimeConstants.LinkShimGuestDir, "ro"),
        (layout.UserDataDir, RuntimeConstants.SandboxWorkspace, "rw"),
        (layout.GuestCacheDir, RuntimeConstants.GuestCacheDir, "rw"),
        (layout.PilotEntryDir, "/opt/pilot", "rw")
    ];

    // Upstream v7.6.0 src/cli/check.c, MUST HAVE. Even exit 0 is possible on incompatible kernels.
    // A non-zero status can explain a failure, never certify support. Optional flags such as
    // user_ns and net_ns are not prerequisites for our host-network, ordinary UID mapping.
    internal static string? CheckFailure(string json, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(json))
            return exitCode is 1 or 255 ? RootDenied : Unavailable;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object) return Unavailable;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in obj.EnumerateObject())
                if (!seen.Add(item.Name)) return Unavailable;
            int Flag(string name) => obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number &&
                prop.TryGetInt32(out var value) && value is 0 or 1 ? value : -1;
            if (Flag("root") == 0) return RootDenied;
            if (!obj.TryGetProperty("version", out var field) || field.ValueKind != JsonValueKind.String ||
                !Version.TryParse(field.GetString(), out var version) ||
                version is not { Major: 7, Minor: 6, Build: >= 0, Revision: -1 }) return VersionUnsupported;
            if (Flag("root") != 1) return Unavailable;
            var missing = false;
            foreach (var key in new[] { "kernel_version", "pid_ns", "mnt_ns", "uts_ns", "ipc_ns",
                         "pivot_root", "procfs", "sysfs", "seccomp", "requirements_met" })
            {
                var value = Flag(key);
                if (value < 0) return Unavailable;
                missing |= value == 0;
            }
            if (missing) return KernelUnsupported;
            return exitCode == 0 ? null : Unavailable;
        }
        catch (JsonException) { return Unavailable; }
    }

    internal static bool AcceptInfo(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in obj.EnumerateObject())
                if (!seen.Add(item.Name)) return false;
            bool Is(string name, string value) => obj.TryGetProperty(name, out var prop) &&
                prop.ValueKind == JsonValueKind.String && prop.ValueEquals(value);
            int Int(string name) => obj.TryGetProperty(name, out var prop) &&
                prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var number) ? number : -1;
            return Is("name", "dshmobile") && Int("pid") > 1 && Is("host_platform", "Android") &&
                Is("networking_mode", "host") && Is("hw_access", "none") && Is("selinux", "Enforcing") &&
                Is("port_forwards", "") && !seen.Contains("privileged_mode") && Int("unprivileged") == 0 &&
                Int("android_storage") == 0 && Int("sandboxing_allowed") == 0 && Int("vts_allowed") == 0 &&
                Int("x11") == 0 && Int("virgl") == 0 && Int("anland") == 0 && Int("pulseaudio") == 0 &&
                Int("bind_mount_count") == 6;
        }
        catch (JsonException) { return false; }
    }

    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        try
        {
            using var probe = await StartAsync([], new Dictionary<string, string>(), "/", Process.Start, ct)
                .ConfigureAwait(false);
            return null;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("DROIDSPACES_", StringComparison.Ordinal))
        {
            return ex.Message;
        }
    }

    // The caller starts its normal stdout/stderr drains on return.
    public async Task<Process> StartAsync(IReadOnlyList<string> guestArgv, IReadOnlyDictionary<string, string> env,
        string cwd, Func<ProcessStartInfo, Process?> start, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StartupTimeout);
        var token = timeout.Token;
        try
        {
            if (!OperatingSystem.IsAndroid() || Posix.GetUid() <= 0 ||
                SuPaths.FirstOrDefault(File.Exists) is not { } su)
                throw new InvalidOperationException(Unavailable);
            await CaptureAsync(Root(su, CheckCommand), Unavailable, token, CheckFailure).ConfigureAwait(false);
            var info = await CaptureAsync(Root(su, InfoCommand), InfoFailed, token).ConfigureAwait(false);
            if (!AcceptInfo(info)) throw new InvalidOperationException(UnsafeContainer);
            var binds = Bindings;
            if (binds.Any(b => !Directory.Exists(b.Host) || File.GetAttributes(b.Host).HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidOperationException(BadBindings);
            // /system/bin/stat runs as the app. Re-read at every spawn to catch stale mounts after a layer swap.
            // Android may permit readlink on our procfs link but deny stat of the nsfs target.
            var network = await CaptureAsync(Redirect("/system/bin/readlink", ["/proc/self/ns/net"]),
                BadIdentity, token).ConfigureAwait(false);
            var stat = Redirect("/system/bin/stat", ["-L", "-c", "%d:%i", .. binds.Select(b => b.Host)]);
            var stamps = await CaptureAsync(stat, BadBindings, token).ConfigureAwait(false);
            var header = BuildHeader(Posix.GetUid(), network.TrimEnd('\r', '\n'), stamps);
            var payload = BuildRequest(guestArgv, env, cwd);
            return await HandshakeAsync(start(Root(su, RunCommand)), header, payload, guestArgv.Count == 0, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(TimedOut);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(LaunchFailed);
        }
    }

    private static ProcessStartInfo Root(string su, string command)
    {
        var info = Redirect(su, ["-c", command]);
        info.WorkingDirectory = "/";
        info.Environment.Clear();
        info.Environment["PATH"] = "/system/bin:/system/xbin";
        return info;
    }

    private static ProcessStartInfo Redirect(string path, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true,
            RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    private static async Task<string> CaptureAsync(ProcessStartInfo info, string code, CancellationToken ct,
        Func<string, int, string?>? validate = null)
    {
        using var p = Process.Start(info) ?? throw new InvalidOperationException(code);
        try
        {
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync(ct);
            var errors = p.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            await Task.WhenAll(output, errors, p.WaitForExitAsync(ct)).WaitAsync(ct).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            if (validate?.Invoke(text, p.ExitCode) is { } failure) throw new InvalidOperationException(failure);
            if (p.ExitCode != 0) throw new InvalidOperationException(code);
            return text;
        }
        finally { Stop(p); }
    }

    internal byte[] BuildHeader(int uid, string network, string stamps)
    {
        if (!network.StartsWith("net:[", StringComparison.Ordinal) || !network.EndsWith(']') ||
            !ulong.TryParse(network.AsSpan(5, network.Length - 6), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var inode) || inode == 0)
            throw new InvalidOperationException(BadIdentity);
        var ids = stamps.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var paths = Bindings;
        if (uid <= 0 || ids.Length != paths.Length ||
            ids.Any(id => id.Split(':') is not [var dev, var ino] || !ulong.TryParse(dev, out _) || !ulong.TryParse(ino, out _)))
            throw new InvalidOperationException(BadBindings);
        using var data = new MemoryStream();
        using var writer = new Utf8JsonWriter(data);
        writer.WriteStartArray();
        writer.WriteNumberValue(uid);
        writer.WriteStringValue(network);
        writer.WriteStartArray();
        for (int i = 0; i < paths.Length; i++)
        {
            writer.WriteStartArray();
            writer.WriteStringValue(paths[i].Guest);
            writer.WriteStringValue(ids[i]);
            writer.WriteStringValue(paths[i].Mode);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WriteStringValue("/usr/local/bin/node");
        writer.WriteStringValue(RuntimeConstants.GuestDshBin);
        writer.WriteEndArray();
        writer.Flush();
        data.WriteByte((byte)'\n');
        return data.ToArray();
    }

    internal static byte[] BuildRequest(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> env, string cwd)
    {
        using var data = new MemoryStream();
        using var writer = new Utf8JsonWriter(data);
        writer.WriteStartArray();
        if (argv.Count != 0)
        {
            writer.WriteStartArray();
            foreach (var arg in argv) writer.WriteStringValue(arg);
            writer.WriteEndArray();
            writer.WriteStartObject();
            foreach (var (name, value) in DroidspacesGuest.Environment(env)) writer.WriteString(name, value);
            writer.WriteEndObject();
            writer.WriteStringValue(cwd);
        }
        writer.WriteEndArray();
        writer.Flush();
        data.WriteByte((byte)'\n');
        if (data.Length > MaxRequestBytes) throw new InvalidOperationException(LaunchFailed);
        return data.ToArray();
    }

    internal static async Task<Process> HandshakeAsync(Process? process, byte[] header, byte[] payload,
        bool probe, CancellationToken ct)
    {
        var p = process ?? throw new InvalidOperationException(LaunchFailed);
        try
        {
            await p.StandardInput.BaseStream.WriteAsync(header, ct).ConfigureAwait(false);
            var ready = await p.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false);
            if (ready != "DSHM_READY")
                throw new InvalidOperationException(ready is BadIdentity or BadBindings ? ready : LaunchFailed);
            await p.StandardInput.BaseStream.WriteAsync(payload, ct).ConfigureAwait(false);
            if (probe)
            {
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
                if (p.ExitCode != 0) throw new InvalidOperationException(LaunchFailed);
            }
            else if (await p.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false) != "DSHM_STARTED")
                throw new InvalidOperationException(LaunchFailed);
            return p;
        }
        catch
        {
            Stop(p);
            p.Dispose();
            throw;
        }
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
