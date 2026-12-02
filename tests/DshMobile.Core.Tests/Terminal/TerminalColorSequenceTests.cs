#region

using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Exact byte sequences GNU ls/grep emit must decode to the expected colour index and bold flag.</summary>
public sealed class TerminalColorSequenceTests
{
    private static (TerminalEmulator Emulator, TerminalRow Row) Create()
    {
        var emulator = new TerminalEmulator(new TerminalTestHarness(), 40, 4);
        return (emulator, emulator.Buffer.GetLine(0)!);
    }

    [Fact]
    public void LsSequence_ResetThenBoldBlue_SetsIndexFourAndBold()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b[0m\u001b[01;34mbin\u001b[0m");

        var line = emulator.Buffer.GetLine(0)!;
        Assert.Equal(4, TextStyle.DecodeForeColor(line.GetStyle(0)));
        Assert.True((TextStyle.DecodeEffect(line.GetStyle(0)) & TextStyle.Bold) != 0);
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(line.GetStyle(3)));
    }

    [Fact]
    public void PlainBlue_WithoutBold_StillDecodesToIndexFour()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b[34mX");

        Assert.Equal(4, TextStyle.DecodeForeColor(emulator.Buffer.GetLine(0)!.GetStyle(0)));
    }

    [Theory]
    [InlineData(30, 0)]
    [InlineData(31, 1)]
    [InlineData(32, 2)]
    [InlineData(33, 3)]
    [InlineData(34, 4)]
    [InlineData(35, 5)]
    [InlineData(36, 6)]
    [InlineData(37, 7)]
    public void EveryBasicForegroundIndex_Decodes(int sgr, int index)
    {
        var (emulator, _) = Create();

        emulator.Append($"\u001b[{sgr}mX");

        Assert.Equal(index, TextStyle.DecodeForeColor(emulator.Buffer.GetLine(0)!.GetStyle(0)));
    }

    [Theory]
    [InlineData(40, 0)]
    [InlineData(44, 4)]
    [InlineData(47, 7)]
    public void BasicBackgroundIndex_Decodes(int sgr, int index)
    {
        var (emulator, _) = Create();

        emulator.Append($"\u001b[{sgr}mX");

        Assert.Equal(index, TextStyle.DecodeBackColor(emulator.Buffer.GetLine(0)!.GetStyle(0)));
    }

    [Fact]
    public void GrefLikeSequence_WithEraseLine_KeepsRedOnTheWordOnly()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b[01;31m\u001b[Kroot\u001b[m\u001b[K");

        var line = emulator.Buffer.GetLine(0)!;
        Assert.Equal(1, TextStyle.DecodeForeColor(line.GetStyle(0)));
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(line.GetStyle(4)));
    }
}
