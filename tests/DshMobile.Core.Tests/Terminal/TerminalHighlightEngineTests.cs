using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;

namespace DshMobile.Core.Tests.Terminal;

/// <summary>The read-only overlay (ADR-0046): zone gating, unstyled-cell masking, wide-character alignment and the row cache.</summary>
public sealed class TerminalHighlightEngineTests
{
    private static TerminalHighlightEngine NewEngine() => new();

    [Fact]
    public void AlternateScreen_IsSkippedEntirely()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR https://example.com");

        var overlay = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: true);

        Assert.Equal(0, overlay.Count);
        Assert.Null(overlay[0]);
    }

    [Fact]
    public void PromptRows_AreNeverPainted()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR https://example.com", zone: TerminalRowZone.Prompt);

        var overlay = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false);

        Assert.Null(overlay[0]);
    }

    [Fact]
    public void OutputRows_GetTheChromaRules()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR: boom", zone: TerminalRowZone.Output);

        var styles = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false)[0];

        Assert.NotNull(styles);
        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles![0]));
    }

    [Fact]
    public void UnlabelledRows_StillGetOutputRules()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("see https://example.com", zone: TerminalRowZone.Unknown);

        var styles = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false)[0];

        Assert.NotNull(styles);
        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles![4]));
    }

    [Fact]
    public void InputRow_PaintsOnlyAfterTheInputStartColumn()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("root@h:~$ ls -la", columns: 40, zone: TerminalRowZone.Input, inputStart: 10);

        var styles = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false)[0];

        Assert.NotNull(styles);
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles![0]));
        Assert.Equal(ShellInputHighlighter.ColorCommand, TextStyle.DecodeForeColor(styles[10]));
        Assert.Equal(ShellInputHighlighter.ColorShortOption, TextStyle.DecodeForeColor(styles[13]));
    }

    [Fact]
    public void InputRow_NeverRepaintsAnAlreadyStyledPrompt()
    {
        var engine = NewEngine();
        var (cells, styles) = HighlightTestRows.Cells("root@h:~$ ls", 40);
        styles[0] = TextStyle.Encode(3, TextStyle.ColorIndexBackground, 0);
        var row = new TestHighlightRow(123456, 1, TerminalRowZone.Input, 10, cells, styles);

        var overlay = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false)[0];

        Assert.NotNull(overlay);
        Assert.Equal(3, TextStyle.DecodeForeColor(overlay![0]));
    }

    [Fact]
    public void SoftWrappedInput_IsLexedAsOneCommand()
    {
        var engine = NewEngine();
        var first = HighlightTestRows.Row("echo hello |", columns: 12, zone: TerminalRowZone.Input, inputStart: 0);
        var second = HighlightTestRows.Row("grep err", columns: 12, zone: TerminalRowZone.Input, inputStart: 0);

        var overlay = engine.Highlight([first, second], TerminalHighlightOptions.Default, alternateScreen: false);

        Assert.NotNull(overlay[1]);
        Assert.Equal(ShellInputHighlighter.ColorCommand, TextStyle.DecodeForeColor(overlay[1]![0]));
    }

    [Fact]
    public void WideCharacters_MapToTheRightColumns()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("错误 ERROR", columns: 40, zone: TerminalRowZone.Output);

        var styles = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false)[0];

        Assert.NotNull(styles);

        // 错 = 0..1, 误 = 2..3 (column 3 is the continuation cell), space = 4, ERROR = 5..9.
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles![0]));
        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles[5]));
    }

    [Fact]
    public void UnchangedRows_ReuseTheCachedArray()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR: boom", zone: TerminalRowZone.Output);

        var first = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false);
        var second = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false);

        Assert.Same(first[0], second[0]);
    }

    [Fact]
    public void Invalidate_ForcesARepaint()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR: boom", zone: TerminalRowZone.Output);

        var first = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false);
        engine.Invalidate();
        var second = engine.Highlight([row], TerminalHighlightOptions.Default, alternateScreen: false);

        Assert.NotSame(first[0], second[0]);
    }

    [Fact]
    public void DisabledOptions_ProduceNoOverlay()
    {
        var engine = NewEngine();
        var row = HighlightTestRows.Row("ERROR: boom", zone: TerminalRowZone.Output);
        var options = new TerminalHighlightOptions(EnableInputHighlight: false, EnableOutputHighlight: false);

        var overlay = engine.Highlight([row], options, alternateScreen: false);

        Assert.Equal(0, overlay.Count);
    }

    [Fact]
    public void InputHighlightingOnly_LeavesOutputAlone()
    {
        var engine = NewEngine();
        var input = HighlightTestRows.Row("ls -la", columns: 20, zone: TerminalRowZone.Input, inputStart: 0);
        var output = HighlightTestRows.Row("ERROR", columns: 20, zone: TerminalRowZone.Output);
        var options = new TerminalHighlightOptions(EnableInputHighlight: true, EnableOutputHighlight: false);

        var overlay = engine.Highlight([input, output], options, alternateScreen: false);

        Assert.NotNull(overlay[0]);
        Assert.Null(overlay[1]);
    }

    [Fact]
    public void EmptyViewport_IsEmpty()
    {
        var engine = NewEngine();

        var overlay = engine.Highlight([], TerminalHighlightOptions.Default, alternateScreen: false);

        Assert.Equal(0, overlay.Count);
    }
}
