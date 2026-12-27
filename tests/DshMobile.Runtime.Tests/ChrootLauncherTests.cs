using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DshMobile.Runtime.Guest;

namespace DshMobile.Runtime.Tests;

/// <summary>ADR-0057. Never invoke Android su, mount or chroot from a desktop test.</summary>
public sealed class ChrootLauncherTests
{
    private static JsonElement Vector => Repo.Vectors("chroot.json");
    private static readonly Dictionary<string, string> Empty = [];
    private const string Bash = "/usr/bin/bash";
    private const string Node = "/usr/local/bin/node";
    private const string Workspace = "/root/projects";

    private static string[] Values(string name) =>
        Vector.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToArray();

    [Fact]
    public void StartInfo_RestrictsPrivilegedArgvToTheInstalledHelperAndAppIdentity()
    {
        var v = Vector;
        var pkg = v.GetProperty("package").GetString();
        var uid = v.GetProperty("uid").GetInt32();
        var lib = v.GetProperty("lib").GetString()!;
        var exe = lib + "/" + v.GetProperty("helper").GetString();
        var layout = new RuntimeLayout($"/data/user/0/{pkg}/files", $"/data/user/0/{pkg}/cache", lib);
        var (paired, helper) = ChrootLauncher.StartInfo(layout, uid, null);
        Assert.Equal(exe, helper);
        Assert.Equal(helper, paired.FileName);
        Assert.Equal(["--await"], paired.ArgumentList);
        var (su, trusted) = ChrootLauncher.StartInfo(layout, uid, "/system/bin/su");
        Assert.Equal(exe, trusted);
        Assert.Equal("/system/bin/su", su.FileName);
        Assert.Equal(["-c", $"exec '{exe}' '--run' '{uid}' '{pkg}'"], su.ArgumentList);
        foreach (var psi in new[] { su, paired })
        {
            Assert.False(psi.UseShellExecute);
            Assert.True(psi.RedirectStandardOutput && psi.RedirectStandardError && psi.RedirectStandardInput);
            Assert.Equal("/", psi.WorkingDirectory);
            Assert.Equal("PATH", Assert.Single(psi.Environment).Key);
            Assert.Equal("/system/bin:/system/xbin", psi.Environment["PATH"]);
        }

        var secondary = new RuntimeLayout($"/data/user/10/{pkg}/files", $"/data/user/10/{pkg}/cache", lib);
        Assert.Equal(exe, ChrootLauncher.StartInfo(secondary, 1010207, null).Binary);
    }

    [Theory]
    [InlineData(0, "io.github.maiji1990.dshmobile")]
    [InlineData(2000, "io.github.maiji1990.dshmobile")]
    [InlineData(20000, "io.github.maiji1990.dshmobile")]
    [InlineData(110207, "io.github.maiji1990.dshmobile")]
    [InlineData(10207, "io.github.maiji1990.dshmobilex")]
    [InlineData(10207, "io.github.maiji1990.dshmobile..test")]
    [InlineData(10207, "io.github.maiji1990.dshmobile.x'$(command)")]
    public void StartInfo_RejectsWrongUserOrPackage(int uid, string package)
    {
        var root = "/data/user/0/" + package;
        var bad = new RuntimeLayout(root + "/files", root + "/cache", Vector.GetProperty("lib").GetString()!);
        Assert.Equal("CHROOT_BAD_IDENTITY",
            Assert.Throws<InvalidOperationException>(() => ChrootLauncher.StartInfo(bad, uid, null)).Message);
    }

    [Fact]
    public void StartInfo_RejectsUntrustedHelpersAndUserSelectedSu()
    {
        var data = "/data/user/0/" + Vector.GetProperty("package").GetString();
        var lib = Vector.GetProperty("lib").GetString()!;
        RuntimeLayout Layout(string dir) => new(data + "/files", data + "/cache", dir);
        foreach (var bad in new[] { data + "/files", lib + "/../arm64", "/data/app/other-package/lib/arm64" })
            Assert.Equal(ChrootLauncher.Unavailable, Assert.Throws<InvalidOperationException>(() =>
                ChrootLauncher.StartInfo(Layout(bad), 10207, "/system/bin/su")).Message);
        Assert.Equal(ChrootLauncher.Unavailable, Assert.Throws<InvalidOperationException>(() =>
            ChrootLauncher.StartInfo(Layout(lib), 10207, data + "/files/su")).Message);
    }

    [Fact]
    public void Request_EncodesLiteralUtf8AndEmptyArgumentsAfterFilteringTheEnvironment()
    {
        var argv = Values("argv");
        var env = Vector.GetProperty("environment").EnumerateObject().ToDictionary(k => k.Name, k => k.Value.GetString()!);
        var request = ChrootLauncher.Request(argv, env, "/root");
        Assert.Equal(request.Length - 12, BinaryPrimitives.ReadInt32LittleEndian(request));
        Assert.Equal(argv.Length, BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4)));
        var clean = Values("guestFields");
        Assert.Equal(clean.Length, BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(8)));
        var fields = Encoding.UTF8.GetString(request.AsSpan(12)).Split('\0');
        Assert.Equal(argv, fields[..argv.Length]);
        Assert.Equal("", fields[^1]);
        Assert.Equal(clean.Order(StringComparer.Ordinal), fields[argv.Length..^1].Order(StringComparer.Ordinal));
        Assert.Equal("unrestricted", env["DSH_PERMISSION_MODE"]);
        Assert.NotEmpty(ChrootLauncher.Request([Node, "--version"], Empty, Workspace));
    }

    [Fact]
    public void Request_RejectsAmbiguousFramesWrongEntrypointsAndOversizedInput()
    {
        void Invalid(string[] argv, Dictionary<string, string>? env = null, string cwd = "/root") =>
            Assert.Equal(ChrootLauncher.Invalid, Assert.Throws<InvalidOperationException>(() =>
                ChrootLauncher.Request(argv, env ?? Empty, cwd)).Message);
        Invalid([]);
        Invalid(["/system/bin/sh"]);
        Invalid([Bash], cwd: Workspace);
        Invalid([Node], cwd: "/root");
        Invalid([Bash, "before\0after"]);
        Invalid([Bash, "\ud800"]);
        Invalid([Bash], new() { [""] = "bad" });
        Invalid([Bash], new() { ["INVALID=KEY"] = "" });
        Invalid([Bash], new() { ["A"] = "a\0X=x" });
        var max = Vector.GetProperty("maxBytes").GetInt32();
        var count = Vector.GetProperty("maxFields").GetInt32();
        var initial = ChrootLauncher.Request([Bash, ""], Empty, "/root");
        var remaining = max - (initial.Length - 12);
        var boundary = new string('a', remaining);
        Assert.Equal(max + 12, ChrootLauncher.Request([Bash, boundary], Empty, "/root").Length);
        Invalid([Bash, boundary + "b"]);
        Invalid([Bash, new string('例', remaining / 2)]);
        // The two pinned environment fields also count against the limit.
        Assert.NotEmpty(ChrootLauncher.Request([Bash, .. Enumerable.Repeat("", count - 3)], Empty, "/root"));
        Invalid([Bash, .. Enumerable.Repeat("", count - 2)]);
    }

    [Fact]
    public void Prepare_OnlyCreatesMountPointsUnderAnInstalledDebian()
    {
        using var root = new WorkingDirectory();
        var layout = root.Layout;
        var home = Path.Combine(layout.LayerDir("base"), "root");
        Assert.Equal("CHROOT_BASE_MISSING", ChrootLauncher.Prepare(layout));
        Assert.False(Directory.Exists(home));
        Directory.CreateDirectory(home);
        var bin = Directory.CreateDirectory(Path.Combine(layout.LayerDir("base"), "usr", "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "bash"), "");
        Assert.Null(ChrootLauncher.Prepare(layout));
        Assert.True(Directory.Exists(Path.Combine(home, "projects")));
        Assert.True(Directory.Exists(Path.Combine(home, ".npm")));
        Assert.True(Directory.Exists(layout.NpmCacheDir));
        Assert.Null(ChrootLauncher.Prepare(layout));
        Directory.Delete(Path.Combine(home, "projects"));
        File.WriteAllText(Path.Combine(home, "projects"), "preserved");
        Assert.Equal(ChrootLauncher.PathInvalid, ChrootLauncher.Prepare(layout));
        Assert.Equal("preserved", File.ReadAllText(Path.Combine(home, "projects")));
    }

    [Fact]
    public async Task ChrootSession_NeverFallsBackToAnAvailablePRootOrPty()
    {
        using var root = new WorkingDirectory();
        var layout = root.Layout;
        Assert.True(layout.Backends.TrySelect(GuestBackend.Chroot));
        var process = new ProotGuestProcess(layout);
        var ct = TestContext.Current.CancellationToken;
        var result = await process.ExecuteAsync("/usr/bin/id", [], new(), ct);
        Assert.False(result.Ok);
        Assert.Equal("CHROOT_ASSETS_MISSING", result.Error);
        Directory.CreateDirectory(layout.ShimDir);
        result = await process.ExecuteAsync("/usr/bin/id", [], new(), ct);
        Assert.False(result.Ok);
        Assert.Equal(ChrootLauncher.Unavailable, result.Error);
        var ex = await Assert.ThrowsAsync<GuestPtyException>(() => process.OpenPtyAsync(new(), 32, 80, ct));
        Assert.Equal("CHROOT_PTY_UNAVAILABLE", ex.Code);
        using (var lease = layout.Backends.Acquire())
        {
            Assert.Equal(GuestBackend.Chroot, lease.Backend);
            Assert.False(layout.Backends.TrySelect(GuestBackend.Droidspaces));
            Assert.False(layout.Backends.TrySelect(GuestBackend.PRoot));
        }
        Assert.True(layout.Backends.TrySelect(GuestBackend.PRoot));
    }

    private sealed class WorkingDirectory : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("dshm-chroot-").FullName;
        public RuntimeLayout Layout => new(Path.Combine(_dir, "files"), Path.Combine(_dir, "cache"), Path.Combine(_dir, "lib"));
        public void Dispose() => Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task Handshake_TransfersOneBinaryFrameAfterReadyAndPreservesEarlyOutput()
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        var frame = ChrootLauncher.Request(Values("argv"), Empty, "/root");
        var child = Fixture("""
            const input = process.stdin;
            let bytes = Buffer.alloc(0);
            input.on('data', chunk => {
              bytes = Buffer.concat([bytes,chunk]);
              if (bytes.length >= 12 && bytes.length === bytes.readUInt32LE(0)+12) {
                process.stdout.write('CHROOT_STARTED\n'+bytes.toString('hex')+'\n');
              }
            });
            input.on('end', () => process.exitCode = 23);
            process.stdout.write('CHROOT_READY\n');
            """);
        using var running = await ChrootLauncher.HandshakeAsync(child, frame, budget.Token);
        Assert.Same(child, running);
        Assert.Equal(Convert.ToHexStringLower(frame), await running.StandardOutput.ReadLineAsync(budget.Token));
        RootGuest.Stop(running);
        Assert.True(running.HasExited);
        Assert.Equal(23, running.ExitCode);
    }

    [Fact]
    public async Task Handshake_PropagatesOnlyKnownFailureCodesAndNeverTreatsReadyAsExecSuccess()
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var frame = ChrootLauncher.Request([Bash], Empty, "/root");
        async Task Rejected(string status, string expected)
        {
            var line = JsonSerializer.Serialize(status);
            var js = $"process.stdout.write({line}); process.stdin.resume()";
            using var process = Fixture(js);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ChrootLauncher.HandshakeAsync(process, frame, budget.Token));
            Assert.Equal(expected, ex.Message);
        }

        foreach (var code in Values("errors")) await Rejected(code + "\n", code);
        await Rejected("CHROOT_READY\nCHROOT_EXEC_FAILED\n", "CHROOT_EXEC_FAILED");
        await Rejected("CHROOT_READY\nCHROOT_UNKNOWN\n", ChrootLauncher.Failed);
        await Rejected("stderr with a private token\n", ChrootLauncher.Failed);
        using var exited = Fixture("process.exit(1)");
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChrootLauncher.HandshakeAsync(exited, frame, budget.Token));
        Assert.Equal(ChrootLauncher.Denied, denied.Message);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChrootLauncher.HandshakeAsync(null, frame, budget.Token));
        Assert.Equal(ChrootLauncher.Failed, missing.Message);
    }

    [Fact]
    public async Task Handshake_CancellationBeforeReadyClosesTheWaitingClientWithoutSendingTheFrame()
    {
        using var root = new WorkingDirectory();
        var result = Path.Combine(root.Layout.FilesDir, "before-ready");
        Directory.CreateDirectory(root.Layout.FilesDir);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var child = Fixture($$"""
            const fs = require('fs');
            let length = 0;
            process.stdin.on('data', c => length += c.length);
            process.stdin.on('end', () => fs.writeFileSync({{JsonSerializer.Serialize(result)}}, String(length)));
            process.stderr.write('waiting\n');
            """);
        cancel.CancelAfter(TimeSpan.FromSeconds(12));
        Assert.Equal("waiting", await child.StandardError.ReadLineAsync(cancel.Token));
        var pending = ChrootLauncher.HandshakeAsync(child, [1, 2, 3], cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal("0", File.ReadAllText(result));
    }

    private static Process Fixture(string script)
    {
        var info = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("-e");
        info.ArgumentList.Add(script);
        return Process.Start(info) ?? throw new InvalidOperationException("No Node test process.");
    }
}
