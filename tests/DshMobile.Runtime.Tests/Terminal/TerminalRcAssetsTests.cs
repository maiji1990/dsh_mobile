using System.Diagnostics;
using DshMobile.Runtime.Terminal;

namespace DshMobile.Runtime.Tests.Terminal;

/// <summary>Managed terminal rc: encoding, load order, atomic replace, idempotence, symlink refusal, bash behaviour.</summary>
public sealed class TerminalRcAssetsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "dsh-term-rc-tests-" + Guid.NewGuid().ToString("N"));

    public TerminalRcAssetsTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Stage_WritesUtf8WithoutBom_LfOnly_AndExpectedLoadOrder()
    {
        var result = TerminalRcAssets.Stage(_tempDir);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.NotNull(result.HostPath);
        Assert.True(File.Exists(result.HostPath));

        var bytes = File.ReadAllBytes(result.HostPath!);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', bytes);

        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var profileIdx = text.IndexOf("/etc/profile", StringComparison.Ordinal);
        var bashrcIdx = text.IndexOf("/etc/bash.bashrc", StringComparison.Ordinal);
        var ps1Idx = text.IndexOf("PS1=", StringComparison.Ordinal);
        var userRcIdx = text.IndexOf("$HOME/.bashrc", StringComparison.Ordinal);

        Assert.True(profileIdx >= 0 && bashrcIdx > profileIdx);
        Assert.True(ps1Idx > bashrcIdx);
        Assert.True(userRcIdx > ps1Idx, "user ~/.bashrc must be sourced last so user overrides win");

        // OSC 133 shell integration (ADR-0046): prompt/input markers live in PS1, output in PS0, exit status in
        // PROMPT_COMMAND. Nothing else may be injected into the byte stream.
        Assert.Contains("133;A", text, StringComparison.Ordinal);
        Assert.Contains("133;B", text, StringComparison.Ordinal);
        Assert.Contains("PS0=", text, StringComparison.Ordinal);
        Assert.Contains("__dsh_osc133_precmd", text, StringComparison.Ordinal);
        Assert.Contains("PROMPT_COMMAND", text, StringComparison.Ordinal);

        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void Stage_IsIdempotent_AndOverwritesStaleContent()
    {
        var first = TerminalRcAssets.Stage(_tempDir);
        Assert.True(first.Ok);
        var path = first.HostPath!;

        var pinnedTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, pinnedTime);

        var second = TerminalRcAssets.Stage(_tempDir);
        Assert.True(second.Ok);
        Assert.Equal(pinnedTime, File.GetLastWriteTimeUtc(path));

        File.WriteAllText(path, "# stale\n");
        var third = TerminalRcAssets.Stage(_tempDir);
        Assert.True(third.Ok);
        Assert.Equal(TerminalRcAssets.Content, File.ReadAllText(path));
    }

    [Fact]
    public async Task Stage_ConcurrentCalls_AllSucceedWithoutTempLeaks()
    {
        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() => TerminalRcAssets.Stage(_tempDir))).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.Ok, r.ErrorMessage));
        Assert.Equal(TerminalRcAssets.Content, File.ReadAllText(Path.Combine(_tempDir, TerminalRcAssets.FileName)));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void Stage_RefusesPreExistingSymlink_WithoutModifyingTarget()
    {
        var outside = Path.Combine(_tempDir, "outside.txt");
        File.WriteAllText(outside, "untouched");
        var linkPath = Path.Combine(_tempDir, TerminalRcAssets.FileName);

        try
        {
            File.CreateSymbolicLink(linkPath, outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // Windows without symlink privilege; Linux CI covers it.
        }

        var result = TerminalRcAssets.Stage(_tempDir);

        Assert.False(result.Ok);
        Assert.Equal(TerminalRcAssets.SymlinkRefusedCode, result.ErrorCode);
        Assert.Equal("untouched", File.ReadAllText(outside));
    }

    [Fact]
    public void BuildArguments_WithValidRcPath_UsesRcFileAndInteractive_WithoutLoginFlag()
    {
        const string rcPath = "/tmp/dsh-cache/dsh-terminal.bashrc";
        var args = TerminalShellCommand.BuildArguments(rcPath);

        Assert.Equal(["/bin/bash", "--rcfile", rcPath, "-i"], args);
        Assert.DoesNotContain("-l", args);
        Assert.DoesNotContain("--login", args);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/path.bashrc")]
    [InlineData("/tmp/../etc/passwd")]
    [InlineData("/tmp/bad\npath")]
    public void BuildArguments_WithMissingOrInvalidPath_FallsBackToLoginShell(string? invalidPath)
    {
        var args = TerminalShellCommand.BuildArguments(invalidPath);

        Assert.Equal(["/bin/bash", "-l"], args);
    }

    [Fact]
    public void BuildEnvironment_InjectsColorVars_AndPreservesExistingEntries()
    {
        var baseEnv = new Dictionary<string, string> { ["HOME"] = "/root", ["TERM"] = "dumb" };
        var env = TerminalShellCommand.BuildEnvironment(baseEnv);

        Assert.Equal("/root", env["HOME"]);
        Assert.Equal("xterm-256color", env["TERM"]);
        Assert.Equal("truecolor", env["COLORTERM"]);
        Assert.Equal("1", env["CLICOLOR"]);
    }

    [Fact]
    public void StagedRc_PassesRealBashSyntaxAndOverrideSmoke_OnLinux()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/bash"))
        {
            return;
        }

        var staged = TerminalRcAssets.Stage(_tempDir);
        Assert.True(staged.Ok);

        var syntax = RunBash(["-n", staged.HostPath!], _tempDir);
        Assert.Equal(0, syntax.ExitCode);

        var fakeHome = Path.Combine(_tempDir, "home");
        Directory.CreateDirectory(fakeHome);
        File.WriteAllText(Path.Combine(fakeHome, ".bashrc"), "PS1='CUSTOM> '\n");

        var probe = RunBash(
            ["--rcfile", staged.HostPath!, "-i", "-c", "printf 'ps1=%s ls=%s' \"$PS1\" \"$(alias ls)\""],
            fakeHome);

        Assert.Equal(0, probe.ExitCode);
        Assert.Contains("ps1=CUSTOM> ", probe.StdOut, StringComparison.Ordinal);
        Assert.Contains("--color=auto", probe.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StagedRc_EmitsOsc133Markers_AndPreservesExitStatus_OnLinux()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/bash"))
        {
            return;
        }

        var staged = TerminalRcAssets.Stage(_tempDir);
        Assert.True(staged.Ok);

        var home = Path.Combine(_tempDir, "home133");
        Directory.CreateDirectory(home);

        var psi = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["HOME"] = home;
        psi.Environment["TERM"] = "xterm-256color";
        psi.ArgumentList.Add("--rcfile");
        psi.ArgumentList.Add(staged.HostPath!);
        psi.ArgumentList.Add("-i");

        using var proc = Process.Start(psi)!;

        // bash writes the prompt (and therefore PS1's markers) to stderr, so both streams are part of the transcript.
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        proc.StandardInput.WriteLine("false");
        proc.StandardInput.WriteLine("echo RC=$?");
        proc.StandardInput.WriteLine("exit");
        proc.StandardInput.Close();
        proc.WaitForExit(5000);
        var transcript = (await stdout) + (await stderr);

        Assert.Contains("\u001b]133;A", transcript, StringComparison.Ordinal);
        Assert.Contains("\u001b]133;B", transcript, StringComparison.Ordinal);
        Assert.Contains("\u001b]133;C", transcript, StringComparison.Ordinal);
        Assert.Contains("\u001b]133;D;1", transcript, StringComparison.Ordinal);
        Assert.Contains("RC=1", transcript, StringComparison.Ordinal);
    }

    private static (int ExitCode, string StdOut) RunBash(string[] args, string homeDir)
    {
        var psi = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["HOME"] = homeDir;
        psi.Environment["TERM"] = "xterm-256color";
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(5000);
        return (proc.ExitCode, stdout);
    }
}
