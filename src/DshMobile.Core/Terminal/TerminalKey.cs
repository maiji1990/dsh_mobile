namespace DshMobile.Core.Terminal;

/// <summary>
///     Android key codes the terminal maps (subset of <c>android.view.KeyEvent</c>), pinned by <c>TerminalKeyTests</c> so
///     a
///     platform change cannot silently break the escape sequences. Values are AOSP's; the Android layer converts its
///     <c>KeyEvent.KeyCode</c> to these numbers and passes them to <see cref="KeyHandler" />.
/// </summary>
public static class TerminalKey
{
    public const int Back = 4;
    public const int DpadUp = 19;
    public const int DpadDown = 20;
    public const int DpadLeft = 21;
    public const int DpadRight = 22;
    public const int DpadCenter = 23;
    public const int Tab = 61;
    public const int Space = 62;
    public const int Enter = 66;
    public const int Del = 67;
    public const int PageUp = 92;
    public const int PageDown = 93;
    public const int Escape = 111;
    public const int ForwardDel = 112;
    public const int SysRq = 120;
    public const int Break = 121;
    public const int MoveHome = 122;
    public const int MoveEnd = 123;
    public const int Insert = 124;
    public const int F1 = 131;
    public const int F2 = 132;
    public const int F3 = 133;
    public const int F4 = 134;
    public const int F5 = 135;
    public const int F6 = 136;
    public const int F7 = 137;
    public const int F8 = 138;
    public const int F9 = 139;
    public const int F10 = 140;
    public const int F11 = 141;
    public const int F12 = 142;
    public const int NumLock = 143;
    public const int Numpad0 = 144;
    public const int Numpad1 = 145;
    public const int Numpad2 = 146;
    public const int Numpad3 = 147;
    public const int Numpad4 = 148;
    public const int Numpad5 = 149;
    public const int Numpad6 = 150;
    public const int Numpad7 = 151;
    public const int Numpad8 = 152;
    public const int Numpad9 = 153;
    public const int NumpadDivide = 154;
    public const int NumpadMultiply = 155;
    public const int NumpadSubtract = 156;
    public const int NumpadAdd = 157;
    public const int NumpadDot = 158;
    public const int NumpadComma = 159;
    public const int NumpadEnter = 160;
    public const int NumpadEquals = 161;
}
