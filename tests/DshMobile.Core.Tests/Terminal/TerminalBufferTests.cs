using DshMobile.Core.Terminal;

namespace DshMobile.Core.Tests.Terminal;

public sealed class TerminalBufferTests
{
    [Fact]
    public void ScrollUpOneLine_MovesContentUpAndBlanksTheBottom()
    {
        var buffer = new TerminalBuffer(columns: 5, totalRows: 10, screenRows: 3);
        buffer.SetChar(0, 0, 'a', TextStyle.Normal);
        buffer.SetChar(0, 1, 'b', TextStyle.Normal);

        buffer.ScrollUpOneLine(0, 2, TextStyle.Normal);

        Assert.Equal("b", buffer.GetLine(0)!.GetText().TrimEnd());
        Assert.Equal(string.Empty, buffer.GetLine(1)!.GetText().TrimEnd());
        Assert.Equal(string.Empty, buffer.GetLine(2)!.GetText().TrimEnd());
    }

    [Fact]
    public void ScrollDownOneLine_InsertsABlankLineAtTheTop()
    {
        var buffer = new TerminalBuffer(columns: 5, totalRows: 10, screenRows: 3);
        buffer.SetChar(0, 0, 'a', TextStyle.Normal);

        buffer.ScrollDownOneLine(0, 2, TextStyle.Normal);

        Assert.Equal(string.Empty, buffer.GetLine(0)!.GetText().TrimEnd());
        Assert.Equal("a", buffer.GetLine(1)!.GetText().TrimEnd());
    }

    [Fact]
    public void Rebuild_KeepsTextWithinTheNewWidth()
    {
        var buffer = new TerminalBuffer(columns: 6, totalRows: 10, screenRows: 2);
        buffer.SetChar(0, 0, 'a', TextStyle.Normal);
        buffer.SetChar(2, 0, 'b', TextStyle.Normal);

        buffer.Rebuild(columns: 3, totalRows: 10, screenRows: 2);

        Assert.Equal("a b", buffer.GetLine(0)!.GetText());
        Assert.Equal(3, buffer.Columns);
    }

    [Fact]
    public void Transcript_IncludesScrollbackRows()
    {
        var buffer = new TerminalBuffer(columns: 4, totalRows: 10, screenRows: 2);
        buffer.SetChar(0, 0, 'x', TextStyle.Normal);
        buffer.ScrollUpOneLine(0, 1, TextStyle.Normal);

        Assert.Contains("x", buffer.GetTranscriptText(), StringComparison.Ordinal);
    }
}
