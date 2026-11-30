using DshMobile.Core.Terminal;

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Pins the AOSP key-code values and the escape sequences of <c>KeyHandler</c> (upstream 5b657c6).</summary>
public sealed class KeyHandlerTests
{
    [Theory]
    [InlineData(TerminalKey.DpadUp, 19)]
    [InlineData(TerminalKey.Enter, 66)]
    [InlineData(TerminalKey.Del, 67)]
    [InlineData(TerminalKey.Tab, 61)]
    [InlineData(TerminalKey.Escape, 111)]
    [InlineData(TerminalKey.PageUp, 92)]
    [InlineData(TerminalKey.MoveHome, 122)]
    [InlineData(TerminalKey.Insert, 124)]
    [InlineData(TerminalKey.F1, 131)]
    [InlineData(TerminalKey.F12, 142)]
    [InlineData(TerminalKey.NumLock, 143)]
    [InlineData(TerminalKey.Numpad0, 144)]
    [InlineData(TerminalKey.NumpadEnter, 160)]
    [InlineData(TerminalKey.SysRq, 120)]
    public void TerminalKeyValues_MatchAospKeyEvent(int actual, int expected) => Assert.Equal(expected, actual);

    [Fact]
    public void ArrowKeys_UseNormalOrCursorApplicationForm()
    {
        Assert.Equal("\u001b[A", KeyHandler.GetCode(TerminalKey.DpadUp, 0, cursorApplication: false, keypadApplication: false));
        Assert.Equal("\u001bOA", KeyHandler.GetCode(TerminalKey.DpadUp, 0, cursorApplication: true, keypadApplication: false));
        Assert.Equal("\u001b[B", KeyHandler.GetCode(TerminalKey.DpadDown, 0, false, false));
        Assert.Equal("\u001bOD", KeyHandler.GetCode(TerminalKey.DpadLeft, 0, true, false));
    }

    [Fact]
    public void CtrlArrow_UsesXtermModifierParameter()
    {
        var mode = KeyHandler.Modifiers(ctrl: true);

        Assert.Equal("\u001b[1;5A", KeyHandler.GetCode(TerminalKey.DpadUp, mode, false, false));
    }

    [Fact]
    public void ShiftAltCtrl_AllModifiersGiveEight()
    {
        var mode = KeyHandler.Modifiers(ctrl: true, alt: true, shift: true);

        Assert.Equal("\u001b[1;8A", KeyHandler.GetCode(TerminalKey.DpadUp, mode, false, false));
    }

    [Fact]
    public void HomeEnd_RespectCursorApplicationMode()
    {
        Assert.Equal("\u001b[H", KeyHandler.GetCode(TerminalKey.MoveHome, 0, false, false));
        Assert.Equal("\u001bOH", KeyHandler.GetCode(TerminalKey.MoveHome, 0, true, false));
        Assert.Equal("\u001b[F", KeyHandler.GetCode(TerminalKey.MoveEnd, 0, false, false));
        Assert.Equal("\u001bOF", KeyHandler.GetCode(TerminalKey.MoveEnd, 0, true, false));
    }

    [Fact]
    public void FunctionKeys_MatchXtermSequences()
    {
        Assert.Equal("\u001bOP", KeyHandler.GetCode(TerminalKey.F1, 0, false, false));
        Assert.Equal("\u001b[15~", KeyHandler.GetCode(TerminalKey.F5, 0, false, false));
        Assert.Equal("\u001b[24~", KeyHandler.GetCode(TerminalKey.F12, 0, false, false));
        Assert.Equal("\u001b[1;2P", KeyHandler.GetCode(TerminalKey.F1, KeyHandler.ModShift, false, false));
    }

    [Fact]
    public void EditingKeys_MatchXterm()
    {
        Assert.Equal("\u001b[2~", KeyHandler.GetCode(TerminalKey.Insert, 0, false, false));
        Assert.Equal("\u001b[3~", KeyHandler.GetCode(TerminalKey.ForwardDel, 0, false, false));
        Assert.Equal("\u001b[5~", KeyHandler.GetCode(TerminalKey.PageUp, 0, false, false));
        Assert.Equal("\u001b[6~", KeyHandler.GetCode(TerminalKey.PageDown, 0, false, false));
    }

    [Fact]
    public void Backspace_IsDelByDefaultAndCtrlBacksOutToBs()
    {
        Assert.Equal("\u007f", KeyHandler.GetCode(TerminalKey.Del, 0, false, false));
        Assert.Equal("\u0008", KeyHandler.GetCode(TerminalKey.Del, KeyHandler.ModCtrl, false, false));
        Assert.Equal("\u001b\u007f", KeyHandler.GetCode(TerminalKey.Del, KeyHandler.ModAlt, false, false));
    }

    [Fact]
    public void TabShiftAndEnterAlt()
    {
        Assert.Equal("\t", KeyHandler.GetCode(TerminalKey.Tab, 0, false, false));
        Assert.Equal("\u001b[Z", KeyHandler.GetCode(TerminalKey.Tab, KeyHandler.ModShift, false, false));
        Assert.Equal("\r", KeyHandler.GetCode(TerminalKey.Enter, 0, false, false));
        Assert.Equal("\u001b\r", KeyHandler.GetCode(TerminalKey.Enter, KeyHandler.ModAlt, false, false));
    }

    [Fact]
    public void SpaceAndUnknownKeys_FallThroughToTextInput()
    {
        Assert.Null(KeyHandler.GetCode(TerminalKey.Space, 0, false, false));
        Assert.Equal("\0", KeyHandler.GetCode(TerminalKey.Space, KeyHandler.ModCtrl, false, false));
        Assert.Null(KeyHandler.GetCode(29, 0, false, false)); // 'A' is ordinary text
    }

    [Fact]
    public void Numpad_UsesApplicationModeWhenEnabled()
    {
        Assert.Equal("5", KeyHandler.GetCode(TerminalKey.Numpad5, 0, false, false));
        Assert.Equal("\u001bOu", KeyHandler.GetCode(TerminalKey.Numpad5, 0, false, true));
        Assert.Equal("\u001bOM", KeyHandler.GetCode(TerminalKey.NumpadEnter, 0, false, true));
        Assert.Equal("\n", KeyHandler.GetCode(TerminalKey.NumpadEnter, 0, false, false));
    }

    [Fact]
    public void NumpadWithoutNumLock_ActsAsCursorKeysOrEditing()
    {
        Assert.Equal("\u001b[A", KeyHandler.GetCode(TerminalKey.Numpad8, 0, false, false));
        Assert.Equal("8", KeyHandler.GetCode(TerminalKey.Numpad8, KeyHandler.ModNumLock, false, false));
        Assert.Equal("\u001b[3~", KeyHandler.GetCode(TerminalKey.NumpadDot, 0, false, false));
        Assert.Equal(".", KeyHandler.GetCode(TerminalKey.NumpadDot, KeyHandler.ModNumLock, false, false));
    }
}
