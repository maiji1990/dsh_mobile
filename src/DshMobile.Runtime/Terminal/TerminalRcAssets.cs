using System.Text;

namespace DshMobile.Runtime.Terminal;

/// <summary>Result of staging the managed terminal rc file (failures never pretend success).</summary>
public sealed record TerminalRcStageResult(bool Ok, string? HostPath, string? ErrorCode, string? ErrorMessage)
{
    public static TerminalRcStageResult Success(string hostPath) => new(true, hostPath, null, null);

    public static TerminalRcStageResult Failure(string code, string message) => new(false, null, code, message);
}

/// <summary>
/// Host-managed terminal rc (<c>dsh-terminal.bashrc</c>) staged into the writable guest-cache directory. It enables a
/// coloured prompt and the usual colour aliases without touching the read-only Debian runtime layer or the user's
/// <c>~/.bashrc</c> (which is sourced last, so user overrides always win).
/// </summary>
public static class TerminalRcAssets
{
    public const string FileName = "dsh-terminal.bashrc";
    public const string SymlinkRefusedCode = "TERMINAL_RC_SYMLINK_REFUSED";
    public const string StageIoFailedCode = "TERMINAL_RC_STAGE_FAILED";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Managed script text: UTF-8 without BOM and LF only, so bash never reports CR as a command. It also emits the
    /// OSC 133 semantic markers (A prompt / B input / C output / D exit status) the highlighting overlay reads.
    /// </summary>
    public static readonly string Content = string.Join('\n',
    [
        "# Managed by DSH Mobile (do not edit; user overrides belong in ~/.bashrc)",
        "if [ -r /etc/profile ]; then",
        "  . /etc/profile",
        "fi",
        "if [ -r /etc/bash.bashrc ]; then",
        "  . /etc/bash.bashrc",
        "fi",
        "if [ \"${TERM:-}\" != \"dumb\" ]; then",
        "  # OSC 133 shell integration (VS Code / Ghostty / WezTerm compatible): A prompt, B input, C command accepted,",
        "  # D finished. The markers cost nothing in the shell; the app only reads them for its read-only overlay.",
        "  PS1='\\[\\033]133;A\\007\\]\\[\\033[01;32m\\]\\u@\\h\\[\\033[00m\\]:\\[\\033[01;34m\\]\\w\\[\\033[00m\\]\\$ \\[\\033]133;B\\007\\]'",
        "  PS0=$'\\033]133;C\\007'",
        "  __dsh_osc133_precmd() {",
        "    local rc=$?",
        "    printf '\\033]133;D;%d\\007' \"$rc\"",
        "    return \"$rc\"",
        "  }",
        "  case \";${PROMPT_COMMAND:-};\" in",
        "    *\";__dsh_osc133_precmd;\"*) ;;",
        "    *) PROMPT_COMMAND=\"__dsh_osc133_precmd${PROMPT_COMMAND:+; $PROMPT_COMMAND}\" ;;",
        "  esac",
        "  if command -v dircolors >/dev/null 2>&1; then",
        "    eval \"$(dircolors -b)\"",
        "  fi",
        "  if [ -z \"${LS_COLORS:-}\" ]; then",
        "    LS_COLORS='rs=0:di=01;34:ln=01;36:pi=40;33:so=01;35:do=01;35:bd=40;33;01:cd=40;33;01:or=40;31;01:ex=01;32'",
        "  fi",
        "  export LS_COLORS",
        "  alias ls='ls --color=auto'",
        "  alias ll='ls -alF --color=auto'",
        "  alias grep='grep --color=auto'",
        "  alias diff='diff --color=auto'",
        "fi",
        "if [ -r \"$HOME/.bashrc\" ]; then",
        "  . \"$HOME/.bashrc\"",
        "fi",
        string.Empty,
    ]);

    private static readonly byte[] ExpectedBytes = Utf8NoBom.GetBytes(Content);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> DirectoryLocks =
        new(StringComparer.Ordinal);

    /// <summary>Atomically stages the rc file; identical content is left untouched and symlinks are refused.</summary>
    public static TerminalRcStageResult Stage(string hostDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostDirectory);

        // Serialize concurrent terminal opens in this process: File.Move(overwrite) racing itself on Windows surfaces
        // as UnauthorizedAccessException even though the content is identical.
        var gate = DirectoryLocks.GetOrAdd(Path.GetFullPath(hostDirectory), _ => new object());
        lock (gate)
        {
            return StageCore(hostDirectory);
        }
    }

    private static TerminalRcStageResult StageCore(string hostDirectory)
    {

        string targetPath;
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(hostDirectory);
            targetPath = Path.Combine(hostDirectory, FileName);

            if (IsReparsePointOrSymlink(targetPath))
            {
                return TerminalRcStageResult.Failure(SymlinkRefusedCode, "refused to overwrite symlink at " + targetPath);
            }

            if (File.Exists(targetPath) && ContentMatches(targetPath))
            {
                return TerminalRcStageResult.Success(targetPath);
            }

            tempPath = Path.Combine(hostDirectory, "." + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(ExpectedBytes, 0, ExpectedBytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    tempPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            // Re-check right before the replace to narrow the TOCTOU window.
            if (IsReparsePointOrSymlink(targetPath))
            {
                TryDelete(tempPath);
                return TerminalRcStageResult.Failure(SymlinkRefusedCode, "refused to replace symlink at " + targetPath);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = null;
            return TerminalRcStageResult.Success(targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tempPath);
            return TerminalRcStageResult.Failure(StageIoFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static bool ContentMatches(string path)
    {
        var info = new FileInfo(path);
        if (info.Length != ExpectedBytes.Length)
        {
            return false;
        }

        return File.ReadAllBytes(path).AsSpan().SequenceEqual(ExpectedBytes);
    }

    private static bool IsReparsePointOrSymlink(string path)
    {
        if (!Path.Exists(path))
        {
            return false;
        }

        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}