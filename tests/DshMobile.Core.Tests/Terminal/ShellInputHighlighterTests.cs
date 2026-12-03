#region

using DshMobile.Core.Terminal.Highlighting;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Command-line lexer (ADR-0046): quote state, prefix commands, the command slot and per-command Chroma.</summary>
public sealed class ShellInputHighlighterTests
{
    private static List<(string Text, int Color)> Tokens(string text, IReadOnlySet<string>? known = null)
    {
        return ShellInputHighlighter.Highlight(text, known)
                                    .Select(span => (text.Substring(span.Start, span.Length), span.ColorIndex))
                                    .ToList();
    }

    private static int ColorOf(string text, string token, IReadOnlySet<string>? known = null)
    {
        return ShellInputHighlighter.Highlight(text, known)
                                    .Where(span => text.Substring(span.Start, span.Length) == token)
                                    .Select(span => (int?)span.ColorIndex)
                                    .FirstOrDefault() ?? -1;
    }

    [Fact]
    public void PipelineWithPrefixCommands_ColoursEveryToken()
    {
        const string input = "sudo FOO=bar git push --force origin main | grep -E \"err|warn\"";

        var tokens = Tokens(input);

        Assert.Contains(("sudo", ShellInputHighlighter.ColorModifier), tokens);
        Assert.Contains(("FOO", ShellInputHighlighter.ColorAssignment), tokens);
        Assert.Contains(("git", ShellInputHighlighter.ColorCommand), tokens);
        Assert.Contains(("push", ShellInputHighlighter.ColorSubcommand), tokens);
        Assert.Contains(("--force", ShellInputHighlighter.ColorDanger), tokens);
        Assert.Contains(("|", ShellInputHighlighter.ColorOperator), tokens);
        Assert.Contains(("grep", ShellInputHighlighter.ColorCommand), tokens);
        Assert.Contains(("-E", ShellInputHighlighter.ColorShortOption), tokens);
        Assert.Contains(("\"err|warn\"", ShellInputHighlighter.ColorString), tokens);
    }

    [Fact]
    public void SingleQuotes_DoNotExpandVariables()
    {
        const string input = "echo '$HOME'";

        var tokens = Tokens(input);

        Assert.Contains(("'$HOME'", ShellInputHighlighter.ColorString), tokens);
        Assert.DoesNotContain(tokens, token => token.Color == ShellInputHighlighter.ColorVariable);
    }

    [Fact]
    public void DoubleQuotes_ExpandVariablesInsideTheString()
    {
        const string input = "echo \"hi $USER\"";

        var tokens = Tokens(input);

        Assert.Contains(("\"hi ", ShellInputHighlighter.ColorString), tokens);
        Assert.Contains(("$USER", ShellInputHighlighter.ColorVariable), tokens);
        Assert.Contains(("\"", ShellInputHighlighter.ColorString), tokens);
    }

    [Fact]
    public void UnclosedQuote_IsMarkedAsAnError()
    {
        const string input = "echo 'abc";

        var tokens = Tokens(input);

        Assert.Contains(("'abc", ShellInputHighlighter.ColorUnclosedString), tokens);
    }

    [Fact]
    public void DangerFlagsAndPaths_AreDistinguished()
    {
        const string input = "rm -rf /tmp/a";

        var tokens = Tokens(input);

        Assert.Contains(("rm", ShellInputHighlighter.ColorCommand), tokens);
        Assert.Contains(("-rf", ShellInputHighlighter.ColorDanger), tokens);
        Assert.Contains(("/tmp/a", ShellInputHighlighter.ColorPath), tokens);
    }

    [Fact]
    public void UnknownCommand_IsRedOnlyWhenThePathIndexIsKnown()
    {
        const string input = "notacmd --help";
        IReadOnlySet<string> known = new HashSet<string>(StringComparer.Ordinal) { "ls", "grep" };

        Assert.Equal(ShellInputHighlighter.ColorUnknownCommand, ColorOf(input, "notacmd", known));
        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf(input, "notacmd"));
    }

    [Fact]
    public void Builtins_AreNeverReportedAsUnknown()
    {
        IReadOnlySet<string> known = new HashSet<string>(StringComparer.Ordinal) { "ls" };

        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf("cd /tmp", "cd", known));
        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf("export FOO=1", "export", known));
    }

    [Fact]
    public void CommentRunsToTheEndOfTheLine()
    {
        const string input = "ls -l # note";

        var tokens = Tokens(input);

        Assert.Contains(("# note", ShellInputHighlighter.ColorComment), tokens);
        Assert.Contains(("-l", ShellInputHighlighter.ColorShortOption), tokens);
    }

    [Fact]
    public void ModifierOptions_DoNotSwallowTheRealCommand()
    {
        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf("sudo -u root git status", "git"));
        Assert.Equal(ShellInputHighlighter.ColorSubcommand, ColorOf("sudo -u root git status", "status"));
        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf("timeout 30 git status", "git"));
        Assert.Equal(ShellInputHighlighter.ColorCommand, ColorOf("env FOO=1 git status", "git"));
    }

    [Fact]
    public void VariablesAndCommandSubstitution_GetTheirOwnColour()
    {
        const string input = "echo $HOME ${PATH} $? $(date)";

        var tokens = Tokens(input);

        Assert.Contains(("$HOME", ShellInputHighlighter.ColorVariable), tokens);
        Assert.Contains(("${PATH}", ShellInputHighlighter.ColorVariable), tokens);
        Assert.Contains(("$?", ShellInputHighlighter.ColorVariable), tokens);
        Assert.Contains(("$(", ShellInputHighlighter.ColorVariable), tokens);
        Assert.Contains(("date", ShellInputHighlighter.ColorCommand), tokens);
        Assert.Contains((")", ShellInputHighlighter.ColorOperator), tokens);
    }

    [Fact]
    public void ReservedWords_AndWildcards_AreRecognised()
    {
        Assert.Equal(ShellInputHighlighter.ColorReserved, ColorOf("if true; then echo x; fi", "if"));
        Assert.Equal(ShellInputHighlighter.ColorReserved, ColorOf("if true; then echo x; fi", "then"));
        Assert.Equal(ShellInputHighlighter.ColorWildcard, ColorOf("ls *.cs", "*.cs"));
    }

    [Fact]
    public void QuotedAssignmentValue_KeepsTheCommandSlotOpen()
    {
        const string input = "FOO=\"bar baz\" cmd";

        var tokens = Tokens(input);

        Assert.Contains(("FOO", ShellInputHighlighter.ColorAssignment), tokens);
        Assert.Contains(("\"bar baz\"", ShellInputHighlighter.ColorString), tokens);
        Assert.Contains(("cmd", ShellInputHighlighter.ColorCommand), tokens);
    }

    [Fact]
    public void EmptyInput_ProducesNoSpans()
    {
        Assert.Empty(ShellInputHighlighter.Highlight(string.Empty, null));
        Assert.Empty(ShellInputHighlighter.Highlight("   ", null));
    }
}
