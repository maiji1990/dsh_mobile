namespace DshMobile.Runtime.Terminal;

/// <summary>Builds the bash argv and colour environment for the sandbox terminal (pure managed, no I/O).</summary>
public static class TerminalShellCommand
{
    public const string BashPath = "/bin/bash";

    /// <summary>
    /// Bash ignores --rcfile when -l/--login is present, so the managed rc uses --rcfile path -i; the script's first
    /// lines source /etc/profile to keep the login environment.
    /// </summary>
    public static string[] BuildArguments(string? guestRcPath)
    {
        if (IsValidGuestPosixPath(guestRcPath))
        {
            return [BashPath, "--rcfile", guestRcPath!, "-i"];
        }

        return [BashPath, "-l"];
    }

    /// <summary>Adds the colour-capability variables without dropping the caller's other entries.</summary>
    public static Dictionary<string, string> BuildEnvironment(IReadOnlyDictionary<string, string>? baseEnvironment = null)
    {
        var env = baseEnvironment is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(baseEnvironment, StringComparer.Ordinal);

        env["TERM"] = "xterm-256color";
        env["COLORTERM"] = "truecolor";
        env["CLICOLOR"] = "1";
        return env;
    }

    /// <summary>Rejects relative paths, control characters and parent traversal before they reach guest argv.</summary>
    public static bool IsValidGuestPosixPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path[0] != '/')
        {
            return false;
        }

        foreach (var ch in path)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        return !path.Contains("..", StringComparison.Ordinal);
    }
}
