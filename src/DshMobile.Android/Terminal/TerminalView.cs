using System.Text;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Views.InputMethods;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;

namespace DshMobile.App.Terminal;

/// <summary>
/// The terminal surface (ADR-0041 PR-TERM-4 / N-TERM4-04/05): draws a <see cref="TerminalSession"/> viewport, scrolls the
/// transcript, maps hardware keys through <see cref="KeyHandler"/> and feeds IME text into the PTY.
/// </summary>
[Register("io.github.maiji1990.dshmobile.TerminalView")]
[Preserve(AllMembers = true)]
public sealed class TerminalView : View
{
    private float _textSizeSp = 12f;
    private TerminalTheme _theme = TerminalTheme.Dark;
    private static readonly TimeSpan Invalidations = TimeSpan.Zero;

    private readonly GestureDetector _gestures;
    private TerminalRenderer? _renderer;
    private TerminalSession? _session;
    private ActionMode? _actionMode;
    private int _pendingInvalidate;
    private int _scrollOffset;
    private bool _selecting;
    private int _selectionAnchorColumn;
    private int _selectionAnchorRow;
    private int _selectionCaretColumn;
    private int _selectionCaretRow;
    private bool _dragging;
    private int _draggingHandle; // 0 none, 1 selection start, 2 selection end
    private float _lastY;

    public TerminalView(Context context)
        : base(context)
    {
        _gestures = new GestureDetector(context, new GestureListener(this));
        Initialize();
    }

    public TerminalView(Context context, IAttributeSet? attrs)
        : base(context, attrs)
    {
        _gestures = new GestureDetector(context, new GestureListener(this));
        Initialize();
    }

    public TerminalView(Context context, IAttributeSet? attrs, int defStyleAttr)
        : base(context, attrs, defStyleAttr)
    {
        _gestures = new GestureDetector(context, new GestureListener(this));
        Initialize();
    }

    public TerminalView(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
        _gestures = new GestureDetector(Context, new GestureListener(this));
        Initialize();
    }

    /// <summary>Raised when the user selects text or asks for paste; the host may hook it for tests/telemetry.</summary>
    public event Action<string>? TextCopied;

    public TerminalSession? Session => _session;

    /// <summary>Sticky CTRL from the extra-keys bar: a single typed letter becomes its control code (Ctrl-C = 0x03).</summary>
    public bool CtrlActive { get; set; }

    public void Attach(TerminalSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_session is { } previous)
        {
            previous.Changed -= OnSessionChanged;
        }

        _session = session;
        session.Changed += OnSessionChanged;
        PostInvalidateOnAnimation();
    }

    public void Detach()
    {
        if (_session is { } session)
        {
            session.Changed -= OnSessionChanged;
        }

        _session = null;
        PostInvalidateOnAnimation();
    }

    public override bool OnCheckIsTextEditor() => true;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        if (outAttrs is not null)
        {
            // Raw terminal input: no autocorrect/prediction, no full-screen extract view.
            outAttrs.InputType = InputTypes.Null;
            outAttrs.ImeOptions = ImeFlags.NoExtractUi;
        }

        return new TerminalInputConnection(this);
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (_session is null || e is null)
        {
            return base.OnKeyDown(keyCode, e);
        }

        var meta = e.MetaState;
        var modifiers = KeyHandler.Modifiers(
            ctrl: (meta & MetaKeyStates.CtrlOn) != 0,
            alt: (meta & MetaKeyStates.AltOn) != 0,
            shift: (meta & MetaKeyStates.ShiftOn) != 0);
        var (cursorApplication, keypadApplication) = _session.ReadLocked(em => (em.CursorApplicationMode, em.KeypadApplicationMode));
        var sequence = KeyHandler.GetCode((int)keyCode, modifiers, cursorApplication, keypadApplication);
        if (sequence is not null)
        {
            SendText(sequence);
            return true;
        }

        // Printable keys (hardware keyboard, adb input text): forward the character the key map produced.
        if ((meta & (MetaKeyStates.CtrlOn | MetaKeyStates.AltOn)) == 0 && e.UnicodeChar > 0)
        {
            var printable = char.ConvertFromUtf32(e.UnicodeChar);
            if (!char.IsControl(printable, 0))
            {
                SendText(printable);
                return true;
            }
        }

        return base.OnKeyDown(keyCode, e);
    }

    /// <summary>Changes the font size (8..24 sp), rebuilds the renderer and asks the session to resize.</summary>
    public void ApplyTextSize(float sizeSp)
    {
        _textSizeSp = Math.Clamp(sizeSp, 8f, 24f);
        _renderer?.Dispose();
        _renderer = null;
        EnsureRenderer();
        ApplySize();
        Invalidate();
    }

    /// <summary>Switches the colour theme (dark / light / OLED); ANSI colours are unchanged.</summary>
    public void ApplyTheme(TerminalTheme theme)
    {
        _theme = theme;
        _renderer?.ApplyTheme(theme);
        Invalidate();
    }

    /// <summary>Recomputes the grid for the current view size and forwards it to the session.</summary>
    public void ApplySize()
    {
        if (_renderer is null || Width <= 0 || Height <= 0)
        {
            return;
        }

        var (columns, rows) = _renderer.Measure(Width, Height);
        _session?.RequestResize(columns, rows);
    }

    protected override void OnDraw(Canvas? canvas)
    {
        base.OnDraw(canvas);
        if (canvas is null)
        {
            return;
        }

        var session = _session;
        if (session is null || _renderer is null)
        {
            canvas.DrawColor(Color.Black);
            return;
        }

        var viewport = session.CopyViewport(-_scrollOffset);
        var colors = session.ReadLocked(em => em.Colors);
        var cursor = session.ReadLocked(em => (em.CursorX, em.CursorY, em.CursorVisible));
        var showCursor = cursor.CursorVisible && _scrollOffset == 0 && !_selecting;
        _renderer.Draw(
            canvas,
            viewport,
            colors,
            _selecting ? (SelectionStartColumn(), SelectionStartRow() + _scrollOffset) : null,
            _selecting ? (SelectionEndColumn(), SelectionEndRow() + _scrollOffset) : null,
            showCursor ? cursor.CursorX : -1,
            cursor.CursorY,
            showCursor);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        EnsureRenderer();
        if (_renderer is null)
        {
            return;
        }

        var (columns, rows) = _renderer.Measure(w, h);
        _session?.RequestResize(columns, rows);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null)
        {
            return base.OnTouchEvent(e);
        }

        _gestures.OnTouchEvent(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _lastY = e.GetY();
                _dragging = false;
                _draggingHandle = HitTestHandle((int)e.GetX(), (int)e.GetY());
                if (_draggingHandle != 0)
                {
                    return true;
                }

                return true;

            case MotionEventActions.Move when _selecting && _draggingHandle != 0:
                MoveSelectionHandle((int)e.GetX(), (int)e.GetY());
                return true;

            case MotionEventActions.Move when _selecting:
                ExtendSelection((int)e.GetX(), (int)e.GetY());
                return true;

            case MotionEventActions.Move:
            {
                var dy = e.GetY() - _lastY;
                var cellHeight = Math.Max(1, _renderer?.CellHeight ?? 1);
                if (Math.Abs(dy) >= cellHeight)
                {
                    ScrollByRows(-(int)Math.Round(dy / cellHeight));
                    _lastY = e.GetY();
                    _dragging = true;
                }

                return true;
            }

            case MotionEventActions.Up:
                if (_draggingHandle != 0)
                {
                    _draggingHandle = 0;
                    return true;
                }

                if (_selecting)
                {
                    ExtendSelection((int)e.GetX(), (int)e.GetY());
                    return true;
                }

                if (!_dragging)
                {
                    RequestFocus();
                    ShowIme();
                }

                return true;
        }

        return true;
    }

    internal void SendText(string text)
    {
        if (string.IsNullOrEmpty(text) || _session is not { } session)
        {
            return;
        }

        if (CtrlActive && text.Length == 1 && char.IsAsciiLetter(text[0]))
        {
            // Ctrl-A..Ctrl-Z are the printable letter masked with 0x1f (Ctrl-C = 0x03, Ctrl-D = 0x04).
            var control = (char)(char.ToUpperInvariant(text[0]) & 0x1f);
            _ = session.WriteAsync(Encoding.UTF8.GetBytes([control]));
            return;
        }

        _ = session.WriteAsync(Encoding.UTF8.GetBytes(text));
    }

    internal void SendBackspaces(int count)
    {
        if (count <= 0)
        {
            return;
        }

        SendText(string.Concat(Enumerable.Repeat("\u007f", Math.Min(count, 64))));
    }

    internal bool HandleKeyEvent(KeyEvent? e) => e is not null && OnKeyDown(e.KeyCode, e);

    protected override void OnFocusChanged(bool gainFocus, FocusSearchDirection direction, Rect? previouslyFocusedRect)
    {
        base.OnFocusChanged(gainFocus, direction, previouslyFocusedRect);
        if (gainFocus)
        {
            PostInvalidateOnAnimation();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Detach();
            _renderer?.Dispose();
            _renderer = null;
            _gestures.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Initialize()
    {
        Focusable = true;
        FocusableInTouchMode = true;
        Clickable = true;
        SetBackgroundColor(Color.Black);
    }

    private void EnsureRenderer()
    {
        if (_renderer is not null)
        {
            return;
        }

        _renderer = new TerminalRenderer(Context!, _textSizeSp);
        _renderer.ApplyTheme(_theme);
    }

    private void OnSessionChanged(TerminalSession session)
    {
        if (session.State == TerminalSessionState.Exited || session.State == TerminalSessionState.Closed)
        {
            _scrollOffset = Math.Min(_scrollOffset, 0);
        }

        // Coalesce bursts into at most one invalidate per frame.
        if (Interlocked.Exchange(ref _pendingInvalidate, 1) == 0)
        {
            Post(() =>
            {
                Volatile.Write(ref _pendingInvalidate, 0);
                Invalidate();
            });
        }
    }

    private void ScrollByRows(int rows)
    {
        if (_session is null || _renderer is null)
        {
            return;
        }

        var transcript = _session.ReadLocked(em => em.Buffer.ActiveTranscriptRows);
        _scrollOffset = Math.Clamp(_scrollOffset + rows, -transcript, 0);
        Invalidate();
    }

    private void BeginWordSelection(int x, int y)
    {
        if (_session is null || _renderer is null)
        {
            return;
        }

        var column = Math.Clamp(x / _renderer.CellWidth, 0, _renderer.Columns - 1);
        var viewportRow = Math.Clamp(y / _renderer.CellHeight, 0, _renderer.Rows - 1);
        var row = viewportRow - _scrollOffset;
        _selecting = true;
        _selectionAnchorColumn = column;
        _selectionAnchorRow = row;
        _selectionCaretColumn = column;
        _selectionCaretRow = row;
        Invalidate();
        _actionMode ??= StartActionMode(new SelectionActionMode(this));
    }

    private int HitTestHandle(int x, int y)
    {
        if (!_selecting || _renderer is null)
        {
            return 0;
        }

        var start = _renderer.HandleCenter(SelectionStartColumn(), SelectionStartRow() + _scrollOffset, start: true);
        var end = _renderer.HandleCenter(SelectionEndColumn(), SelectionEndRow() + _scrollOffset, start: false);
        var threshold = _renderer.HandleRadius * 1.8f;
        if (Distance(x, y, start) <= threshold)
        {
            return 1;
        }

        return Distance(x, y, end) <= threshold ? 2 : 0;
    }

    private static double Distance(int x, int y, (float X, float Y) point) =>
        Math.Sqrt(Math.Pow(x - point.X, 2) + Math.Pow(y - point.Y, 2));

    private void MoveSelectionHandle(int x, int y)
    {
        if (_renderer is null)
        {
            return;
        }

        var column = Math.Clamp(x / _renderer.CellWidth, 0, _renderer.Columns - 1);
        var row = Math.Clamp(y / _renderer.CellHeight, 0, _renderer.Rows - 1) - _scrollOffset;
        if (_draggingHandle == 1)
        {
            _selectionAnchorColumn = column;
            _selectionAnchorRow = row;
        }
        else
        {
            _selectionCaretColumn = column;
            _selectionCaretRow = row;
        }

        Invalidate();
    }

    private void ExtendSelection(int x, int y)
    {
        if (_renderer is null)
        {
            return;
        }

        _selectionCaretColumn = Math.Clamp(x / _renderer.CellWidth, 0, _renderer.Columns - 1);
        _selectionCaretRow = Math.Clamp(y / _renderer.CellHeight, 0, _renderer.Rows - 1) - _scrollOffset;
        Invalidate();
    }

    private void EndSelection()
    {
        _selecting = false;
        _actionMode?.Finish();
        _actionMode = null;
        Invalidate();
    }

    private int SelectionStartColumn() => Math.Min(_selectionAnchorColumn, _selectionCaretColumn);

    private int SelectionEndColumn() => Math.Max(_selectionAnchorColumn, _selectionCaretColumn);

    private int SelectionStartRow() => _selectionAnchorRow <= _selectionCaretRow ? _selectionAnchorRow : _selectionCaretRow;

    private int SelectionEndRow() => _selectionAnchorRow <= _selectionCaretRow ? _selectionCaretRow : _selectionAnchorRow;

    private void CopySelection()
    {
        if (_session is not { } session)
        {
            return;
        }

        var text = session.ReadLocked(em => em.GetSelectedText(
            SelectionStartColumn(), SelectionStartRow(), SelectionEndColumn(), SelectionEndRow()));
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clipboard = Context?.GetSystemService(Context.ClipboardService) as Android.Content.ClipboardManager;
        clipboard?.PrimaryClip = ClipData.NewPlainText("terminal", text);
        TextCopied?.Invoke(text);
        EndSelection();
    }

    private void PasteClipboard()
    {
        if (_session is not { } session)
        {
            return;
        }

        var clipboard = Context?.GetSystemService(Context.ClipboardService) as Android.Content.ClipboardManager;
        var text = clipboard?.PrimaryClip?.GetItemAt(0)?.CoerceToText(Context!)?.ToString();
        if (!string.IsNullOrEmpty(text))
        {
            _ = session.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
    }

    private void ShowIme()
    {
        if (Context?.GetSystemService(Context.InputMethodService) is InputMethodManager imm)
        {
            imm.ShowSoftInput(this, ShowFlags.Implicit);
        }
    }

    private sealed class GestureListener(TerminalView owner) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent? e) => true;

        public override void OnLongPress(MotionEvent? e)
        {
            if (e is not null)
            {
                owner.BeginWordSelection((int)e.GetX(), (int)e.GetY());
            }
        }
    }

    private sealed class SelectionActionMode(TerminalView owner) : Java.Lang.Object, ActionMode.ICallback
    {
        private const int CopyId = 1;
        private const int PasteId = 2;

        public bool OnCreateActionMode(ActionMode? mode, IMenu? menu)
        {
            menu?.Add(0, CopyId, 0, owner.Context!.GetString(Resource.String.terminal_copy_selection));
            menu?.Add(0, PasteId, 1, owner.Context!.GetString(Resource.String.terminal_paste));
            return true;
        }

        public bool OnPrepareActionMode(ActionMode? mode, IMenu? menu) => false;

        public bool OnActionItemClicked(ActionMode? mode, IMenuItem? item)
        {
            switch (item?.ItemId)
            {
                case CopyId:
                    owner.CopySelection();
                    return true;
                case PasteId:
                    owner.PasteClipboard();
                    mode?.Finish();
                    return true;
                default:
                    return false;
            }
        }

        public void OnDestroyActionMode(ActionMode? mode)
        {
            owner._selecting = false;
            owner._actionMode = null;
            owner.Invalidate();
        }
    }

    private sealed class TerminalInputConnection(TerminalView view) : BaseInputConnection(view, true)
    {
        public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
        {
            view.SendText(text?.ToString() ?? string.Empty);
            return true;
        }

        public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
        {
            view.SendText(text?.ToString() ?? string.Empty);
            return true;
        }

        public override bool FinishComposingText() => true;

        public override bool DeleteSurroundingText(int beforeLength, int afterLength)
        {
            view.SendBackspaces(beforeLength);
            return true;
        }

        public override bool SendKeyEvent(KeyEvent? e) => e?.Action == KeyEventActions.Down && view.HandleKeyEvent(e);
    }
}
