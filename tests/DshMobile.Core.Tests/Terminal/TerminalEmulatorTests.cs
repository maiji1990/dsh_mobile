using DshMobile.Core.Terminal;
using static DshMobile.Core.Tests.Terminal.TerminalTestHarness;

namespace DshMobile.Core.Tests.Terminal;

public sealed class TerminalEmulatorTests
{
    [Fact]
    public void Print_WrapsAtTheLastColumn()
    {
        var emulator = Create(columns: 5, rows: 3);

        emulator.Append("abcdefg");

        var lines = emulator.GetScreenText().Split('\n');
        Assert.Equal("abcde", lines[0]);
        Assert.Equal("fg", lines[1]);
    }

    [Fact]
    public void CarriageReturnAndLineFeed_MoveTheCursor()
    {
        var emulator = Create(columns: 10, rows: 3);

        emulator.Append("ab\r\ncd");

        var lines = emulator.GetScreenText().Split('\n');
        Assert.Equal("ab", lines[0]);
        Assert.Equal("cd", lines[1]);
        Assert.Equal(2, emulator.CursorX);
        Assert.Equal(1, emulator.CursorY);
    }

    [Fact]
    public void CursorPosition_CsiH_UsesOneBasedRowsAndColumns()
    {
        var emulator = Create(columns: 10, rows: 5);

        emulator.Append("\u001b[3;4H");

        Assert.Equal(2, emulator.CursorY);
        Assert.Equal(3, emulator.CursorX);
    }

    [Fact]
    public void EraseInLine_CsiK_ClearsToTheRight()
    {
        var emulator = Create(columns: 10, rows: 2);
        emulator.Append("abcdef");
        emulator.Append("\r\u001b[3C");
        emulator.Append("\u001b[K");

        Assert.Equal("abc", emulator.GetScreenText().Split('\n')[0]);
    }

    [Fact]
    public void Sgr_SetsIndexedColourAndBold()
    {
        var emulator = Create(columns: 10, rows: 2);

        emulator.Append("\u001b[1;31mX");

        var style = emulator.Buffer.GetLine(0)!.GetStyle(0);
        Assert.Equal(1, TextStyle.DecodeForeColor(style));
        Assert.Equal(TextStyle.Bold, TextStyle.DecodeEffect(style));
    }

    [Fact]
    public void Sgr_Accepts256AndTruecolor()
    {
        var emulator = Create(columns: 10, rows: 2);

        emulator.Append("\u001b[38;5;123mA\u001b[48;2;1;2;3mB");

        var line = emulator.Buffer.GetLine(0)!;
        Assert.Equal(123, TextStyle.DecodeForeColor(line.GetStyle(0)));
        Assert.Equal(unchecked((int)0xff010203), TextStyle.DecodeBackColor(line.GetStyle(1)));
    }

    [Fact]
    public void ScrollRegion_KeepsLinesOutsideTheMargins()
    {
        var emulator = Create(columns: 10, rows: 5);
        emulator.Append("outside"); // row 0, outside the region below
        emulator.Append("\u001b[2;4r"); // region = rows 1..3 (1-based 2..4)
        emulator.Append("\u001b[3;1Hinside"); // row 2, inside the region
        emulator.Append("\n"); // row 2 -> row 3
        emulator.Append("\n"); // row 3 is the bottom margin: scroll the region up one

        var lines = emulator.GetScreenText().Split('\n');
        Assert.Equal("outside", lines[0]);
        Assert.Equal("inside", lines[1]);
        Assert.Equal(string.Empty, lines[2]);
    }

    [Fact]
    public void AlternateScreen_SwitchesAndRestoresTheMainBuffer()
    {
        var emulator = Create(columns: 10, rows: 3);
        emulator.Append("main");

        emulator.Append("\u001b[?1049h");
        Assert.True(emulator.AlternateScreenActive);
        emulator.Append("alt");

        emulator.Append("\u001b[?1049l");
        Assert.False(emulator.AlternateScreenActive);
        Assert.StartsWith("main", emulator.GetScreenText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TitleChanged_IsReportedForOscZero()
    {
        var output = new TerminalTestHarness();
        var emulator = new TerminalEmulator(output, 10, 3);

        emulator.Append("\u001b]0;hello\u0007");

        Assert.Equal("hello", emulator.Title);
        Assert.Single(output.Titles);
        Assert.Equal("hello", output.Titles[0].New);
    }

    [Fact]
    public void Utf8_SplitAcrossCalls_DecodesWithoutReplacement()
    {
        var emulator = Create(columns: 10, rows: 2);
        var bytes = System.Text.Encoding.UTF8.GetBytes("中");

        foreach (var b in bytes)
        {
            emulator.Append([b], 0, 1);
        }

        Assert.Equal("中", emulator.Buffer.GetLine(0)!.GetCellText(0));
    }

    [Fact]
    public void ApplicationModes_AreTrackedFromDecset()
    {
        var emulator = Create();

        emulator.Append("\u001b[?1h\u001b[?66h");
        Assert.True(emulator.CursorApplicationMode);
        Assert.True(emulator.KeypadApplicationMode);

        emulator.Append("\u001b[?1l\u001b[?66l");
        Assert.False(emulator.CursorApplicationMode);
        Assert.False(emulator.KeypadApplicationMode);
    }

    [Fact]
    public void CharsetDesignation_IsConsumedWithoutPrintingTheDesignator()
    {
        // Upstream ignores charset selection ("enter/exit alt charset - ignore"); the designator itself must not print.
        var emulator = Create(columns: 10, rows: 2);

        emulator.Append("\u001b(0q\u000eX\u000fY");

        Assert.Equal("qXY", emulator.GetScreenText().Split('\n')[0]);
    }

    [Fact]
    public void ChunkInvariance_OneByteAtATimeMatchesOneShot()
    {
        const string text = "abc\r\ndef\u001b[1;31mXYZ\u001b[0m\u4e2d\u6587";
        var oneShot = Create(columns: 12, rows: 4);
        var chunked = Create(columns: 12, rows: 4);

        oneShot.Append(text);
        FeedInChunks(chunked, text, chunkSize: 1);

        Assert.Equal(oneShot.GetScreenText(), chunked.GetScreenText());
        Assert.Equal(oneShot.CursorX, chunked.CursorX);
        Assert.Equal(oneShot.CursorY, chunked.CursorY);
    }
}
