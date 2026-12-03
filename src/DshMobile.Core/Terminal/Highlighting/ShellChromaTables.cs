namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
///     One command's Chroma: the subcommands worth colouring and the flags that deserve a danger colour. Data only — the
///     lexer dispatches on the command word, exactly like fast-syntax-highlighting's chroma table.
/// </summary>
public sealed class CommandChroma
{
    private readonly HashSet<string> _dangerFlags;
    private readonly HashSet<string> _subcommands;

    private CommandChroma(IEnumerable<string> subcommands, IEnumerable<string> dangerFlags)
    {
        _subcommands = new HashSet<string>(subcommands, StringComparer.Ordinal);
        _dangerFlags = new HashSet<string>(dangerFlags, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<string> Subcommands => _subcommands;

    public IReadOnlyCollection<string> DangerFlags => _dangerFlags;

    /// <summary>Chroma table keyed by the command's basename.</summary>
    public static IReadOnlyDictionary<string, CommandChroma> Table { get; } =
        new Dictionary<string, CommandChroma>(StringComparer.Ordinal)
        {
            ["git"] = new
                (
                 [
                     "status", "diff", "log", "show", "add", "commit", "push", "pull", "fetch", "checkout", "switch",
                     "branch", "merge", "rebase", "reset", "stash", "clone", "cherry-pick", "restore", "tag", "remote"
                 ],
                 ["--force", "-f", "--hard", "-D", "--no-verify"]
                ),
            ["apt"] = new
                (
                 ["update", "upgrade", "install", "remove", "purge", "autoremove", "search", "show", "list"],
                 ["purge", "--allow-downgrades"]
                ),
            ["apt-get"] = new
                (
                 ["update", "upgrade", "install", "remove", "purge", "autoremove", "search", "show", "list"],
                 ["purge", "--allow-downgrades"]
                ),
            ["dotnet"] = new
                (
                 ["build", "test", "run", "publish", "restore", "clean", "add", "remove", "tool", "workload", "pack"],
                 []
                ),
            ["npm"] = new
                (
                 ["install", "i", "ci", "run", "test", "start", "build", "uninstall", "update", "audit", "publish"],
                 ["--force"]
                ),
            ["pnpm"] = new
                (
                 ["install", "i", "add", "remove", "run", "test", "build", "update", "publish"],
                 ["--force"]
                ),
            ["rm"] = new([], ["-rf", "-fr", "-r", "-R", "--no-preserve-root"]),
            ["kill"] = new([], ["-9", "-KILL", "-SIGKILL"]),
            ["docker"] = new
                (
                 ["ps", "images", "run", "exec", "logs", "build", "pull", "push", "rm", "rmi", "compose"],
                 ["rm", "rmi", "system prune"]
                ),
            ["systemctl"] = new
                (
                 ["status", "start", "stop", "restart", "enable", "disable", "reload", "list-units"],
                 ["disable", "mask"]
                )
        };

    public bool IsSubcommand(string word)
    {
        return _subcommands.Contains(word);
    }

    public bool IsDangerFlag(string word)
    {
        return _dangerFlags.Contains(word);
    }

    public static bool TryGet(string command, out CommandChroma chroma)
    {
        return Table.TryGetValue(command, out chroma!);
    }
}

/// <summary>
///     A prefix command (<c>sudo</c>, <c>env</c>, <c>timeout</c>, …) that keeps the command slot open: the word after its
///     own
///     options and positional arguments is still the real command, so <c>sudo -u root git commit</c> still triggers git's
///     Chroma instead of painting <c>root</c> as an unknown command.
/// </summary>
public sealed class ModifierSpec
{
    private readonly HashSet<string> _valueOptions;

    private ModifierSpec(IEnumerable<string> valueOptions, int positionalArguments = 0)
    {
        _valueOptions = new HashSet<string>(valueOptions, StringComparer.Ordinal);
        PositionalArguments = positionalArguments;
    }

    /// <summary>Positional arguments this modifier consumes before the real command (e.g. <c>timeout 30</c>).</summary>
    public int PositionalArguments { get; }

    /// <summary>Prefix commands keyed by their own word.</summary>
    public static IReadOnlyDictionary<string, ModifierSpec> Table { get; } =
        new Dictionary<string, ModifierSpec>(StringComparer.Ordinal)
        {
            ["sudo"] = new
                (
                 [
                     "-u", "--user", "-g", "--group", "-C", "--close-from", "-p", "--prompt", "-h", "--host",
                     "-r", "--role", "-t", "--type", "-U", "--other-user", "-T", "--command-timeout"
                 ]
                ),
            ["doas"] = new(["-u", "-C"]),
            ["env"] = new(["-u", "--unset", "-C", "--chdir", "-S", "--split-string"]),
            ["time"] = new(["-f", "--format", "-o", "--output"]),
            ["exec"] = new(["-a"]),
            ["nohup"] = new([]),
            ["command"] = new([]),
            ["builtin"] = new([]),
            ["nice"] = new(["-n", "--adjustment"]),
            ["ionice"] = new(["-c", "-n", "-p"]),
            ["setsid"] = new([]),
            ["stdbuf"] = new(["-i", "-o", "-e"]),
            ["timeout"] = new(["-s", "--signal", "-k", "--kill-after"], 1),
            ["xargs"] = new
                (
                 [
                     "-a", "--arg-file", "-E", "--eof", "-I", "--replace", "-L", "--max-lines", "-n", "--max-args",
                     "-P", "--max-procs", "-s", "--max-chars", "-d", "--delimiter"
                 ]
                )
        };

    public bool TakesValue(string option)
    {
        return _valueOptions.Contains(option);
    }

    public static bool TryGet(string word, out ModifierSpec spec)
    {
        return Table.TryGetValue(word, out spec!);
    }
}
