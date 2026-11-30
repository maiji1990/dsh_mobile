using Android.Content;
using Android.Graphics;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;

namespace DshMobile.App.Terminal;

/// <summary>
/// Draws a <see cref="TerminalViewport"/> on a Canvas (ADR-0041 PR-TERM-4 / N-TERM4-03): fixed-cell metrics, palette
/// colours, style runs per row, inverse/dim/underline/strikethrough, selection and the cursor block. Text is drawn with
/// <c>Canvas.DrawTextRun(char[])</c> over a reusable buffer — no per-character strings per frame.
/// </summary>
public sealed class TerminalRenderer : IDisposable
{
    private readonly Paint _text = new(PaintFlags.AntiAlias);
    private readonly Paint _fill = new();
    private readonly Paint _selection = new();
    private readonly Paint _cursor = new();
    private char[] _run = new char[256];

    public TerminalRenderer(Context context, float textSizeSp)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scaled = textSizeSp * context.Resources!.DisplayMetrics!.ScaledDensity;
        _text.TextSize = scaled;
        _text.SetTypeface(Typeface.Monospace);
        _text.Color = Color.White;
        _fill.SetStyle(Paint.Style.Fill);
        _selection.SetStyle(Paint.Style.Fill);
        _selection.Color = Color.Argb(90, 0x66, 0xCC, 0xFF);
        _cursor.SetStyle(Paint.Style.Fill);

        var metrics = _text.GetFontMetrics()!;
        CellHeight = Math.Max(1, (int)Math.Ceiling(metrics.Descent - metrics.Ascent + metrics.Leading));
        CellWidth = Math.Max(1, (int)Math.Ceiling(_text.MeasureText("M")));
        TextSize = scaled;
    }

    public float TextSize { get; }

    public int CellWidth { get; }

    public int CellHeight { get; }

    public int Columns { get; private set; } = 80;

    public int Rows { get; private set; } = 24;

    /// <summary>Recomputes the grid for a view size; returns the new (columns, rows).</summary>
    public (int Columns, int Rows) Measure(int widthPx, int heightPx)
    {
        Columns = Math.Max(1, widthPx / CellWidth);
        Rows = Math.Max(1, heightPx / CellHeight);
        return (Columns, Rows);
    }

    /// <param name="selection">Selection in viewport coordinates, or null.</param>
    public void Draw(
        Canvas canvas,
        TerminalViewport viewport,
        TerminalColors colors,
        (int Column, int Row)? selectionStart,
        (int Column, int Row)? selectionEnd,
        int cursorColumn,
        int cursorRow,
        bool showCursor)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(colors);

        var defaultBackground = colors[TextStyle.ColorIndexBackground];
        canvas.DrawColor(new Color(defaultBackground));
        var baselineOffset = -_text.GetFontMetrics()!.Ascent;

        for (var row = 0; row < viewport.Rows && row < Rows; row++)
        {
            var line = viewport.Lines[row];
            var y = row * CellHeight;
            DrawBackgrounds(canvas, line, colors, y);
            DrawText(canvas, line, colors, y + baselineOffset);
        }

        DrawSelection(canvas, viewport, selectionStart, selectionEnd);

        if (showCursor && cursorRow >= 0 && cursorRow < Rows && cursorColumn >= 0 && cursorColumn < viewport.Columns)
        {
            _cursor.Color = new Color(colors[TextStyle.ColorIndexCursor]);
            canvas.DrawRect(cursorColumn * CellWidth, cursorRow * CellHeight, (cursorColumn + 1) * CellWidth, (cursorRow + 1) * CellHeight, _cursor);
        }
    }

    public void Dispose()
    {
        _text.Dispose();
        _fill.Dispose();
        _selection.Dispose();
        _cursor.Dispose();
    }

    private void DrawBackgrounds(Canvas canvas, TerminalViewportRow line, TerminalColors colors, int y)
    {
        var column = 0;
        while (column < line.Styles.Count)
        {
            var background = Resolve(line.Styles[column], colors).Background;
            var runEnd = column + 1;
            while (runEnd < line.Styles.Count && Resolve(line.Styles[runEnd], colors).Background == background)
            {
                runEnd++;
            }

            if (background != colors[TextStyle.ColorIndexBackground])
            {
                _fill.Color = new Color(background);
                canvas.DrawRect(column * CellWidth, y, runEnd * CellWidth, y + CellHeight, _fill);
            }

            column = runEnd;
        }
    }

    private void DrawText(Canvas canvas, TerminalViewportRow line, TerminalColors colors, float baseline)
    {
        var runLength = 0;
        var runStartColumn = 0;
        long runStyle = -1;
        for (var column = 0; column < line.Cells.Count; column++)
        {
            var cell = line.Cells[column];
            if (cell.Length == 0)
            {
                continue; // continuation half of a wide character
            }

            // Continuation columns carry an empty cell; skip them without emitting a space.
            var style = line.Styles[column];
            var isWide = cell.Length > 0 && WcWidth.Width(char.ConvertToUtf32(cell, 0)) == 2;
            if (runLength > 0 && style != runStyle)
            {
                FlushRun(canvas, baseline, runStartColumn, runStyle, colors, runLength);
                runLength = 0;
            }

            if (runLength == 0)
            {
                runStyle = style;
                runStartColumn = column;
            }

            EnsureRunCapacity(runLength + cell.Length);
            cell.CopyTo(0, _run, runLength, cell.Length);
            runLength += cell.Length;

            if (isWide)
            {
                column++; // the continuation column contributes nothing
            }
        }

        if (runLength > 0)
        {
            FlushRun(canvas, baseline, runStartColumn, runStyle, colors, runLength);
        }
    }

    private void FlushRun(Canvas canvas, float baseline, int startColumn, long style, TerminalColors colors, int runLength)
    {
        var (foreground, _) = Resolve(style, colors);
        var effect = TextStyle.DecodeEffect(style);
        _text.Color = new Color((effect & TextStyle.Invisible) != 0 ? colors[TextStyle.ColorIndexBackground] : foreground);
        _text.FakeBoldText = (effect & TextStyle.Bold) != 0;
        _text.UnderlineText = (effect & TextStyle.Underline) != 0;
        _text.StrikeThruText = (effect & TextStyle.Strikethrough) != 0;
        _text.TextSkewX = (effect & TextStyle.Italic) != 0 ? -0.25f : 0f;
        canvas.DrawTextRun(_run, 0, runLength, 0, runLength, startColumn * CellWidth, baseline, false, _text);
    }

    private void DrawSelection(Canvas canvas, TerminalViewport viewport, (int Column, int Row)? start, (int Column, int Row)? end)
    {
        if (start is not { } a || end is not { } b)
        {
            return;
        }

        var (first, last) = a.Row <= b.Row ? (a, b) : (b, a);
        for (var row = Math.Max(0, first.Row); row <= Math.Min(last.Row, viewport.Rows - 1); row++)
        {
            var from = row == first.Row ? Math.Clamp(first.Column, 0, viewport.Columns - 1) : 0;
            var to = row == last.Row ? Math.Clamp(last.Column, 0, viewport.Columns - 1) + 1 : viewport.Columns;
            if (to <= from)
            {
                continue;
            }

            canvas.DrawRect(from * CellWidth, row * CellHeight, to * CellWidth, (row + 1) * CellHeight, _selection);
        }
    }

    private static (int Foreground, int Background) Resolve(long style, TerminalColors colors)
    {
        var foregroundValue = TextStyle.DecodeForeColor(style);
        var backgroundValue = TextStyle.DecodeBackColor(style);
        var foreground = (foregroundValue & unchecked((int)0xff000000)) != 0 ? foregroundValue : colors[foregroundValue];
        var background = (backgroundValue & unchecked((int)0xff000000)) != 0 ? backgroundValue : colors[backgroundValue];
        var effect = TextStyle.DecodeEffect(style);
        if ((effect & TextStyle.Inverse) != 0)
        {
            (foreground, background) = (background, foreground);
        }

        return (foreground, background);
    }

    private void EnsureRunCapacity(int needed)
    {
        if (needed <= _run.Length)
        {
            return;
        }

        var grown = new char[Math.Max(needed, _run.Length * 2)];
        Array.Copy(_run, grown, _run.Length);
        _run = grown;
    }
}
