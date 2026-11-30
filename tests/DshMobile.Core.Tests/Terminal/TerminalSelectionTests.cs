using DshMobile.Core.Terminal;

namespace DshMobile.Core.Tests.Terminal;

/// <summary>选择/按词边界（N-TERM2-04）与剪贴板策略（N-TERM2-05 的 Core 部分）。</summary>
public sealed class TerminalSelectionTests
{
    private static TerminalEmulator Create(int columns = 20, int rows = 4, TerminalClipboardPolicy? policy = null) =>
        new(new TerminalTestHarness(), columns, rows, 100, policy);

    [Fact]
    public void Selection_WithinOneLine()
    {
        var emulator = Create();
        emulator.Append("hello world");

        Assert.Equal("hello", emulator.GetSelectedText(0, 0, 4, 0));
        Assert.Equal("world", emulator.GetSelectedText(6, 0, 10, 0));
    }

    [Fact]
    public void Selection_AcrossLines_InsertsNewlineForNonWrappedRows()
    {
        var emulator = Create();
        emulator.Append("abc\r\ndef");

        Assert.Equal("abc\ndef", emulator.GetSelectedText(0, 0, 3, 1));
    }

    [Fact]
    public void Selection_JoinsWrappedRowsByDefault()
    {
        var emulator = Create(columns: 5);
        emulator.Append("abcdefghij"); // abcde / fghij, first row wrapped

        Assert.Equal("abcdefghij", emulator.GetSelectedText(0, 0, 4, 1));
        Assert.Equal("abcde\nfghij", emulator.GetSelectedText(0, 0, 4, 1, joinBackLines: false));
    }

    [Fact]
    public void Selection_KeepsWideCharactersWhole()
    {
        var emulator = Create(columns: 10);
        emulator.Append("中文abc");

        Assert.Equal("中文", emulator.GetSelectedText(0, 0, 2, 0));
        Assert.Equal("中", emulator.GetSelectedText(0, 0, 0, 0));
    }

    [Fact]
    public void WordAtLocation_ReturnsSurroundingWordOrEmptyOnSpace()
    {
        var emulator = Create();
        emulator.Append("hello world");

        Assert.Equal("hello", emulator.GetWordAtLocation(1, 0));
        Assert.Equal("world", emulator.GetWordAtLocation(8, 0));
        Assert.Equal(string.Empty, emulator.GetWordAtLocation(5, 0));
    }

    [Fact]
    public void Selection_CanReachScrollback()
    {
        var emulator = Create(columns: 10, rows: 2);
        emulator.Append("one\r\ntwo\r\nthree"); // one scrolls into the transcript

        var text = emulator.GetSelectedText(0, -1, 10, 1);

        Assert.Contains("one", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, 100, true)]
    [InlineData(false, 100, false)]
    [InlineData(true, TerminalEmulator.ClipboardMaxBytes + 1, false)]
    [InlineData(true, 0, false)]
    public void ClipboardPolicy_AppliesEnabledAndSizeBounds(bool enabled, int bytes, bool expected) =>
        Assert.Equal(expected, new TerminalClipboardPolicy(Enabled: enabled).Allows(bytes));

    [Fact]
    public void ClipboardPolicy_RequiresForegroundOnlyWhenAsked()
    {
        var policy = new TerminalClipboardPolicy(IsForeground: () => false);

        Assert.False(policy.Allows(10));
        Assert.True(new TerminalClipboardPolicy(RequireForeground: false).Allows(10));
    }

    [Fact]
    public void ClipboardPolicy_DisabledBlocksOsc52()
    {
        var output = new TerminalTestHarness();
        var emulator = new TerminalEmulator(output, 10, 3, 100, new TerminalClipboardPolicy(Enabled: false));
        var payload = Convert.ToBase64String("blocked"u8.ToArray());

        emulator.Append("\u001b]52;c;" + payload + "\u0007");

        Assert.Empty(output.ClipboardTexts);
    }
}
