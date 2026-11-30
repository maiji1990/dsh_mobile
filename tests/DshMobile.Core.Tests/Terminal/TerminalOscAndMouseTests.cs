using System.Text;
using DshMobile.Core.Terminal;

namespace DshMobile.Core.Tests.Terminal;

/// <summary>PR-TERM-2 第三段：OSC（颜色/标题/剪贴板）、DA1、APC/DCS 消费与鼠标模式/编码。</summary>
public sealed class TerminalOscAndMouseTests
{
    private static (TerminalEmulator Emulator, TerminalTestHarness Output) Create(
        int columns = 20,
        int rows = 5,
        TerminalClipboardPolicy? clipboardPolicy = null)
    {
        var output = new TerminalTestHarness();
        var emulator = new TerminalEmulator(output, columns, rows, 100, clipboardPolicy);
        return (emulator, output);
    }

    [Fact]
    public void Osc4_SetsIndexedColorAndNotifies()
    {
        var (emulator, output) = Create();

        emulator.Append("\u001b]4;1;#ff0000\u0007");

        Assert.Equal(unchecked((int)0xffff0000), emulator.Colors[1]);
        Assert.True(output.ColorsChanged > 0);
    }

    [Fact]
    public void Osc10And11_SetForegroundAndBackground()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b]10;#010203\u0007\u001b]11;rgb:0a/0b/0c\u0007");

        Assert.Equal(unchecked((int)0xff010203), emulator.Colors[TextStyle.ColorIndexForeground]);
        Assert.Equal(unchecked((int)0xff0a0b0c), emulator.Colors[TextStyle.ColorIndexBackground]);
    }

    [Fact]
    public void Osc104_ResetsPaletteEntries()
    {
        var (emulator, _) = Create();
        emulator.Append("\u001b]4;1;#ff0000\u0007");

        emulator.Append("\u001b]104;1\u0007");

        Assert.Equal(TerminalColors.DefaultPalette[1], emulator.Colors[1]);
    }

    [Fact]
    public void Osc52_WritesBase64ClipboardText()
    {
        var (emulator, output) = Create();
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello clipboard"));

        emulator.Append("\u001b]52;c;" + payload + "\u0007");

        Assert.Equal(["hello clipboard"], output.ClipboardTexts);
    }

    [Fact]
    public void Osc52_IgnoresInvalidBase64AndReadRequests()
    {
        var (emulator, output) = Create();

        emulator.Append("\u001b]52;c;not-base64!!\u0007");
        emulator.Append("\u001b]52;c;?\u0007");

        Assert.Empty(output.ClipboardTexts);
        Assert.Equal(string.Empty, output.Written);
    }

    [Fact]
    public void Osc52_RejectsPayloadsAboveSixtyFourKiB()
    {
        var (_, output) = Create();
        var big = Convert.ToBase64String(new byte[TerminalEmulator.ClipboardMaxBytes + 1]);
        var (emulator, output2) = Create();

        emulator.Append("\u001b]52;c;" + big + "\u0007");

        Assert.Empty(output2.ClipboardTexts);
    }

    [Fact]
    public void Osc52_HonoursTheForegroundGate()
    {
        var (emulator, output) = Create(clipboardPolicy: new TerminalClipboardPolicy(IsForeground: () => false));
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("blocked"));

        emulator.Append("\u001b]52;c;" + payload + "\u0007");

        Assert.Empty(output.ClipboardTexts);
    }

    [Fact]
    public void Osc_IsTerminatedByStringTerminatorToo()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b]2;title\u001b\\");

        Assert.Equal("title", emulator.Title);
    }

    [Fact]
    public void DcsAndApcPayloads_AreConsumedAndNotPrinted()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001bP1;2;3q payload \u001b\\A");
        emulator.Append("\u001b_apc payload\u001b\\B");

        Assert.Equal("AB", emulator.GetScreenText().Split('\n')[0]);
    }

    [Fact]
    public void PrimaryDeviceAttributes_ReportsVt420Class()
    {
        var (emulator, output) = Create();

        emulator.Append("\u001b[c");

        Assert.Equal("\u001b[?64;1;2;6;9;15;18;21;22c", output.Written);
    }

    [Fact]
    public void MouseModes_TrackDecsetBits()
    {
        var (emulator, _) = Create();

        emulator.Append("\u001b[?1000h");
        Assert.Equal(MouseTrackingMode.PressRelease, emulator.MouseMode);

        emulator.Append("\u001b[?1002h");
        Assert.Equal(MouseTrackingMode.ButtonEvent, emulator.MouseMode);

        emulator.Append("\u001b[?1006h");
        Assert.True(emulator.MouseSgrProtocol);

        emulator.Append("\u001b[?1002l");
        Assert.Equal(MouseTrackingMode.None, emulator.MouseMode);
    }

    [Fact]
    public void MouseEncoding_SgrAndX10Forms()
    {
        var (emulator, _) = Create(columns: 80, rows: 24);
        Assert.Null(emulator.EncodeMouseEvent(0, 0, 0, pressed: true));

        emulator.Append("\u001b[?1000h");
        var x10 = emulator.EncodeMouseEvent(0, 0, 0, pressed: true)!;
        Assert.Equal(6, x10.Length);
        Assert.Equal("\u001b[M", x10[..3]);
        Assert.Equal((char)32, x10[3]);
        Assert.Equal((char)33, x10[4]);
        Assert.Equal((char)33, x10[5]);

        emulator.Append("\u001b[?1006h");
        Assert.Equal("\u001b[<0;1;1M", emulator.EncodeMouseEvent(0, 0, 0, pressed: true));
        Assert.Equal("\u001b[<0;1;1m", emulator.EncodeMouseEvent(0, 0, 0, pressed: false));
    }
}
