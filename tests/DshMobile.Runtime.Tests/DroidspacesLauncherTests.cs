using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DshMobile.Native;
using DshMobile.Runtime.Guest;

namespace DshMobile.Runtime.Tests;

public sealed class DroidspacesLauncherTests
{
    private static readonly RuntimeLayout Layout = new("files", "cache", "lib");
    private static readonly DroidspacesLauncher Launcher = new(Layout);

    [Fact]
    public void Check_RecognizesThePtpAn10KernelWithAndWithoutANonzeroExit()
    {
        // Actual v7.6.0 --json check, PTP-AN10 (2026-12-26). Test data never reads the live device.
        var vectors = Repo.Vectors("droidspaces.json");
        var report = vectors.GetProperty("ptpAn10Check").GetRawText();
        Assert.Equal(DroidspacesLauncher.KernelUnsupported, DroidspacesLauncher.CheckFailure(report, 0));
        Assert.Equal(DroidspacesLauncher.KernelUnsupported, DroidspacesLauncher.CheckFailure(report, 1));
        var obj = JsonNode.Parse(report)!.AsObject();
        obj["pid_ns"] = 1;
        obj["ipc_ns"] = 1;
        obj["requirements_met"] = 1;
        Assert.Null(DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
        Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 1));
        foreach (var name in vectors.GetProperty("checkRequired").EnumerateArray())
        {
            var field = name.GetString()!;
            obj[field] = 0;
            Assert.Equal(DroidspacesLauncher.KernelUnsupported, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
            obj[field] = true;
            Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
            Assert.True(obj.Remove(field));
            Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
            obj[field] = 1;
        }
        obj["version"] = "7.6.1";
        Assert.Null(DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
        obj["version"] = "7.5.9";
        Assert.Equal(DroidspacesLauncher.VersionUnsupported, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 0));
        obj["root"] = 0;
        Assert.Equal(DroidspacesLauncher.RootDenied, DroidspacesLauncher.CheckFailure(obj.ToJsonString(), 1));
        Assert.Equal(DroidspacesLauncher.RootDenied, DroidspacesLauncher.CheckFailure("", 1));
        Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure("", 127));
        Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure("not-json", 0));
        Assert.Equal(DroidspacesLauncher.Unavailable, DroidspacesLauncher.CheckFailure("{\"root\":0," + report[1..], 0));
    }

    [Fact]
    public void Inspect_RejectsMissingMalformedOrUnsafeSettings()
    {
        var vectors = Repo.Vectors("droidspaces.json");
        var valid = vectors.GetProperty("accepted").GetRawText();
        Assert.True(DroidspacesLauncher.AcceptInfo(valid));
        Assert.False(DroidspacesLauncher.AcceptInfo("{"));
        Assert.False(DroidspacesLauncher.AcceptInfo("[]"));
        Assert.False(DroidspacesLauncher.AcceptInfo("{\"name\":\"evil\"," + valid[1..]));
        foreach (var key in vectors.GetProperty("accepted").EnumerateObject())
        {
            var obj = JsonNode.Parse(valid)!.AsObject();
            Assert.True(obj.Remove(key.Name));
            Assert.False(DroidspacesLauncher.AcceptInfo(obj.ToJsonString()));
        }
        foreach (var row in vectors.GetProperty("rejected").EnumerateArray())
        {
            var obj = JsonNode.Parse(valid)!.AsObject();
            obj[row[0].GetString()!] = JsonNode.Parse(row[1].GetRawText());
            Assert.False(DroidspacesLauncher.AcceptInfo(obj.ToJsonString()));
        }
    }

    [Fact]
    public void Mounts_UseExactPathsPermissionsAndFreshDeviceIds()
    {
        var rows = Repo.Vectors("droidspaces.json").GetProperty("binds");
        var binds = Launcher.Bindings;
        Assert.Equal(rows.GetArrayLength(), binds.Length);
        const string network = "net:[4026531840]";
        var stamps = string.Join('\n', Enumerable.Range(0, 6).Select(i => $"42:{i + 2}"));
        using var doc = JsonDocument.Parse(Launcher.BuildHeader(10345, network, stamps));
        var header = doc.RootElement;
        Assert.Equal(10345, header[0].GetInt32());
        Assert.Equal(network, header[1].GetString());
        for (int i = 0; i < binds.Length; i++)
        {
            Assert.Equal("files/" + rows[i][0].GetString(), binds[i].Host.Replace('\\', '/'));
            Assert.Equal(rows[i][1].GetString(), header[2][i][0].GetString());
            Assert.Equal($"42:{i + 2}", header[2][i][1].GetString());
            Assert.Equal(rows[i][2].GetString(), header[2][i][2].GetString());
        }
        Assert.Equal("/usr/local/bin/node", header[3].GetString());
        Assert.Equal(RuntimeConstants.GuestDshBin, header[4].GetString());
        Assert.NotEqual(Launcher.BuildHeader(10345, network, stamps),
            Launcher.BuildHeader(10345, network, stamps.Replace("42:7", "42:8")));
        foreach (var bad in new[] { "", "net:[]", "pid:[4026531840]", "net:[-1]", "net:[0]", "net:[1]\nnet:[2]" })
            Assert.Throws<InvalidOperationException>(() => Launcher.BuildHeader(10345, bad, stamps));
        Assert.Throws<InvalidOperationException>(() => Launcher.BuildHeader(10345, network, "42:2"));
        Assert.Throws<InvalidOperationException>(() => Launcher.BuildHeader(10345, network, stamps + "unknown"));
        Assert.Throws<InvalidOperationException>(() => Launcher.BuildHeader(0, network, stamps));
    }

    [Fact]
    public void SuCommands_AreFixed_AndDoNotReceiveUserDataOrEnvironment()
    {
        const string prefix = "exec '/data/local/Droidspaces/bin/droidspaces' '--name=dshmobile'";
        Assert.Equal("exec '/data/local/Droidspaces/bin/droidspaces' '--json' 'check'", DroidspacesLauncher.CheckCommand);
        Assert.Equal(prefix + " '--json' 'info'", DroidspacesLauncher.InfoCommand);
        var run = DroidspacesLauncher.RunCommand;
        Assert.StartsWith(prefix + " '--user=dsh' '--stdin' 'run' '--' '/usr/bin/setpriv' '--no-new-privs'", run);
        Assert.True(Encoding.UTF8.GetByteCount(run) < 4096);
        Assert.Contains("'/usr/bin/python3' '-I' '-S' '-u' '-c'", run);
        const string token = "secret $(id); ' \n--name=other";
        var data = DroidspacesLauncher.BuildRequest(["/usr/bin/printf", "%s", token],
            new Dictionary<string, string>
            {
                ["TOKEN"] = token, ["LD_PRELOAD"] = "ignored", ["PROOT_TMP"] = "ignored",
                ["DSH_PERMISSION_MODE"] = "danger-full-access"
            }, "/root/projects");
        Assert.DoesNotContain("secret", run);
        Assert.Single(data.Where(b => b == '\n'));
        using var doc = JsonDocument.Parse(data);
        var request = doc.RootElement;
        Assert.Equal(token, request[0][2].GetString());
        var env = request[1];
        Assert.Equal(token, env.GetProperty("TOKEN").GetString());
        Assert.False(env.TryGetProperty("LD_PRELOAD", out _));
        Assert.False(env.TryGetProperty("PROOT_TMP", out _));
        Assert.Equal("workspace-write", env.GetProperty("DSH_PERMISSION_MODE").GetString());
        Assert.Equal("/root/projects", request[2].GetString());
        Assert.Throws<InvalidOperationException>(() => DroidspacesLauncher.BuildRequest(
            [new string('a', 262144)], new Dictionary<string, string>(), "/"));
    }

    [Fact]
    public async Task MissingBackend_AndCancellation_DoNotStartAnything()
    {
        Assert.Equal(DroidspacesLauncher.Unavailable, await Launcher.CheckAsync(TestContext.Current.CancellationToken));
        using var ct = new CancellationTokenSource();
        await ct.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Launcher.StartAsync(
            ["never"], new Dictionary<string, string>(), "/", _ => throw new InvalidOperationException(), ct.Token));
    }

    // Run the exact supervisor, without su, Droidspaces, the phone or a model. The Linux fixture sends
    // its own unprivileged UID, real namespace inode, one actual bind target and two benign probe files.
    // Windows developers can opt into a local WSL run with DSHM_DROIDSPACES_WSL_TEST=1.
    public static bool HasLinux => OperatingSystem.IsLinux() && File.Exists("/usr/bin/python3") &&
        File.Exists("/usr/bin/setpriv") || OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable(
            "DSHM_DROIDSPACES_WSL_TEST") == "1";

    private static Process StartSupervisor()
    {
        var windows = OperatingSystem.IsWindows();
        var file = windows ? "wsl.exe" : "/usr/bin/setpriv";
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        if (windows)
        {
            foreach (var arg in new[] { "--cd", "/tmp", "--user", "nobody", "--exec", "/usr/bin/setpriv" })
                psi.ArgumentList.Add(arg);
        }
        else if (Posix.GetUid() == 0)
        {
            foreach (var arg in new[] { "--reuid=65534", "--regid=65534", "--clear-groups" })
                psi.ArgumentList.Add(arg);
        }
        foreach (var arg in new[] { "--no-new-privs", "--", "/usr/bin/python3", "-I", "-S", "-u", "-c" })
            psi.ArgumentList.Add(arg);
        const string fixture = """
            import os,json
            def stamp(p):
                st=os.stat(p)
                return f"{st.st_dev}:{st.st_ino}"
            print(json.dumps([os.getuid(),os.readlink("/proc/self/ns/net"),[["/dev/shm",stamp("/dev/shm"),"rw"]],"/usr/bin/python3","/etc/passwd"]))
            """;
        psi.ArgumentList.Add((fixture + "\n" + DroidspacesLauncher.Supervisor).ReplaceLineEndings("\n"));
        return Process.Start(psi)!;
    }

    private static async Task<JsonNode> HeaderAsync(Process p, CancellationToken ct)
    {
        var line = await p.StandardOutput.ReadLineAsync(ct);
        Assert.True(line is not null, line is null ? await p.StandardError.ReadToEndAsync(ct) : "");
        var header = JsonNode.Parse(line)!;
        Assert.True(header[0]!.GetValue<int>() > 0);
        return header;
    }

    private static byte[] HeaderBytes(JsonNode header) => Encoding.UTF8.GetBytes(header.ToJsonString() + "\n");

    [Fact(SkipUnless = nameof(HasLinux), Skip = "Needs Linux or an explicitly enabled WSL fixture.")]
    public async Task Supervisor_RunsAsOrdinaryUser_WithLiteralArgumentsAndExitStatus()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var p = StartSupervisor();
        var header = await HeaderAsync(p, ct);
        const string token = "arg $(id); ' --user=root";
        var payload = DroidspacesLauncher.BuildRequest(["/usr/bin/python3", "-I", "-S", "-u", "-c",
            "import os,sys;print(sys.argv[1],os.getenv('DSH_PERMISSION_MODE'),os.getcwd());print('sample-err',file=sys.stderr);sys.exit(7)", token],
            new Dictionary<string, string>(), "/tmp");
        await DroidspacesLauncher.HandshakeAsync(p, HeaderBytes(header), payload, false, ct);
        await p.WaitForExitAsync(ct);
        Assert.Equal(7, p.ExitCode);
        Assert.Equal($"{token} workspace-write /tmp", (await p.StandardOutput.ReadToEndAsync(ct)).Trim());
        Assert.Contains("sample-err", await p.StandardError.ReadToEndAsync(ct));
    }

    [Theory(SkipUnless = nameof(HasLinux), Skip = "Needs Linux or an explicitly enabled WSL fixture.")]
    [InlineData("uid", DroidspacesLauncher.BadIdentity)]
    [InlineData("namespace", DroidspacesLauncher.BadIdentity)]
    [InlineData("stale-mount", DroidspacesLauncher.BadBindings)]
    [InlineData("wrong-mode", DroidspacesLauncher.BadBindings)]
    [InlineData("no-node", DroidspacesLauncher.BadBindings)]
    [InlineData("missing-executable", DroidspacesLauncher.LaunchFailed)]
    public async Task Supervisor_RejectsUnsafeExecution(string change, string expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var p = StartSupervisor();
        var header = await HeaderAsync(p, ct);
        switch (change)
        {
            case "uid": header[0] = 0; break;
            case "namespace": header[1] = "0:1"; break;
            case "stale-mount": header[2]![0]![1] = "0:1"; break;
            case "wrong-mode": header[2]![0]![2] = "ro"; break;
            case "no-node": header[3] = "/missing-executable"; break;
        }
        var payload = DroidspacesLauncher.BuildRequest(["/missing-executable"], new Dictionary<string, string>(), "/tmp");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DroidspacesLauncher.HandshakeAsync(p, HeaderBytes(header), payload, false, ct));
        Assert.Equal(expected, failure.Message);
    }

    [Fact(SkipUnless = nameof(HasLinux), Skip = "Needs Linux or an explicitly enabled WSL fixture.")]
    public async Task Supervisor_StopClosesInputAndSignalsTheChild()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var p = StartSupervisor();
        var header = await HeaderAsync(p, ct);
        var payload = DroidspacesLauncher.BuildRequest(["/usr/bin/python3", "-I", "-S", "-u", "-c",
            "import signal,sys,time; signal.signal(signal.SIGTERM, lambda *_: sys.exit(42)); print('waiting'); time.sleep(25)"],
            new Dictionary<string, string>(), "/tmp");
        await DroidspacesLauncher.HandshakeAsync(p, HeaderBytes(header), payload, false, ct);
        Assert.Equal("waiting", await p.StandardOutput.ReadLineAsync(ct));
        DroidspacesLauncher.Stop(p);
        await p.WaitForExitAsync(ct);
        Assert.Equal(42, p.ExitCode);
        DroidspacesLauncher.Stop(p);
    }
}
