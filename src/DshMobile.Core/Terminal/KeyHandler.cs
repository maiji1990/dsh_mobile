#region

using System.Text;

#endregion

namespace DshMobile.Core.Terminal;

/// <summary>
///     Maps key presses to the escape sequences a VT100/xterm expects (ADR-0041 port of
///     <c>terminal-emulator/.../KeyHandler.java</c>
///     @ 5b657c6). Pure managed: the Android layer passes the key code plus a modifier mask.
/// </summary>
public static class KeyHandler
{
    public const int ModAlt = unchecked((int)0x80000000);
    public const int ModCtrl = 0x40000000;
    public const int ModShift = 0x20000000;
    public const int ModNumLock = 0x10000000;

    /// <summary>Composes the modifier mask expected by <see cref="GetCode" /> (the mask never contains the key code).</summary>
    public static int Modifiers(bool ctrl = false, bool alt = false, bool shift = false, bool numLock = false)
    {
        var mode = 0;
        if (ctrl) mode |= ModCtrl;

        if (alt) mode |= ModAlt;

        if (shift) mode |= ModShift;

        if (numLock) mode |= ModNumLock;

        return mode;
    }

    /// <summary>The bytes for a key, or null when the key should be handled as ordinary text input.</summary>
    public static string? GetCode(int keyCode, int keyMode, bool cursorApplication, bool keypadApplication)
    {
        var numLockOn = (keyMode & ModNumLock) != 0;
        keyMode &= ~ModNumLock;

        switch (keyCode)
        {
            case TerminalKey.DpadCenter:
                return "\r";
            case TerminalKey.DpadUp:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOA" : "\u001b[A"
                           : TransformForModifiers("\u001b[1", keyMode, 'A');
            case TerminalKey.DpadDown:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOB" : "\u001b[B"
                           : TransformForModifiers("\u001b[1", keyMode, 'B');
            case TerminalKey.DpadRight:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOC" : "\u001b[C"
                           : TransformForModifiers("\u001b[1", keyMode, 'C');
            case TerminalKey.DpadLeft:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOD" : "\u001b[D"
                           : TransformForModifiers("\u001b[1", keyMode, 'D');
            case TerminalKey.MoveHome:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOH" : "\u001b[H"
                           : TransformForModifiers("\u001b[1", keyMode, 'H');
            case TerminalKey.MoveEnd:
                return keyMode == 0
                           ? cursorApplication ? "\u001bOF" : "\u001b[F"
                           : TransformForModifiers("\u001b[1", keyMode, 'F');
            case TerminalKey.F1:
                return keyMode == 0 ? "\u001bOP" : TransformForModifiers("\u001b[1", keyMode, 'P');
            case TerminalKey.F2:
                return keyMode == 0 ? "\u001bOQ" : TransformForModifiers("\u001b[1", keyMode, 'Q');
            case TerminalKey.F3:
                return keyMode == 0 ? "\u001bOR" : TransformForModifiers("\u001b[1", keyMode, 'R');
            case TerminalKey.F4:
                return keyMode == 0 ? "\u001bOS" : TransformForModifiers("\u001b[1", keyMode, 'S');
            case TerminalKey.F5:
                return TransformForModifiers("\u001b[15", keyMode, '~');
            case TerminalKey.F6:
                return TransformForModifiers("\u001b[17", keyMode, '~');
            case TerminalKey.F7:
                return TransformForModifiers("\u001b[18", keyMode, '~');
            case TerminalKey.F8:
                return TransformForModifiers("\u001b[19", keyMode, '~');
            case TerminalKey.F9:
                return TransformForModifiers("\u001b[20", keyMode, '~');
            case TerminalKey.F10:
                return TransformForModifiers("\u001b[21", keyMode, '~');
            case TerminalKey.F11:
                return TransformForModifiers("\u001b[23", keyMode, '~');
            case TerminalKey.F12:
                return TransformForModifiers("\u001b[24", keyMode, '~');
            case TerminalKey.SysRq:
                return "\u001b[32~";
            case TerminalKey.Break:
                return "\u001b[34~";
            case TerminalKey.Escape:
            case TerminalKey.Back:
                return "\u001b";
            case TerminalKey.Insert:
                return TransformForModifiers("\u001b[2", keyMode, '~');
            case TerminalKey.ForwardDel:
                return TransformForModifiers("\u001b[3", keyMode, '~');
            case TerminalKey.PageUp:
                return "\u001b[5~";
            case TerminalKey.PageDown:
                return "\u001b[6~";
            case TerminalKey.Del:
            {
                var prefix = (keyMode & ModAlt) == 0 ? string.Empty : "\u001b";
                return prefix + ((keyMode & ModCtrl) == 0 ? "\u007f" : "\u0008");
            }

            case TerminalKey.NumLock:
                return keypadApplication ? "\u001bOP" : null;
            case TerminalKey.Space:
                return (keyMode & ModCtrl) == 0 ? null : "\0";
            case TerminalKey.Tab:
                return (keyMode & ModShift) == 0 ? "\u0009" : "\u001b[Z";
            case TerminalKey.Enter:
                return (keyMode & ModAlt) == 0 ? "\r" : "\u001b\r";
            case TerminalKey.NumpadEnter:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'M') : "\n";
            case TerminalKey.NumpadMultiply:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'j') : "*";
            case TerminalKey.NumpadAdd:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'k') : "+";
            case TerminalKey.NumpadComma:
                return ",";
            case TerminalKey.NumpadDot:
                return numLockOn
                           ? keypadApplication ? "\u001bOn" : "."
                           : TransformForModifiers("\u001b[3", keyMode, '~');
            case TerminalKey.NumpadSubtract:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'm') : "-";
            case TerminalKey.NumpadDivide:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'o') : "/";
            case TerminalKey.Numpad0:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'p') : "0"
                           : TransformForModifiers("\u001b[2", keyMode, '~');
            case TerminalKey.Numpad1:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'q') : "1"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOF" : "\u001b[F"
                               : TransformForModifiers("\u001b[1", keyMode, 'F');
            case TerminalKey.Numpad2:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'r') : "2"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOB" : "\u001b[B"
                               : TransformForModifiers("\u001b[1", keyMode, 'B');
            case TerminalKey.Numpad3:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 's') : "3"
                           : "\u001b[6~";
            case TerminalKey.Numpad4:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 't') : "4"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOD" : "\u001b[D"
                               : TransformForModifiers("\u001b[1", keyMode, 'D');
            case TerminalKey.Numpad5:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'u') : "5";
            case TerminalKey.Numpad6:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'v') : "6"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOC" : "\u001b[C"
                               : TransformForModifiers("\u001b[1", keyMode, 'C');
            case TerminalKey.Numpad7:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'w') : "7"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOH" : "\u001b[H"
                               : TransformForModifiers("\u001b[1", keyMode, 'H');
            case TerminalKey.Numpad8:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'x') : "8"
                           : keyMode == 0
                               ? cursorApplication ? "\u001bOA" : "\u001b[A"
                               : TransformForModifiers("\u001b[1", keyMode, 'A');
            case TerminalKey.Numpad9:
                return numLockOn
                           ? keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'y') : "9"
                           : "\u001b[5~";
            case TerminalKey.NumpadEquals:
                return keypadApplication ? TransformForModifiers("\u001bO", keyMode, 'X') : "=";
            default:
                return null;
        }
    }

    private static string TransformForModifiers(string start, int keyMode, char lastChar)
    {
        int modifier;
        switch (keyMode)
        {
            case ModShift:
                modifier = 2;
                break;
            case ModAlt:
                modifier = 3;
                break;
            case ModShift | ModAlt:
                modifier = 4;
                break;
            case ModCtrl:
                modifier = 5;
                break;
            case ModShift | ModCtrl:
                modifier = 6;
                break;
            case ModAlt | ModCtrl:
                modifier = 7;
                break;
            case ModShift | ModAlt | ModCtrl:
                modifier = 8;
                break;
            default:
                return start + lastChar;
        }

        return new StringBuilder(start).Append(';').Append(modifier).Append(lastChar).ToString();
    }
}
