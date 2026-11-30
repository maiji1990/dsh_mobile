using DshMobile.Core.Terminal;

namespace DshMobile.Core.Tests.Terminal;

/// <summary>PR-TERM-1 收尾：DSR 应答、resize reflow 与随机 resize 不变量。</summary>
public sealed class TerminalResizeAndReportsTests
{
    [Fact]
    public void DeviceStatusReport_ReturnsDecxcprCursorPosition()
    {
        var output = new TerminalTestHarness();
        var emulator = new TerminalEmulator(output, 10, 5);
        emulator.Append("\u001b[2;3H");

        emulator.Append("\u001b[6n");

        Assert.Contains("\u001b[?2;3;1R", output.Written, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceStatusReport_Five_ReturnsOk()
    {
        var output = new TerminalTestHarness();
        var emulator = new TerminalEmulator(output, 10, 5);

        emulator.Append("\u001b[5n");

        Assert.Contains("\u001b[0n", output.Written, StringComparison.Ordinal);
    }

    [Fact]
    public void Reflow_JoinsWrappedLinesWhenNarrowing()
    {
        var emulator = new TerminalEmulator(new TerminalTestHarness(), 10, 4);
        emulator.Append("abcdefghijklmnopqrstuvwxyz"); // wraps at 10 columns

        emulator.Resize(5, 6);

        Assert.Equal("abcdefghijklmnopqrstuvwxyz", Text(emulator));
    }

    [Fact]
    public void Reflow_RoundTripRestoresTheSameText()
    {
        var emulator = new TerminalEmulator(new TerminalTestHarness(), 10, 4);
        emulator.Append("abcdefghijklmnopqrstuvwxyz");
        var before = Text(emulator);

        emulator.Resize(5, 6);
        emulator.Resize(10, 4);

        Assert.Equal(before, Text(emulator));
    }

    [Fact]
    public void RandomResizes_KeepEveryLetterAndTheCursorInBounds()
    {
        var random = new Random(20261130);
        var emulator = new TerminalEmulator(new TerminalTestHarness(), 12, 5);
        var text = new string([.. Enumerable.Range(0, 200).Select(_ => (char)('a' + random.Next(26)))]);

        for (var i = 0; i < text.Length; i += 17)
        {
            emulator.Append(text.Substring(i, Math.Min(17, text.Length - i)));
            var columns = random.Next(5, 21);
            var rows = random.Next(3, 9);
            emulator.Resize(columns, rows);
            Assert.InRange(emulator.CursorX, 0, columns - 1);
            Assert.InRange(emulator.CursorY, 0, rows - 1);
        }

        var restored = string.Concat(emulator.GetTranscriptText().Where(char.IsAsciiLetter));
        Assert.Equal(text, restored);
    }

    private static string Text(TerminalEmulator emulator) =>
        string.Concat(emulator.GetScreenText().Split('\n').Select(line => line.TrimEnd()));
}
