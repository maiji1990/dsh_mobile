#region

using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>
///     OSC 133 semantic markers (ADR-0046): the shell announces prompt / input / output boundaries and the emulator
///     records
///     them as row metadata without changing a single byte of the stream.
/// </summary>
public sealed class TerminalOsc133Tests
{
    private const string Prompt = "root@h:~$ ";
    private const string MarkerA = "\u001b]133;A\u0007";
    private const string MarkerB = "\u001b]133;B\u0007";
    private const string MarkerC = "\u001b]133;C\u0007";
    private const string MarkerD = "\u001b]133;D;0\u0007";

    [Fact]
    public void PromptMarker_MarksThePromptRow()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerA + Prompt);

        var row = emulator.Buffer.GetLine(0)!;
        Assert.Equal(TerminalRowZone.Prompt, row.Zone);
        Assert.Equal(-1, row.InputStartColumn);
    }

    [Fact]
    public void InputMarker_RecordsTheCursorColumnAsInputStart()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerA + Prompt + MarkerB + "ls");

        var row = emulator.Buffer.GetLine(0)!;
        Assert.Equal(TerminalRowZone.Input, row.Zone);
        Assert.Equal(Prompt.Length, row.InputStartColumn);
        Assert.Equal(Prompt + "ls", row.GetText().TrimEnd());
    }

    [Fact]
    public void OutputMarker_MarksFollowingRowsAndKeepsTheTypedLineAsInput()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerA + Prompt + MarkerB + "echo hi\r\n" + MarkerC + "hello\r\n" + MarkerD);

        Assert.Equal(TerminalRowZone.Input, emulator.Buffer.GetLine(0)!.Zone);
        Assert.Equal(TerminalRowZone.Output, emulator.Buffer.GetLine(1)!.Zone);
        Assert.Equal("hello", emulator.Buffer.GetLine(1)!.GetText().TrimEnd());
    }

    [Fact]
    public void FinishMarker_ReturnsNewRowsToUnknown()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerC + "out\r\n" + MarkerD + "plain");

        Assert.Equal(TerminalRowZone.Output, emulator.Buffer.GetLine(0)!.Zone);
        Assert.Equal(TerminalRowZone.Unknown, emulator.Buffer.GetLine(1)!.Zone);
    }

    [Fact]
    public void SoftWrappedInput_InheritsTheInputZone()
    {
        var emulator = TerminalTestHarness.Create(10, 4);

        emulator.Append(MarkerB + "0123456789abcdef");

        var first = emulator.Buffer.GetLine(0)!;
        var second = emulator.Buffer.GetLine(1)!;
        Assert.True(first.LineWrap);
        Assert.Equal(TerminalRowZone.Input, first.Zone);
        Assert.Equal(TerminalRowZone.Input, second.Zone);
        Assert.Equal(0, second.InputStartColumn);
    }

    [Fact]
    public void Markers_AreNeverPrinted()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerA + Prompt + MarkerB + "ls -la" + MarkerD);

        Assert.DoesNotContain("133", emulator.GetScreenText(), StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", emulator.GetScreenText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkersWithParameters_AreStillUnderstood()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append("\u001b]133;A;special_key=1\u0007" + Prompt);

        Assert.Equal(TerminalRowZone.Prompt, emulator.Buffer.GetLine(0)!.Zone);
    }

    [Fact]
    public void MalformedMarkers_AreIgnored()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append("\u001b]133;\u0007X\u001b]133;Z\u0007Y");

        Assert.Equal("XY", emulator.GetScreenText().Split('\n')[0]);
        Assert.Equal(TerminalRowZone.Unknown, emulator.Buffer.GetLine(0)!.Zone);
    }

    [Fact]
    public void Resize_KeepsTheInputBoundary()
    {
        var emulator = TerminalTestHarness.Create(20, 5);
        emulator.Append(MarkerA + Prompt + MarkerB + "ls -la");

        emulator.Resize(40, 5);

        var row = emulator.Buffer.GetLine(0)!;
        Assert.Equal(TerminalRowZone.Input, row.Zone);
        Assert.Equal(Prompt.Length, row.InputStartColumn);
        Assert.Equal((Prompt + "ls -la").Length, row.GetText().TrimEnd().Length);
    }

    [Fact]
    public void AlternateScreen_ResetsTheActiveZone()
    {
        var emulator = TerminalTestHarness.Create();

        emulator.Append(MarkerC + "out\r\n\u001b[?1049h" + "vim\r\n\u001b[?1049l" + "after");

        Assert.False(emulator.AlternateScreenActive);
        Assert.Equal(TerminalRowZone.Unknown, emulator.Buffer.GetLine(1)!.Zone);
    }
}
