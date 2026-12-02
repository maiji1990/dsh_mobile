#region

using Android.Content;
using Android.Graphics;
using Android.Util;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;

#endregion

namespace DshMobile.App.Terminal;

/// <summary>
///     Draws a <see cref="TerminalViewport" /> on a Canvas (ADR-0041 PR-TERM-4 / N-TERM4-03): fixed-cell metrics, palette
///     colours, style runs per row, inverse/dim/underline/strikethrough, selection and the cursor block. Text is drawn
///     with
///     <c>Canvas.DrawTextRun(char[])</c> over a reusable buffer — no per-character strings per frame.
/// </summary>
public sealed class TerminalRenderer : IDisposable
{
    private static readonly int[] LightAnsi16 =
    [
        unchecked((int)0xff24292f), unchecked((int)0xffcf222e), unchecked((int)0xff116329), unchecked((int)0xff9a6700),
        unchecked((int)0xff0969da), unchecked((int)0xff8250df), unchecked((int)0xff1b7c83), unchecked((int)0xff6e7781),
        unchecked((int)0xff57606a), unchecked((int)0xffa40e26), unchecked((int)0xff1a7f37), unchecked((int)0xff633c01),
        unchecked((int)0xff218bff), unchecked((int)0xffa475f9), unchecked((int)0xff3192aa), unchecked((int)0xff8c959f)
    ];

    private readonly Paint _cursor = new();
    private readonly Paint _cursorBar = new();
    private readonly Paint _fill = new();
    private readonly Paint _handle = new();
    private readonly Paint _handleRing = new();
    private readonly Paint _selection = new();
    private readonly Paint _text = new(PaintFlags.AntiAlias);
    private char[] _run = new char[256];
    private TerminalTheme _theme = TerminalTheme.Dark;

    public TerminalRenderer(Context context, float textSizeSp)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scaled = TypedValue.ApplyDimension
            (ComplexUnitType.Sp, textSizeSp, context.Resources!.DisplayMetrics!);
        _text.TextSize = scaled;
        _text.SetTypeface(Typeface.Monospace);
        _text.Color = Color.White;
        _fill.SetStyle(Paint.Style.Fill);
        _selection.SetStyle(Paint.Style.Fill);
        _cursor.SetStyle(Paint.Style.Fill);
        _handle.SetStyle(Paint.Style.Fill);
        _handleRing.SetStyle(Paint.Style.Stroke);
        _handleRing.StrokeWidth = 2f;
        _handleRing.Color = Color.White;
        _cursorBar.SetStyle(Paint.Style.Fill);

        var metrics = _text.GetFontMetrics()!;
        // 1.15x line box leaves breathing room between rows (Graphite spacing) instead of a solid text wall.
        CellHeight = Math.Max(1, (int)Math.Ceiling((metrics.Descent - metrics.Ascent + metrics.Leading) * 1.15f));
        CellWidth = Math.Max(1, (int)Math.Ceiling(_text.MeasureText("M")));
        TextSize = scaled;
    }

    public float TextSize { get; }

    public int CellWidth { get; }

    public int CellHeight { get; }

    public int Columns { get; private set; } = 80;

    public int Rows { get; private set; } = 24;

    /// <summary>Radius in pixels of the selection handles drawn at both ends of the selection.</summary>
    public float HandleRadius => Math.Max(10f, CellWidth * 0.55f);

    public void Dispose()
    {
        _text.Dispose();
        _fill.Dispose();
        _selection.Dispose();
        _cursor.Dispose();
        _cursorBar.Dispose();
        _handle.Dispose();
        _handleRing.Dispose();
    }

    public void ApplyTheme(TerminalTheme theme)
    {
        _theme = theme;
        var accent = AccentFor(theme);
        _selection.Color = Color.Argb(72, accent.R, accent.G, accent.B);
        _handle.Color = accent;
        _cursorBar.Color = accent;
    }

    private static Color AccentFor(TerminalTheme theme)
    {
        return theme switch
               {
                   TerminalTheme.Light => Color.ParseColor("#1A73E8")!,
                   TerminalTheme.Oled  => Color.ParseColor("#9AA0A6")!,
                   _                   => Color.ParseColor("#8AB4F8")!
               };
    }

    /// <summary>Default foreground/background for the active theme (ANSI colours stay as configured).</summary>
    public static (int Foreground, int Background) PaletteFor(TerminalTheme theme, TerminalColors colors)
    {
        return theme switch
               {
                   TerminalTheme.Light => (unchecked((int)0xff1f2328), unchecked((int)0xfff7f8fa)),
                   TerminalTheme.Oled  => (unchecked((int)0xffd4d8df), unchecked((int)0xff000000)),
                   _                   => (unchecked((int)0xffe2e6ec), unchecked((int)0xff121417))
               };
    }

    /// <summary>Recomputes the grid for a view size; returns the new (columns, rows).</summary>
    public (int Columns, int Rows) Measure(int widthPx, int heightPx)
    {
        Columns = Math.Max(1, widthPx / CellWidth);
        Rows = Math.Max(1, heightPx / CellHeight);
        return (Columns, Rows);
    }

    /// <param name="selectionStart">Selection start in viewport coordinates, or null.</param>
    /// <param name="selectionEnd">Selection end in viewport coordinates, or null.</param>
    /// <param name="overlay">
    ///     Read-only style overlay from <see cref="TerminalHighlightEngine" />; <c>null</c>, or a <c>null</c> row, draws the
    ///     emulator's own styles.
    /// </param>
    public void Draw
    (
        Canvas canvas,
        TerminalViewport viewport,
        TerminalHighlightOverlay? overlay,
        TerminalColors colors,
        (int Column, int Row)? selectionStart,
        (int Column, int Row)? selectionEnd,
        int cursorColumn,
        int cursorRow,
        bool showCursor
    )
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(colors);

        var (themeForeground, themeBackground) = PaletteFor(_theme, colors);
        canvas.DrawColor(new Color(themeBackground));
        var metrics = _text.GetFontMetrics()!;
        var baselineOffset = -metrics.Ascent + Math.Max(0f, (CellHeight - (metrics.Descent - metrics.Ascent)) / 2f);

        for (var row = 0; row < viewport.Rows && row < Rows; row++)
        {
            var line = viewport.Lines[row];
            var styles = overlay?[row] ?? line.Styles;
            var y = row * CellHeight;
            DrawBackgrounds(canvas, styles, colors, themeForeground, themeBackground, y);
            DrawText(canvas, line.Cells, styles, colors, themeForeground, themeBackground, y + baselineOffset);
        }

        DrawSelection(canvas, viewport, selectionStart, selectionEnd);

        DrawSelectionHandles(canvas, selectionStart, selectionEnd);

        if (showCursor && cursorRow >= 0 && cursorRow < Rows && cursorColumn >= 0 && cursorColumn < viewport.Columns)
        {
            var cursorColor = new Color(colors[TextStyle.ColorIndexCursor]);
            _cursor.Color = Color.Argb(96, cursorColor.R, cursorColor.G, cursorColor.B);
            canvas.DrawRect
                (
                 cursorColumn * CellWidth, cursorRow * CellHeight, (cursorColumn + 1) * CellWidth,
                 (cursorRow + 1) * CellHeight, _cursor
                );
            canvas.DrawRect
                (
                 cursorColumn * CellWidth, cursorRow * CellHeight, cursorColumn * CellWidth + 2f * CellWidth / 8f,
                 (cursorRow + 1) * CellHeight, _cursorBar
                );
        }
    }

    private void DrawBackgrounds
    (
        Canvas canvas,
        IReadOnlyList<long> styles,
        TerminalColors colors,
        int themeForeground,
        int themeBackground,
        int y
    )
    {
        var column = 0;
        while (column < styles.Count)
        {
            var background = Resolve(styles[column], colors, themeForeground, themeBackground).Background;
            var runEnd = column + 1;
            while (runEnd < styles.Count &&
                   Resolve(styles[runEnd], colors, themeForeground, themeBackground).Background == background)
                runEnd++;

            if (background != themeBackground)
            {
                _fill.Color = new Color(background);
                canvas.DrawRect(column * CellWidth, y, runEnd * CellWidth, y + CellHeight, _fill);
            }

            column = runEnd;
        }
    }

    private void DrawText
    (
        Canvas canvas,
        IReadOnlyList<string> cells,
        IReadOnlyList<long> styles,
        TerminalColors colors,
        int themeForeground,
        int themeBackground,
        float baseline
    )
    {
        var runLength = 0;
        var runStartColumn = 0;
        long runStyle = -1;
        for (var column = 0; column < cells.Count; column++)
        {
            var cell = cells[column];
            if (cell.Length == 0) continue; // continuation half of a wide character

            // Continuation columns carry an empty cell; skip them without emitting a space.
            var style = styles[column];
            var codePoint = char.ConvertToUtf32(cell, 0);
            var isWide = WcWidth.Width(codePoint) == 2;
            var isAscii = codePoint >= 0x20 && codePoint <= 0x7e;
            if (runLength > 0 && style != runStyle)
            {
                FlushRun
                    (canvas, baseline, runStartColumn, runStyle, colors, themeForeground, themeBackground, runLength);
                runLength = 0;
            }

            if (!isAscii)
            {
                // Non-ASCII glyphs (CJK, box drawing, arrows, emoji) are not guaranteed to advance exactly
                // 1x/2x CellWidth in the font, so anchor each one at its own grid column to keep the row aligned.
                if (runLength > 0)
                {
                    FlushRun
                        (
                         canvas, baseline, runStartColumn, runStyle, colors, themeForeground, themeBackground, runLength
                        );
                    runLength = 0;
                }

                DrawCell(canvas, cell, column, style, colors, themeForeground, themeBackground, baseline);
                if (isWide) column++;

                continue;
            }

            if (runLength == 0)
            {
                runStyle = style;
                runStartColumn = column;
            }

            EnsureRunCapacity(runLength + cell.Length);
            cell.CopyTo(0, _run, runLength, cell.Length);
            runLength += cell.Length;

            if (isWide) column++; // the continuation column contributes nothing
        }

        if (runLength > 0)
            FlushRun(canvas, baseline, runStartColumn, runStyle, colors, themeForeground, themeBackground, runLength);
    }

    private void FlushRun
    (
        Canvas canvas,
        float baseline,
        int startColumn,
        long style,
        TerminalColors colors,
        int themeForeground,
        int themeBackground,
        int runLength
    )
    {
        ApplyTextPaint(style, colors, themeForeground, themeBackground);
        canvas.DrawTextRun(_run, 0, runLength, 0, runLength, startColumn * CellWidth, baseline, false, _text);
    }

    private void DrawCell
    (
        Canvas canvas,
        string cell,
        int column,
        long style,
        TerminalColors colors,
        int themeForeground,
        int themeBackground,
        float baseline
    )
    {
        ApplyTextPaint(style, colors, themeForeground, themeBackground);
        canvas.DrawText(cell, column * CellWidth, baseline, _text);
    }

    private void ApplyTextPaint(long style, TerminalColors colors, int themeForeground, int themeBackground)
    {
        var (foreground, _) = Resolve(style, colors, themeForeground, themeBackground);
        var effect = TextStyle.DecodeEffect(style);
        _text.Color = new Color(foreground);
        _text.FakeBoldText = (effect & TextStyle.Bold) != 0;
        _text.UnderlineText = (effect & TextStyle.Underline) != 0;
        _text.StrikeThruText = (effect & TextStyle.Strikethrough) != 0;
        _text.TextSkewX = (effect & TextStyle.Italic) != 0 ? -0.25f : 0f;
    }

    /// <summary>Screen position of the start/end handle for hit testing (the pointer view uses the same math).</summary>
    public (float X, float Y) HandleCenter(int column, int row, bool start)
    {
        return ((start ? column : column + 1) * CellWidth, ((row + 1) * CellHeight) + (HandleRadius * 0.6f));
    }

    private void DrawSelectionHandles(Canvas canvas, (int Column, int Row)? start, (int Column, int Row)? end)
    {
        if (start is not { } a || end is not { } b) return;

        DrawHandle(canvas, a.Column, a.Row, true);
        DrawHandle(canvas, b.Column, b.Row, false);
    }

    private void DrawHandle(Canvas canvas, int column, int row, bool start)
    {
        var (x, y) = HandleCenter(column, row, start);
        canvas.DrawCircle(x, y, HandleRadius, _handle);
        canvas.DrawCircle(x, y, HandleRadius, _handleRing);
    }

    private void DrawSelection
        (Canvas canvas, TerminalViewport viewport, (int Column, int Row)? start, (int Column, int Row)? end)
    {
        if (start is not { } a || end is not { } b) return;

        var (first, last) = a.Row <= b.Row ? (a, b) : (b, a);
        for (var row = Math.Max(0, first.Row); row <= Math.Min(last.Row, viewport.Rows - 1); row++)
        {
            var from = row == first.Row ? Math.Clamp(first.Column, 0, viewport.Columns - 1) : 0;
            var to = row == last.Row ? Math.Clamp(last.Column, 0, viewport.Columns - 1) + 1 : viewport.Columns;
            if (to <= from) continue;

            canvas.DrawRect(from * CellWidth, row * CellHeight, to * CellWidth, (row + 1) * CellHeight, _selection);
        }
    }

    private (int Foreground, int Background) Resolve
        (long style, TerminalColors colors, int themeForeground, int themeBackground)
    {
        var foregroundValue = TextStyle.DecodeForeColor(style);
        var backgroundValue = TextStyle.DecodeBackColor(style);
        var foreground = (foregroundValue & unchecked((int)0xff000000)) != 0
                             ? foregroundValue
                             : foregroundValue == TextStyle.ColorIndexForeground
                                 ? themeForeground
                                 : Ansi(foregroundValue, colors);
        var background = (backgroundValue & unchecked((int)0xff000000)) != 0
                             ? backgroundValue
                             : backgroundValue == TextStyle.ColorIndexBackground
                                 ? themeBackground
                                 : Ansi(backgroundValue, colors);
        var effect = TextStyle.DecodeEffect(style);
        if ((effect & TextStyle.Inverse) != 0) (foreground, background) = (background, foreground);

        return (foreground, background);
    }

    private int Ansi(int index, TerminalColors colors)
    {
        return _theme == TerminalTheme.Light && index is >= 0 and < 16 ? LightAnsi16[index] : colors[index];
    }

    private void EnsureRunCapacity(int needed)
    {
        if (needed <= _run.Length) return;

        var grown = new char[Math.Max(needed, _run.Length * 2)];
        Array.Copy(_run, grown, _run.Length);
        _run = grown;
    }
}
