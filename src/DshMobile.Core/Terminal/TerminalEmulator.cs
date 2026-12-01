using System.Text;

namespace DshMobile.Core.Terminal;

/// <summary>
/// Terminal parser and screen model (ADR-0041 port of the Termux <c>TerminalEmulator</c> @ 5b657c6). Bytes go in through
/// <see cref="Append(byte[], int, int)"/> with an incremental UTF-8 decoder; the visible screen is a
/// <see cref="TerminalBuffer"/> with scrollback, and a second buffer holds the alternate screen.
/// </summary>
/// <remarks>
/// PR-TERM-1 covers the core VT100/xterm surface: C0 controls, ESC (save/restore/index/reverse-index/next-line/tab
/// stops/RIS), CSI cursor movement, erase, insert/delete, scroll regions, SGR (16/256/24-bit), and the DEC private modes
/// the app needs (autowrap, origin, cursor visibility, alternate screen). Character sets (DEC graphics), mouse
/// reporting, OSC 52 clipboard and DCS payloads are consumed and ignored here; they belong to PR-TERM-2/PR-TERM-4.
/// </remarks>
public sealed class TerminalEmulator
{
    public const int DefaultColumns = 80;
    public const int DefaultRows = 24;

    /// <summary>Scrollback retained beyond the screen (ADR-0041 decision: 5000 rows).</summary>
    public const int DefaultScrollback = 5000;

    private readonly TerminalOutput _output;
    private readonly TerminalColors _colors = new();
    private readonly TerminalClipboardPolicy _clipboardPolicy;
    private readonly List<int> _params = [];
    private readonly List<byte> _pending = [];
    private readonly HashSet<int> _tabs = [];

    private TerminalBuffer _screen;
    private TerminalBuffer? _alternate;
    private TerminalBuffer? _mainScreen;
    private bool _alternateActive;

    private int _cursorX;
    private int _cursorY;
    private int _savedX;
    private int _savedY;
    private long _savedStyle;

    private int _foreColor = TextStyle.ColorIndexForeground;
    private int _backColor = TextStyle.ColorIndexBackground;
    private int _effect;
    private long _style = TextStyle.Normal;

    private int _scrollTop;
    private int _scrollBottom;
    private bool _wrap = true;
    private bool _origin;
    private bool _cursorVisible = true;
    private bool _cursorApplication;
    private bool _keypadApplication;
    private bool _wrapPending;
    private string _title = string.Empty;

    private ParserState _state = ParserState.Ground;
    private bool _privateMode;
    private int _utf8Needed;
    private int _utf8CodePoint;

    /// <summary>Zone the next written row inherits from the last OSC 133 marker (input while typing, output after 133;C).</summary>
    private TerminalRowZone _activeZone;

    /// <param name="clipboardPolicy">
    /// OSC 52 policy (ADR-0041 N-TERM2-05): enabled, 64 KiB bound and the foreground gate the host injects. Null uses
    /// <see cref="TerminalClipboardPolicy.Default"/>.
    /// </param>
    public TerminalEmulator(
        TerminalOutput output,
        int columns = DefaultColumns,
        int rows = DefaultRows,
        int scrollback = DefaultScrollback,
        TerminalClipboardPolicy? clipboardPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(scrollback);

        _output = output;
        _clipboardPolicy = clipboardPolicy ?? TerminalClipboardPolicy.Default;
        Columns = columns;
        Rows = rows;
        Scrollback = scrollback;
        _screen = new TerminalBuffer(columns, rows + scrollback, rows);
        _mainScreen = _screen;
        _scrollBottom = rows - 1;
        ResetTabStops();
    }

    private enum ParserState
    {
        Ground,
        Escape,
        Csi,
        Osc,
        Dcs,
        Apc,
    }

    public int Columns { get; private set; }

    public int Rows { get; private set; }

    public int Scrollback { get; }

    public string Title => _title;

    public bool CursorVisible => _cursorVisible;

    public bool AlternateScreenActive => _alternateActive;

    public int CursorX => _cursorX;

    public int CursorY => _cursorY;

    public long CurrentStyle => _style;

    public TerminalBuffer Buffer => _screen;

    /// <summary>Current indexed colours (OSC 4 / 10 / 11 / 12 / 104 mutate them).</summary>
    public TerminalColors Colors => _colors;

    /// <summary>OSC 52 payload cap (ADR-0041 N-TERM2-05).</summary>
    public const int ClipboardMaxBytes = 64 * 1024;

    public MouseTrackingMode MouseMode { get; private set; } = MouseTrackingMode.None;

    public bool MouseSgrProtocol { get; private set; }

    /// <summary>DECSET 1: arrow/Home/End keys use the application cursor sequences (SS3 forms).</summary>
    public bool CursorApplicationMode => _cursorApplication;

    /// <summary>DECSET 66: the numeric keypad sends application keypad sequences.</summary>
    public bool KeypadApplicationMode => _keypadApplication;

    public bool MouseUtf8Protocol { get; private set; }

    private void ResetTabStops()
    {
        _tabs.Clear();
        for (var i = 0; i < Columns; i += 8)
        {
            _tabs.Add(i);
        }
    }

    /// <summary>Feeds UTF-8 bytes; a multi-byte character may be split across calls without producing U+FFFD.</summary>
    public void Append(byte[] data, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(data);
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            FeedByte(data[i]);
        }
    }

    public void Append(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        Append(bytes, 0, bytes.Length);
    }

    private void FeedByte(byte b)
    {
        if (_utf8Needed == 0)
        {
            if (b < 0x80)
            {
                ProcessCodePoint(b);
                return;
            }

            _utf8Needed = b switch
            {
                >= 0xC2 and <= 0xDF => 1,
                >= 0xE0 and <= 0xEF => 2,
                >= 0xF0 and <= 0xF4 => 3,
                _ => -1,
            };
            _utf8CodePoint = _utf8Needed switch
            {
                1 => b & 0x1F,
                2 => b & 0x0F,
                3 => b & 0x07,
                _ => 0,
            };
            if (_utf8Needed <= 0)
            {
                _utf8Needed = 0;
                ProcessCodePoint(0xFFFD);
            }

            return;
        }

        if ((b & 0xC0) != 0x80)
        {
            _utf8Needed = 0;
            ProcessCodePoint(0xFFFD);
            FeedByte(b);
            return;
        }

        _utf8CodePoint = (_utf8CodePoint << 6) | (b & 0x3F);
        if (--_utf8Needed == 0)
        {
            ProcessCodePoint(_utf8CodePoint);
        }
    }

    private void ProcessCodePoint(int cp)
    {
        switch (_state)
        {
            case ParserState.Ground:
                if (cp < 0x20 || cp == 0x7f)
                {
                    ProcessC0(cp);
                }
                else
                {
                    Print(cp);
                }

                return;

            case ParserState.Escape:
                HandleEscape((char)cp);
                return;

            case ParserState.Csi:
                HandleCsiByte(cp);
                return;

            case ParserState.Osc:
                if (cp == 7)
                {
                    FinishOsc();
                }
                else if (cp == 0x1b)
                {
                    // ST (ESC backslash) terminates the string; the following backslash is consumed by the Escape state.
                    FinishOsc();
                    _state = ParserState.Escape;
                }
                else if (cp != 0x9c)
                {
                    _pending.Add((byte)Math.Min(cp, 0xFF));
                }

                return;

            case ParserState.Dcs:
            case ParserState.Apc:
                // DCS / APC / PM / SOS payloads are consumed up to BEL or ST; no responses are claimed.
                if (cp == 0x1b)
                {
                    _state = ParserState.Escape;
                }
                else if (cp == 0x9c || cp == 7)
                {
                    _state = ParserState.Ground;
                }

                return;
        }
    }

    private void ProcessC0(int cp)
    {
        switch (cp)
        {
            case 7:
                _output.OnBell();
                break;
            case 8:
                if (_cursorX > 0)
                {
                    _cursorX--;
                }

                _wrapPending = false;
                break;
            case 9:
                NextTab(1);
                break;
            case 10:
            case 11:
            case 12:
                LineFeed();
                break;
            case 13:
                _cursorX = 0;
                _wrapPending = false;
                break;
            case 0x1b:
                _pending.Clear();
                _params.Clear();
                _privateMode = false;
                _state = ParserState.Escape;
                break;
            default:
                break;
        }
    }

    private void Print(int cp)
    {
        var width = WcWidth.Width(cp);
        if (width <= 0)
        {
            var line = _screen.GetLine(_cursorY);
            var target = _cursorX > 0 ? _cursorX - 1 : 0;
            line?.SetChar(target, cp, _style);
            return;
        }

        if (_wrapPending)
        {
            _screen.GetLine(_cursorY)!.LineWrap = true;
            _cursorX = 0;
            LineFeed();
            _wrapPending = false;
            MarkInputContinuation();
        }

        if (width == 2 && _cursorX == Columns - 1)
        {
            if (_wrap)
            {
                _screen.GetLine(_cursorY)!.LineWrap = true;
                _cursorX = 0;
                LineFeed();
                MarkInputContinuation();
            }
            else
            {
                _cursorX = 0;
            }
        }

        ApplyActiveZone();
        _screen.GetLine(_cursorY)?.SetChar(_cursorX, cp, _style);

        _cursorX += width;
        if (_cursorX >= Columns)
        {
            _cursorX = Columns - 1;
            _wrapPending = _wrap;
        }
    }

    private void LineFeed()
    {
        if (_cursorY == _scrollBottom)
        {
            ScrollUp();
        }
        else if (_cursorY < Rows - 1)
        {
            _cursorY++;
        }

        _wrapPending = false;
    }

    private void ReverseIndex()
    {
        if (_cursorY == _scrollTop)
        {
            _screen.ScrollDownOneLine(_scrollTop, _scrollBottom, _style);
        }
        else if (_cursorY > 0)
        {
            _cursorY--;
        }

        _wrapPending = false;
    }

    private void ScrollUp()
    {
        _screen.ScrollUpOneLine(_scrollTop, _scrollBottom, _style);
        _wrapPending = false;
    }

    private void NextTab(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var next = Columns - 1;
            foreach (var tab in _tabs)
            {
                if (tab > _cursorX && tab < next)
                {
                    next = tab;
                }
            }

            _cursorX = next;
        }

        _wrapPending = false;
    }

    private void PreviousTab(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var previous = 0;
            foreach (var tab in _tabs)
            {
                if (tab < _cursorX && tab > previous)
                {
                    previous = tab;
                }
            }

            _cursorX = previous;
        }

        _wrapPending = false;
    }

    private void HandleEscape(char c)
    {
        _state = ParserState.Ground;
        switch (c)
        {
            case '[':
                _params.Clear();
                _privateMode = false;
                _state = ParserState.Csi;
                break;
            case ']':
                _pending.Clear();
                _state = ParserState.Osc;
                break;
            case 'P':
                _state = ParserState.Dcs;
                break;
            case '_':
            case '^':
            case 'X':
                _state = ParserState.Apc;
                break;
            case '7':
                _savedX = _cursorX;
                _savedY = _cursorY;
                _savedStyle = _style;
                break;
            case '8':
                _cursorX = Math.Clamp(_savedX, 0, Columns - 1);
                _cursorY = Math.Clamp(_savedY, 0, Rows - 1);
                _style = _savedStyle;
                _wrapPending = false;
                break;
            case 'D':
                LineFeed();
                break;
            case 'M':
                ReverseIndex();
                break;
            case 'E':
                _cursorX = 0;
                LineFeed();
                break;
            case 'H':
                _tabs.Add(_cursorX);
                break;
            case 'c':
                Reset();
                break;
            case '(':
            case ')':
            case '*':
            case '+':
            case '#':
            case '%':
                _state = ParserState.Escape;
                break;
            default:
                break;
        }
    }

    private void HandleCsiByte(int cp)
    {
        if (cp >= '0' && cp <= '9')
        {
            if (_params.Count == 0)
            {
                _params.Add(0);
            }

            _params[^1] = (_params[^1] * 10) + (cp - '0');
            return;
        }

        if (cp == ';')
        {
            _params.Add(0);
            return;
        }

        if (cp == '?' && _params.Count == 0)
        {
            _privateMode = true;
            return;
        }

        if (cp is '<' or '=' or '>')
        {
            return;
        }

        if (cp is >= 0x40 and <= 0x7e)
        {
            _state = ParserState.Ground;
            ExecuteCsi((char)cp);
        }
    }

    private int Param(int index, int fallback)
    {
        if (index >= _params.Count)
        {
            return fallback;
        }

        return _params[index] == 0 ? fallback : _params[index];
    }

    private void ExecuteCsi(char final)
    {
        switch (final)
        {
            case 'A':
                _cursorY = Math.Max(_origin ? _scrollTop : 0, _cursorY - Param(0, 1));
                _wrapPending = false;
                break;
            case 'B':
            case 'e':
                _cursorY = Math.Min(_origin ? _scrollBottom : Rows - 1, _cursorY + Param(0, 1));
                _wrapPending = false;
                break;
            case 'C':
            case 'a':
                _cursorX = Math.Min(Columns - 1, _cursorX + Param(0, 1));
                _wrapPending = false;
                break;
            case 'D':
                _cursorX = Math.Max(0, _cursorX - Param(0, 1));
                _wrapPending = false;
                break;
            case 'E':
                _cursorY = Math.Min(Rows - 1, _cursorY + Param(0, 1));
                _cursorX = 0;
                _wrapPending = false;
                break;
            case 'F':
                _cursorY = Math.Max(0, _cursorY - Param(0, 1));
                _cursorX = 0;
                _wrapPending = false;
                break;
            case 'G':
            case '\x60':
                _cursorX = Math.Clamp(Param(0, 1) - 1, 0, Columns - 1);
                _wrapPending = false;
                break;
            case 'd':
                _cursorY = Math.Clamp(Param(0, 1) - 1 + (_origin ? _scrollTop : 0), 0, Rows - 1);
                _wrapPending = false;
                break;
            case 'H':
            case 'f':
                MoveCursor(Param(0, 1) - 1, Param(1, 1) - 1);
                break;
            case 'J':
                EraseInDisplay(Param(0, 0));
                break;
            case 'K':
                EraseInLine(Param(0, 0));
                break;
            case 'L':
                InsertLines(Param(0, 1));
                break;
            case 'M':
                DeleteLines(Param(0, 1));
                break;
            case 'P':
                DeleteChars(Param(0, 1));
                break;
            case '@':
                InsertChars(Param(0, 1));
                break;
            case 'X':
                EraseChars(Param(0, 1));
                break;
            case 'S':
                for (var i = 0; i < Param(0, 1); i++)
                {
                    _screen.ScrollUpOneLine(_scrollTop, _scrollBottom, _style);
                }

                break;
            case 'T':
                for (var i = 0; i < Param(0, 1); i++)
                {
                    _screen.ScrollDownOneLine(_scrollTop, _scrollBottom, _style);
                }

                break;
            case 'Z':
                PreviousTab(Param(0, 1));
                break;
            case 'g':
                if (Param(0, 0) == 0)
                {
                    _tabs.Remove(_cursorX);
                }
                else
                {
                    _tabs.Clear();
                }

                break;
            case 'h':
                SetMode(true);
                break;
            case 'l':
                SetMode(false);
                break;
            case 'm':
                SetGraphicsRendition();
                break;
            case 'c':
                // Primary Device Attributes (DA1): same vt420 answer as upstream.
                if (Param(0, 0) == 0)
                {
                    _output.Write("\u001b[?64;1;2;6;9;15;18;21;22c");
                }

                break;
            case 'n':
                ReportDeviceStatus();
                break;
            case 'r':
                SetScrollRegion(Param(0, 1) - 1, Param(1, Rows) - 1);
                break;
            case 's':
                _savedX = _cursorX;
                _savedY = _cursorY;
                _savedStyle = _style;
                break;
            case 'u':
                _cursorX = Math.Clamp(_savedX, 0, Columns - 1);
                _cursorY = Math.Clamp(_savedY, 0, Rows - 1);
                _style = _savedStyle;
                break;
            default:
                break;
        }
    }

    private void MoveCursor(int row, int column)
    {
        _cursorY = Math.Clamp(row + (_origin ? _scrollTop : 0), 0, Rows - 1);
        _cursorX = Math.Clamp(column, 0, Columns - 1);
        _wrapPending = false;
    }

    private void EraseInDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseInLine(0);
                for (var y = _cursorY + 1; y < Rows; y++)
                {
                    ClearRow(y);
                }

                break;
            case 1:
                EraseInLine(1);
                for (var y = 0; y < _cursorY; y++)
                {
                    ClearRow(y);
                }

                break;
            default:
                for (var y = 0; y < Rows; y++)
                {
                    ClearRow(y);
                }

                break;
        }
    }

    private void EraseInLine(int mode)
    {
        var line = _screen.GetLine(_cursorY);
        if (line is null)
        {
            return;
        }

        var from = 0;
        var to = Columns;
        if (mode == 0)
        {
            from = _cursorX;
        }
        else if (mode == 1)
        {
            to = _cursorX + 1;
        }

        for (var x = from; x < to; x++)
        {
            line.SetChar(x, ' ', _style);
        }
    }

    private void ClearRow(int y)
    {
        var line = _screen.GetLine(y);
        if (line is null)
        {
            return;
        }

        for (var x = 0; x < Columns; x++)
        {
            line.SetChar(x, ' ', _style);
        }

        line.LineWrap = false;
    }

    private void InsertLines(int count)
    {
        if (_cursorY < _scrollTop || _cursorY > _scrollBottom)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            _screen.ScrollDownOneLine(_cursorY, _scrollBottom, _style);
        }
    }

    private void DeleteLines(int count)
    {
        if (_cursorY < _scrollTop || _cursorY > _scrollBottom)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            _screen.ScrollUpOneLine(_cursorY, _scrollBottom, _style);
        }
    }

    private void InsertChars(int count)
    {
        var line = _screen.GetLine(_cursorY);
        if (line is null)
        {
            return;
        }

        count = Math.Min(count, Columns - _cursorX);
        for (var x = Columns - 1; x >= _cursorX + count; x--)
        {
            line.SetChar(x, char.ConvertToUtf32(line.GetCellText(x - count), 0), line.GetStyle(x - count));
        }

        for (var x = _cursorX; x < _cursorX + count; x++)
        {
            line.SetChar(x, ' ', _style);
        }
    }

    private void DeleteChars(int count)
    {
        var line = _screen.GetLine(_cursorY);
        if (line is null)
        {
            return;
        }

        count = Math.Min(count, Columns - _cursorX);
        for (var x = _cursorX; x < Columns - count; x++)
        {
            line.SetChar(x, char.ConvertToUtf32(line.GetCellText(x + count), 0), line.GetStyle(x + count));
        }

        for (var x = Columns - count; x < Columns; x++)
        {
            line.SetChar(x, ' ', _style);
        }
    }

    private void EraseChars(int count)
    {
        var line = _screen.GetLine(_cursorY);
        if (line is null)
        {
            return;
        }

        for (var x = _cursorX; x < Math.Min(Columns, _cursorX + count); x++)
        {
            line.SetChar(x, ' ', _style);
        }
    }

    private void SetScrollRegion(int top, int bottom)
    {
        if (top < 0 || bottom >= Rows || top >= bottom)
        {
            return;
        }

        _scrollTop = top;
        _scrollBottom = bottom;
        _cursorX = 0;
        _cursorY = _origin ? top : 0;
        _wrapPending = false;
    }

    private void SetMode(bool set)
    {
        foreach (var mode in _params)
        {
            if (!_privateMode)
            {
                continue;
            }

            switch (mode)
            {
                case 1:
                    _cursorApplication = set;
                    break;
                case 66:
                    _keypadApplication = set;
                    break;
                case 3:
                    if (set)
                    {
                        for (var y = 0; y < Rows; y++)
                        {
                            ClearRow(y);
                        }
                    }

                    break;
                case 6:
                    _origin = set;
                    MoveCursor(0, 0);
                    break;
                case 7:
                    _wrap = set;
                    break;
                case 25:
                    _cursorVisible = set;
                    break;
                case 47:
                case 1047:
                    SetAlternateScreen(set, clear: true);
                    break;
                case 1048:
                    if (set)
                    {
                        _savedX = _cursorX;
                        _savedY = _cursorY;
                    }
                    else
                    {
                        _cursorX = Math.Clamp(_savedX, 0, Columns - 1);
                        _cursorY = Math.Clamp(_savedY, 0, Rows - 1);
                    }

                    break;
                case 9:
                    MouseMode = set ? MouseTrackingMode.X10 : MouseTrackingMode.None;
                    break;
                case 1000:
                    MouseMode = set ? MouseTrackingMode.PressRelease : MouseTrackingMode.None;
                    break;
                case 1002:
                    MouseMode = set ? MouseTrackingMode.ButtonEvent : MouseTrackingMode.None;
                    break;
                case 1003:
                    MouseMode = set ? MouseTrackingMode.AnyEvent : MouseTrackingMode.None;
                    break;
                case 1005:
                case 1015:
                    MouseUtf8Protocol = set;
                    break;
                case 1006:
                    MouseSgrProtocol = set;
                    break;
                case 1049:
                    if (set)
                    {
                        _savedX = _cursorX;
                        _savedY = _cursorY;
                    }

                    SetAlternateScreen(set, clear: true);
                    if (!set)
                    {
                        _cursorX = Math.Clamp(_savedX, 0, Columns - 1);
                        _cursorY = Math.Clamp(_savedY, 0, Rows - 1);
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private void SetAlternateScreen(bool active, bool clear)
    {
        if (active == _alternateActive)
        {
            return;
        }

        if (active)
        {
            _alternate ??= new TerminalBuffer(Columns, Rows, Rows);
            _alternateActive = true;
            _screen = _alternate;
            if (clear)
            {
                for (var y = 0; y < Rows; y++)
                {
                    ClearRow(y);
                }
            }
        }
        else
        {
            _alternateActive = false;
            _screen = _mainScreen ?? _screen;
        }

        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _wrapPending = false;
        _activeZone = TerminalRowZone.Unknown;
    }

    /// <summary>
    /// DSR replies, matching upstream: <c>CSI 6 n</c> answers the DECXCPR form <c>ESC[?row;col;1R</c>; <c>CSI 5 n</c>
    /// answers <c>ESC[0n</c>. The reply goes back through <see cref="TerminalOutput.Write(byte[], int, int)"/> (the PTY).
    /// </summary>
    private void ReportDeviceStatus()
    {
        var code = Param(0, 0);
        if (code == 6)
        {
            _output.Write($"\u001b[?{_cursorY + 1};{_cursorX + 1};1R");
        }
        else if (code == 5)
        {
            _output.Write("\u001b[0n");
        }
    }

    private void SetGraphicsRendition()
    {
        if (_params.Count == 0)
        {
            _params.Add(0);
        }

        for (var i = 0; i < _params.Count; i++)
        {
            var code = _params[i];
            switch (code)
            {
                case 0:
                    _effect = 0;
                    _foreColor = TextStyle.ColorIndexForeground;
                    _backColor = TextStyle.ColorIndexBackground;
                    break;
                case 1:
                    _effect |= TextStyle.Bold;
                    break;
                case 2:
                    _effect |= TextStyle.Dim;
                    break;
                case 3:
                    _effect |= TextStyle.Italic;
                    break;
                case 4:
                    _effect |= TextStyle.Underline;
                    break;
                case 5:
                    _effect |= TextStyle.Blink;
                    break;
                case 7:
                    _effect |= TextStyle.Inverse;
                    break;
                case 8:
                    _effect |= TextStyle.Invisible;
                    break;
                case 9:
                    _effect |= TextStyle.Strikethrough;
                    break;
                case 21:
                case 22:
                    _effect &= ~(TextStyle.Bold | TextStyle.Dim);
                    break;
                case 23:
                    _effect &= ~TextStyle.Italic;
                    break;
                case 24:
                    _effect &= ~TextStyle.Underline;
                    break;
                case 25:
                    _effect &= ~TextStyle.Blink;
                    break;
                case 27:
                    _effect &= ~TextStyle.Inverse;
                    break;
                case 28:
                    _effect &= ~TextStyle.Invisible;
                    break;
                case 29:
                    _effect &= ~TextStyle.Strikethrough;
                    break;
                case 30:
                case 31:
                case 32:
                case 33:
                case 34:
                case 35:
                case 36:
                case 37:
                    _foreColor = code - 30;
                    break;
                case 39:
                    _foreColor = TextStyle.ColorIndexForeground;
                    break;
                case 40:
                case 41:
                case 42:
                case 43:
                case 44:
                case 45:
                case 46:
                case 47:
                    _backColor = code - 40;
                    break;
                case 49:
                    _backColor = TextStyle.ColorIndexBackground;
                    break;
                case 90:
                case 91:
                case 92:
                case 93:
                case 94:
                case 95:
                case 96:
                case 97:
                    _foreColor = code - 90 + 8;
                    break;
                case 100:
                case 101:
                case 102:
                case 103:
                case 104:
                case 105:
                case 106:
                case 107:
                    _backColor = code - 100 + 8;
                    break;
                case 38:
                case 48:
                    i = ParseExtendedColor(code == 38, i);
                    break;
                default:
                    break;
            }
        }

        _style = TextStyle.Encode(_foreColor, _backColor, _effect);
    }

    private int ParseExtendedColor(bool foreground, int index)
    {
        if (index + 1 >= _params.Count)
        {
            return index;
        }

        var mode = _params[index + 1];
        if (mode == 5 && index + 2 < _params.Count)
        {
            var color = Math.Clamp(_params[index + 2], 0, TextStyle.NumIndexedColors - 1);
            if (foreground)
            {
                _foreColor = color;
            }
            else
            {
                _backColor = color;
            }

            return index + 2;
        }

        if (mode == 2 && index + 4 < _params.Count)
        {
            var r = Math.Clamp(_params[index + 2], 0, 255);
            var g = Math.Clamp(_params[index + 3], 0, 255);
            var b = Math.Clamp(_params[index + 4], 0, 255);
            var trueColor = unchecked((int)0xff000000) | (r << 16) | (g << 8) | b;
            if (foreground)
            {
                _foreColor = trueColor;
            }
            else
            {
                _backColor = trueColor;
            }

            return index + 4;
        }

        return index;
    }

    private void FinishOsc()
    {
        _state = ParserState.Ground;
        var text = Encoding.UTF8.GetString(_pending.ToArray());
        _pending.Clear();
        var separator = text.IndexOf(';');
        if (separator <= 0 || !int.TryParse(text.AsSpan(0, separator), out var code))
        {
            return; // Malformed OSC: ignored, never claimed as success.
        }

        var payload = text[(separator + 1)..];
        switch (code)
        {
            case 0:
            case 1:
            case 2:
            {
                var previous = _title;
                _title = payload;
                _output.TitleChanged(previous, payload);
                break;
            }

            case 4:
                ApplyPaletteChanges(payload);
                break;
            case 10:
                ApplySpecialColor(payload, 0);
                break;
            case 11:
                ApplySpecialColor(payload, 1);
                break;
            case 12:
                ApplySpecialColor(payload, 2);
                break;
            case 104:
                ResetPalette(payload);
                break;
            case 52:
                ReceiveClipboard(payload);
                break;
            case 133:
                ApplySemanticMarker(payload);
                break;
            default:
                break; // Unknown OSC codes are ignored on purpose.
        }
    }

    /// <summary>
    /// OSC 133 shell integration (the same markers VS Code, Ghostty and WezTerm consume): <c>A</c> prompt start,
    /// <c>B</c> input start, <c>C</c> command accepted (output follows) and <c>D;exit</c> command finished. Only row
    /// metadata changes here — not a single byte of the stream is rewritten, so cursor tracking and reflow stay intact.
    /// </summary>
    private void ApplySemanticMarker(string payload)
    {
        if (payload.Length == 0)
        {
            return;
        }

        var line = _screen.GetLine(_cursorY);
        switch (payload[0])
        {
            case 'A':
                line?.MarkPrompt();
                _activeZone = TerminalRowZone.Unknown;
                break;
            case 'B':
                line?.MarkInput(_cursorX);
                _activeZone = TerminalRowZone.Input;
                break;
            case 'C':
                _activeZone = TerminalRowZone.Output;
                if (line is not null && IsBlank(line))
                {
                    line.MarkOutput();
                }

                break;
            case 'D':
                _activeZone = TerminalRowZone.Unknown;
                break;
            default:
                break;
        }
    }

    /// <summary>Marks the row the cursor is about to write into when the shell announced command output.</summary>
    private void ApplyActiveZone()
    {
        if (_activeZone != TerminalRowZone.Output)
        {
            return;
        }

        var line = _screen.GetLine(_cursorY);
        if (line is { Zone: TerminalRowZone.Unknown })
        {
            line.MarkOutput();
        }
    }

    /// <summary>A soft wrap while the user is still typing: the new physical row belongs to the same input line.</summary>
    private void MarkInputContinuation()
    {
        if (_activeZone == TerminalRowZone.Input)
        {
            _screen.GetLine(_cursorY)?.MarkInput(0);
        }
    }

    private static bool IsBlank(TerminalRow line)
    {
        for (var x = 0; x < line.Columns; x++)
        {
            if (line.IsContinuation(x))
            {
                continue;
            }

            var cell = line.GetCellText(x);
            if (cell.Length != 0 && !string.IsNullOrWhiteSpace(cell))
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyPaletteChanges(string payload)
    {
        var parts = payload.Split(';');
        var changed = false;
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            if (!int.TryParse(parts[i], out var index) || index < 0 || index >= TextStyle.NumIndexedColors)
            {
                continue;
            }

            var color = TerminalColors.Parse(parts[i + 1]);
            if (color == 0)
            {
                continue; // Query ("?") or invalid spec: no change.
            }

            _colors.SetIndexed(index, color);
            changed = true;
        }

        if (changed)
        {
            _output.OnColorsChanged();
        }
    }

    private void ApplySpecialColor(string payload, int special)
    {
        var color = TerminalColors.Parse(payload);
        if (color == 0)
        {
            return;
        }

        if (special == 0)
        {
            _colors.SetForeground(color);
        }
        else if (special == 1)
        {
            _colors.SetBackground(color);
        }
        else
        {
            _colors.SetCursor(color);
        }

        _output.OnColorsChanged();
    }

    private void ResetPalette(string payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            _colors.Reset();
            _output.OnColorsChanged();
            return;
        }

        foreach (var part in payload.Split(';'))
        {
            if (int.TryParse(part, out var index) && index >= 0 && index < TextStyle.NumIndexedColors)
            {
                _colors.Reset(index);
            }
        }

        _output.OnColorsChanged();
    }

    /// <summary>
    /// OSC 52 clipboard write. The payload is `selection;base64`; invalid base64, an oversized payload (&gt; 64 KiB) or a
    /// host gate that answers false (foreground requirement, ADR-0041 N-TERM2-05) is ignored, never partially applied.
    /// </summary>
    private void ReceiveClipboard(string payload)
    {
        var separator = payload.IndexOf(';');
        if (separator < 0)
        {
            return;
        }

        var encoded = payload[(separator + 1)..];
        if (encoded.Length == 0 || encoded == "?")
        {
            return; // A read request is not answered (no clipboard snooping from the guest).
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return;
        }

        if (!_clipboardPolicy.Allows(bytes.Length))
        {
            return;
        }

        _output.OnCopyTextToClipboard(Encoding.UTF8.GetString(bytes));
    }

    /// <summary>
    /// Encodes a mouse event for the active protocol: SGR (`CSI &lt;` + `M`/`m`) when 1006 is set, otherwise the classic
    /// X10 bytes. Returns null when tracking is off or the position cannot be represented.
    /// </summary>
    public string? EncodeMouseEvent(int button, int column, int row, bool pressed)
    {
        if (MouseMode == MouseTrackingMode.None)
        {
            return null;
        }

        var x = Math.Clamp(column, 0, Columns - 1) + 1;
        var y = Math.Clamp(row, 0, Rows - 1) + 1;
        if (MouseSgrProtocol)
        {
            return string.Concat("\u001b[<", button.ToString(System.Globalization.CultureInfo.InvariantCulture), ";",
                x.ToString(System.Globalization.CultureInfo.InvariantCulture), ";",
                y.ToString(System.Globalization.CultureInfo.InvariantCulture), pressed ? "M" : "m");
        }

        if (x > 223 || y > 223)
        {
            return null; // The X10 encoding cannot represent it.
        }

        return string.Concat("\u001b[M", (char)(32 + button), (char)(32 + x), (char)(32 + y));
    }

    /// <summary>Resizes the screen; the cursor is clamped and the scroll region reset.</summary>
    public void Resize(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        if (columns == Columns && rows == Rows)
        {
            return;
        }

        _mainScreen ??= _screen;
        var cursorX = _cursorX;
        var cursorY = _cursorY;
        _mainScreen.Reflow(columns, rows, rows + Scrollback, ref cursorX, ref cursorY, _style);
        _alternate?.Rebuild(columns, rows, rows);

        Columns = columns;
        Rows = rows;
        _scrollTop = 0;
        _scrollBottom = rows - 1;
        _cursorX = Math.Clamp(cursorX, 0, columns - 1);
        _cursorY = Math.Clamp(cursorY, 0, rows - 1);
        _wrapPending = false;
        _screen = _alternateActive && _alternate is not null ? _alternate : _mainScreen;
    }

    /// <summary>Full reset (RIS): clears buffers, styles, margins and modes.</summary>
    public void Reset()
    {
        _screen = new TerminalBuffer(Columns, Rows + Scrollback, Rows);
        _mainScreen = _screen;
        _alternate = null;
        _alternateActive = false;
        _cursorX = 0;
        _cursorY = 0;
        _savedX = 0;
        _savedY = 0;
        _effect = 0;
        _foreColor = TextStyle.ColorIndexForeground;
        _backColor = TextStyle.ColorIndexBackground;
        _style = TextStyle.Normal;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _wrap = true;
        _origin = false;
        _cursorVisible = true;
        _cursorApplication = false;
        _keypadApplication = false;
        _wrapPending = false;
        _activeZone = TerminalRowZone.Unknown;
        ResetTabStops();
    }

    /// <summary>Whole transcript (scrollback included) as text; used by resize tests and diagnostics.</summary>
    public string GetTranscriptText() => _screen.GetTranscriptText();

    /// <summary>Selection over screen-relative rows (0 = top visible row, negative = scrollback).</summary>
    public string GetSelectedText(int selX1, int selY1, int selX2, int selY2, bool joinBackLines = true, bool joinFullLines = false) =>
        _screen.GetSelectedText(selX1, selY1, selX2, selY2, joinBackLines, joinFullLines);

    /// <summary>The word under a cell, with wrapped rows joined first.</summary>
    public string GetWordAtLocation(int x, int y) => _screen.GetWordAtLocation(x, y);

    /// <summary>Visible screen as text (one line per row, trailing blanks trimmed); used by tests and the PTY probe.</summary>
    public string GetScreenText()
    {
        var builder = new StringBuilder();
        for (var y = 0; y < Rows; y++)
        {
            builder.Append(_screen.GetLine(y)?.GetText().TrimEnd() ?? string.Empty);
            if (y != Rows - 1)
            {
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }
}
