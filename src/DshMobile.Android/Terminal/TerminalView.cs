#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Views.InputMethods;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;
using Java.Lang;
using System.Text;
using ClipboardManager = Android.Content.ClipboardManager;
using Math = System.Math;
using Object = Java.Lang.Object;

#endregion

namespace DshMobile.App.Terminal;

/// <summary>
///     The terminal surface (ADR-0041 PR-TERM-4 / N-TERM4-04/05): draws a <see cref="TerminalSession" /> viewport, scrolls
///     the
///     transcript, maps hardware keys through <see cref="KeyHandler" /> and feeds IME text into the PTY.
/// </summary>
[Register("io.github.maiji1990.dshmobile.TerminalView")]
#pragma warning disable CS0618 // Android's linker still honours Preserve; DynamicDependency cannot annotate a type.
[Preserve(AllMembers = true)]
#pragma warning restore CS0618
public sealed class TerminalView : View
{
    private const int ResizeDebounceMs = 120;
    private static readonly TimeSpan Invalidations = TimeSpan.Zero;

    private readonly GestureDetector _gestures;
    private readonly TerminalHighlightEngine _highlighter = new();
    private readonly Handler _resizeHandler = new(Looper.MainLooper!);
    private ActionMode? _actionMode;
    private bool _dragging;
    private int _draggingHandle; // 0 none, 1 selection start, 2 selection end
    private TerminalHighlightOptions _highlightOptions = TerminalHighlightOptions.Default;
    private float _lastY;
    private int _pendingInvalidate;
    private TerminalRenderer? _renderer;
    private Runnable _resizeRunnable = null!;
    private ScaleGestureDetector _scaleDetector = null!;
    private int _scrollOffset;
    private bool _selecting;
    private int _selectionAnchorColumn;
    private int _selectionAnchorRow;
    private int _selectionCaretColumn;
    private int _selectionCaretRow;
    private float _textSizeSp = 12f;
    private TerminalTheme _theme = TerminalTheme.Dark;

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

    public TerminalSession? Session { get; private set; }

    /// <summary>Sticky CTRL from the extra-keys bar: a single typed letter becomes its control code (Ctrl-C = 0x03).</summary>
    public bool CtrlActive { get; set; }

    /// <summary>Sticky ALT: the next text is prefixed with ESC (Meta convention).</summary>
    public bool AltActive { get; set; }

    /// <summary>Raised when the user selects text or asks for paste; the host may hook it for tests/telemetry.</summary>
    public event Action<string>? TextCopied;

    /// <summary>Raised after a sticky modifier was applied to one keystroke; the activity clears the unlocked state.</summary>
    public event Action? ModifiersConsumed;

    /// <summary>Raised when a pinch gesture picked a new text size; the activity persists it.</summary>
    public event Action<float>? TextSizeChangeRequested;

    public void Attach(TerminalSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Session is { } previous) previous.Changed -= OnSessionChanged;

        Session = session;
        session.Changed += OnSessionChanged;
        PostInvalidateOnAnimation();
    }

    public void Detach()
    {
        if (Session is { } session) session.Changed -= OnSessionChanged;

        Session = null;
        PostInvalidateOnAnimation();
    }

    public override bool OnCheckIsTextEditor()
    {
        return true;
    }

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
        if (Session is null || e is null) return base.OnKeyDown(keyCode, e);

        var meta = e.MetaState;
        var modifiers = KeyHandler.Modifiers
            (
             (meta & MetaKeyStates.CtrlOn) != 0,
             (meta & MetaKeyStates.AltOn) != 0,
             (meta & MetaKeyStates.ShiftOn) != 0
            );
        var (cursorApplication, keypadApplication) = Session.ReadLocked
            (em => (em.CursorApplicationMode, em.KeypadApplicationMode));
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

    /// <summary>
    ///     Turns the semantic overlay on or off. The overlay is read-only: the emulator buffer, reflow and selection are
    ///     untouched either way, so this is a pure repaint.
    /// </summary>
    public void ApplySemanticHighlighting(bool enabled)
    {
        _highlightOptions = _highlightOptions with
        {
            EnableInputHighlight = enabled,
            EnableOutputHighlight = enabled
        };
        _highlighter.Invalidate();
        Invalidate();
    }

    /// <summary>
    ///     Provides the guest <c>$PATH</c> executable names so a misspelled command can be painted red. <c>null</c> (remote
    ///     SSH, runtime not installed, scan still running) keeps the command slot neutral instead of guessing.
    /// </summary>
    public void ApplyKnownCommands(IReadOnlySet<string>? knownCommands)
    {
        _highlightOptions = _highlightOptions with { KnownCommands = knownCommands };
        _highlighter.Invalidate();
        Invalidate();
    }

    /// <summary>Recomputes the grid for the current view size and forwards it to the session.</summary>
    public void ApplySize()
    {
        if (_renderer is null || Width <= 0 || Height <= 0) return;

        ApplyGridNow();
    }

    protected override void OnDraw(Canvas? canvas)
    {
        if (canvas is null) return;
        base.OnDraw(canvas);

        var session = Session;
        if (session is null || _renderer is null)
        {
            canvas.DrawColor(new Color(TerminalRenderer.PaletteFor(_theme, new TerminalColors()).Background));
            return;
        }

        var viewport = session.CopyViewport(-_scrollOffset);
        var overlay = _highlighter.Highlight(viewport.Lines, _highlightOptions, viewport.AlternateScreen);
        var colors = session.ReadLocked(em => em.Colors);
        var cursor = session.ReadLocked(em => (em.CursorX, em.CursorY, em.CursorVisible));
        var showCursor = cursor.CursorVisible && _scrollOffset == 0 && !_selecting;
        canvas.Save();
        canvas.Translate(PaddingLeft, PaddingTop);
        _renderer.Draw
            (
             canvas,
             viewport,
             overlay,
             colors,
             _selecting ? (SelectionStartColumn(), SelectionStartRow() + _scrollOffset) : null,
             _selecting ? (SelectionEndColumn(), SelectionEndRow() + _scrollOffset) : null,
             showCursor ? cursor.CursorX : -1,
             cursor.CursorY,
             showCursor
            );
        canvas.Restore();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        EnsureRenderer();
        if (_renderer is null) return;

        // The keyboard animation fires size changes every frame; resizing the PTY each frame makes vim/tmux repaint
        // garbage, so coalesce them into one resize 120 ms after the layout settles.
        _resizeHandler.RemoveCallbacks(_resizeRunnable);
        if (Width > 0 && Height > 0) _resizeHandler.PostDelayed(_resizeRunnable, ResizeDebounceMs);
    }

    private void ApplyGridNow()
    {
        if (_renderer is null || Width <= 0 || Height <= 0) return;

        var (columns, rows) = _renderer.Measure
            (
             Math.Max(1, Width - PaddingLeft - PaddingRight),
             Math.Max(1, Height - PaddingTop - PaddingBottom)
            );
        Session?.RequestResize(columns, rows);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return base.OnTouchEvent(e);

        _scaleDetector.OnTouchEvent(e);
        if (_scaleDetector.IsInProgress) return true;

        _gestures.OnTouchEvent(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _lastY = e.GetY();
                _dragging = false;
                _draggingHandle = HitTestHandle((int)e.GetX(), (int)e.GetY());
                if (_draggingHandle != 0) return true;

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
        if (string.IsNullOrEmpty(text) || Session is not { } session) return;

        var consumed = false;
        if (CtrlActive && text.Length == 1 && char.IsAsciiLetter(text[0]))
        {
            // Ctrl-A..Ctrl-Z are the printable letter masked with 0x1f (Ctrl-C = 0x03, Ctrl-D = 0x04).
            var control = (char)(char.ToUpperInvariant(text[0]) & 0x1f);
            _ = session.WriteAsync(Encoding.UTF8.GetBytes([control]));
            consumed = true;
        }
        else if (AltActive)
        {
            _ = session.WriteAsync(Encoding.UTF8.GetBytes("\u001b" + text));
            consumed = true;
        }
        else
        {
            _ = session.WriteAsync(Encoding.UTF8.GetBytes(text));
        }

        if (consumed) ModifiersConsumed?.Invoke();
    }

    internal void SendBackspaces(int count)
    {
        if (count <= 0) return;

        SendText(string.Concat(Enumerable.Repeat("\u007f", Math.Min(count, 64))));
    }

    internal bool HandleKeyEvent(KeyEvent? e)
    {
        return e is not null && OnKeyDown(e.KeyCode, e);
    }

    protected override void OnFocusChanged(bool gainFocus, FocusSearchDirection direction, Rect? previouslyFocusedRect)
    {
        base.OnFocusChanged(gainFocus, direction, previouslyFocusedRect);
        if (gainFocus) PostInvalidateOnAnimation();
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
        _resizeRunnable = new Runnable(ApplyGridNow);
        _scaleDetector = new ScaleGestureDetector(Context!, new ScaleListener(this));
        Focusable = true;
        FocusableInTouchMode = true;
        Clickable = true;
    }

    private void EnsureRenderer()
    {
        if (_renderer is not null) return;

        _renderer = new TerminalRenderer(Context!, _textSizeSp);
        _renderer.ApplyTheme(_theme);
    }

    private void OnSessionChanged(TerminalSession session)
    {
        if (session.State == TerminalSessionState.Exited || session.State == TerminalSessionState.Closed)
            _scrollOffset = Math.Min(_scrollOffset, 0);

        // Coalesce bursts into at most one invalidate per frame.
        if (Interlocked.Exchange(ref _pendingInvalidate, 1) == 0)
            Post
                (() =>
                 {
                     Volatile.Write(ref _pendingInvalidate, 0);
                     Invalidate();
                 }
                );
    }

    private void ScrollByRows(int rows)
    {
        if (Session is null || _renderer is null) return;

        var transcript = Session.ReadLocked(em => em.Buffer.ActiveTranscriptRows);
        _scrollOffset = Math.Clamp(_scrollOffset + rows, -transcript, 0);
        Invalidate();
    }

    private void BeginWordSelection(int x, int y)
    {
        if (Session is null || _renderer is null) return;

        var column = Math.Clamp((x - PaddingLeft) / _renderer.CellWidth, 0, _renderer.Columns - 1);
        var viewportRow = Math.Clamp((y - PaddingTop) / _renderer.CellHeight, 0, _renderer.Rows - 1);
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
        if (!_selecting || _renderer is null) return 0;

        var start = _renderer.HandleCenter(SelectionStartColumn(), SelectionStartRow() + _scrollOffset, true);
        var end = _renderer.HandleCenter(SelectionEndColumn(), SelectionEndRow() + _scrollOffset, false);
        start = (start.X + PaddingLeft, start.Y + PaddingTop);
        end = (end.X + PaddingLeft, end.Y + PaddingTop);
        var threshold = _renderer.HandleRadius * 1.8f;
        if (Distance(x, y, start) <= threshold) return 1;

        return Distance(x, y, end) <= threshold ? 2 : 0;
    }

    private static double Distance(int x, int y, (float X, float Y) point)
    {
        return Math.Sqrt(Math.Pow(x - point.X, 2) + Math.Pow(y - point.Y, 2));
    }

    private void MoveSelectionHandle(int x, int y)
    {
        if (_renderer is null) return;

        var column = Math.Clamp((x - PaddingLeft) / _renderer.CellWidth, 0, _renderer.Columns - 1);
        var row = Math.Clamp((y - PaddingTop) / _renderer.CellHeight, 0, _renderer.Rows - 1) - _scrollOffset;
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
        if (_renderer is null) return;

        _selectionCaretColumn = Math.Clamp((x - PaddingLeft) / _renderer.CellWidth, 0, _renderer.Columns - 1);
        _selectionCaretRow = Math.Clamp((y - PaddingTop) / _renderer.CellHeight, 0, _renderer.Rows - 1) - _scrollOffset;
        Invalidate();
    }

    private void EndSelection()
    {
        _selecting = false;
        _actionMode?.Finish();
        _actionMode = null;
        Invalidate();
    }

    private int SelectionStartColumn()
    {
        return Math.Min(_selectionAnchorColumn, _selectionCaretColumn);
    }

    private int SelectionEndColumn()
    {
        return Math.Max(_selectionAnchorColumn, _selectionCaretColumn);
    }

    private int SelectionStartRow()
    {
        return _selectionAnchorRow <= _selectionCaretRow ? _selectionAnchorRow : _selectionCaretRow;
    }

    private int SelectionEndRow()
    {
        return _selectionAnchorRow <= _selectionCaretRow ? _selectionCaretRow : _selectionAnchorRow;
    }

    private void CopySelection()
    {
        if (Session is not { } session) return;

        var text = session.ReadLocked
            (em => em.GetSelectedText
                 (
                  SelectionStartColumn(), SelectionStartRow(), SelectionEndColumn(), SelectionEndRow()
                 )
            );
        if (string.IsNullOrEmpty(text)) return;

        var clipboard = Context?.GetSystemService(Context.ClipboardService) as ClipboardManager;
        clipboard?.PrimaryClip = ClipData.NewPlainText("terminal", text);
        TextCopied?.Invoke(text);
        EndSelection();
    }

    private void PasteClipboard()
    {
        if (Session is not { } session) return;

        var clipboard = Context?.GetSystemService(Context.ClipboardService) as ClipboardManager;
        var text = clipboard?.PrimaryClip?.GetItemAt(0)?.CoerceToText(Context!);
        if (!string.IsNullOrEmpty(text)) _ = session.WriteAsync(Encoding.UTF8.GetBytes(text));
    }

    private void ShowIme()
    {
        if (Context?.GetSystemService(Context.InputMethodService) is InputMethodManager imm)
            imm.ShowSoftInput(this, ShowFlags.Implicit);
    }

    private void AdjustTextSize(float delta)
    {
        var next = Math.Clamp(_textSizeSp + delta, 10f, 22f);
        if (Math.Abs(next - _textSizeSp) < 0.01f) return;

        ApplyTextSize(next);
        TextSizeChangeRequested?.Invoke(next);
    }

    private sealed class ScaleListener(TerminalView owner) : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScale(ScaleGestureDetector? detector)
        {
            if (detector is null) return false;

            // One sp per pinch step keeps the action deliberate; the activity persists the result.
            if (detector.ScaleFactor >= 1.03f)
                owner.AdjustTextSize(1f);
            else if (detector.ScaleFactor <= 0.97f) owner.AdjustTextSize(-1f);

            return true;
        }
    }

    private sealed class GestureListener(TerminalView owner) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent? e)
        {
            return true;
        }

        public override void OnLongPress(MotionEvent? e)
        {
            if (e is not null) owner.BeginWordSelection((int)e.GetX(), (int)e.GetY());
        }
    }

    private sealed class SelectionActionMode(TerminalView owner) : Object, ActionMode.ICallback
    {
        private const int CopyId = 1;
        private const int PasteId = 2;

        public bool OnCreateActionMode(ActionMode? mode, IMenu? menu)
        {
            menu?.Add(0, CopyId, 0, owner.Context!.GetString(ResourceConstant.String.terminal_copy_selection));
            menu?.Add(0, PasteId, 1, owner.Context!.GetString(ResourceConstant.String.terminal_paste));
            return true;
        }

        public bool OnPrepareActionMode(ActionMode? mode, IMenu? menu)
        {
            return false;
        }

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
        private string _composing = string.Empty;

        public override bool SetComposingText(ICharSequence? text, int newCursorPosition)
        {
            // Buffer the pinyin/composition instead of streaming every keystroke into the PTY:
            // otherwise "nihao" reaches the shell as nninihnihanihao before the Chinese word is committed.
            _composing = text?.ToString() ?? string.Empty;
            return true;
        }

        public override bool CommitText(ICharSequence? text, int newCursorPosition)
        {
            _composing = string.Empty;
            var committed = text?.ToString();
            if (!string.IsNullOrEmpty(committed)) view.SendText(committed);

            return true;
        }

        public override bool FinishComposingText()
        {
            if (_composing.Length > 0)
            {
                var pending = _composing;
                _composing = string.Empty;
                view.SendText(pending);
            }

            return true;
        }

        public override bool DeleteSurroundingText(int beforeLength, int afterLength)
        {
            if (_composing.Length > 0 && beforeLength > 0)
            {
                var cut = Math.Min(beforeLength, _composing.Length);
                _composing = _composing[..^cut];
                beforeLength -= cut;
            }

            if (beforeLength > 0) view.SendBackspaces(beforeLength);

            return true;
        }

        public override bool SendKeyEvent(KeyEvent? e)
        {
            if (e?.Action != KeyEventActions.Down) return false;

            FinishComposingText();
            return view.HandleKeyEvent(e);
        }
    }
}
