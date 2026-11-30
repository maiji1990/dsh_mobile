namespace DshMobile.Core.Terminal;

/// <summary>
/// The screen plus its scrollback (ADR-0041 port of <c>terminal-emulator/.../TerminalBuffer.java</c> @ 5b657c6).
/// External rows are screen-relative: 0 is the top visible row, negative values address scrollback.
/// </summary>
public sealed class TerminalBuffer
{
    private readonly List<TerminalRow> _lines = new();

    public TerminalBuffer(int columns, int totalRows, int screenRows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(screenRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(totalRows, screenRows);

        Columns = columns;
        TotalRows = totalRows;
        ScreenRows = screenRows;
        for (var i = 0; i < screenRows; i++)
        {
            _lines.Add(new TerminalRow(columns, TextStyle.Normal));
        }
    }

    public int Columns { get; private set; }

    public int ScreenRows { get; private set; }

    public int TotalRows { get; private set; }

    /// <summary>Rows scrolled out of the screen but still retained (bounded by <see cref="TotalRows"/>).</summary>
    public int ActiveTranscriptRows => Math.Max(0, _lines.Count - ScreenRows);

    /// <summary>Reallocates rows when a resize needs a new column count.</summary>
    public void Rebuild(int columns, int totalRows, int screenRows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(screenRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(totalRows, screenRows);

        var kept = _lines.ToArray();
        _lines.Clear();
        Columns = columns;
        TotalRows = totalRows;
        ScreenRows = screenRows;
        foreach (var row in kept)
        {
            var replacement = new TerminalRow(columns, TextStyle.Normal);
            var width = Math.Min(columns, row.Columns);
            for (var x = 0; x < width; x++)
            {
                if (!row.IsContinuation(x))
                {
                    replacement.SetChar(x, char.ConvertToUtf32(row.GetCellText(x), 0), row.GetStyle(x));
                }
            }

            replacement.LineWrap = row.LineWrap;
            _lines.Add(replacement);
        }

        while (_lines.Count < screenRows)
        {
            _lines.Add(new TerminalRow(columns, TextStyle.Normal));
        }

        while (_lines.Count > totalRows)
        {
            _lines.RemoveAt(0);
        }
    }

    /// <summary>Row at an external index (0 = top of screen, negative = scrollback); null when out of range.</summary>
    public TerminalRow? GetLine(int externalRow)
    {
        var index = (_lines.Count - ScreenRows) + externalRow;
        return index >= 0 && index < _lines.Count ? _lines[index] : null;
    }

    /// <summary>Absolute (transcript) index of an external row, or -1.</summary>
    public int ExternalToInternalRow(int externalRow)
    {
        var index = (_lines.Count - ScreenRows) + externalRow;
        return index >= 0 && index < _lines.Count ? index : -1;
    }

    public void SetChar(int column, int externalRow, int codePoint, long style) =>
        GetLine(externalRow)?.SetChar(column, codePoint, style);

    public long GetStyleAt(int externalRow, int column) => GetLine(externalRow)?.GetStyle(column) ?? TextStyle.Normal;

    /// <summary>Inserts a blank line at <paramref name="topMargin"/> scrolling the region down one row.</summary>
    public void ScrollDownOneLine(int topMargin, int bottomMargin, long style)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(topMargin);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bottomMargin, ScreenRows - 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(topMargin, bottomMargin);

        var insertAt = (_lines.Count - ScreenRows) + topMargin;
        _lines.Insert(insertAt, new TerminalRow(Columns, style));
        _lines.RemoveAt((_lines.Count - ScreenRows) + bottomMargin);
        Trim();
    }

    /// <summary>Deletes the line at <paramref name="topMargin"/> pulling the region up; a blank line appears at the bottom.</summary>
    public void ScrollUpOneLine(int topMargin, int bottomMargin, long style)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(topMargin);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bottomMargin, ScreenRows - 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(topMargin, bottomMargin);

        if (topMargin == 0 && bottomMargin == ScreenRows - 1)
        {
            // Full-screen scroll up: the top line falls into the transcript instead of being discarded.
            _lines.Add(new TerminalRow(Columns, style));
            Trim();
            return;
        }

        var removeAt = (_lines.Count - ScreenRows) + topMargin;
        _lines.RemoveAt(removeAt);
        _lines.Insert((_lines.Count - ScreenRows) + bottomMargin, new TerminalRow(Columns, style));
    }

    private void Trim()
    {
        while (_lines.Count > TotalRows)
        {
            _lines.RemoveAt(0);
        }
    }

    /// <summary>Copies a rectangle of cells, correctly handling overlapping source and destination.</summary>
    public void BlockCopy(int sx, int sy, int width, int height, int dx, int dy)
    {
        if (sx == dx && sy == dy)
        {
            return;
        }

        var snapshot = new string?[height, width];
        var styles = new long[height, width];
        for (var y = 0; y < height; y++)
        {
            var line = GetLine(sy + y);
            for (var x = 0; x < width; x++)
            {
                snapshot[y, x] = line?.GetCellText(sx + x);
                styles[y, x] = line?.GetStyle(sx + x) ?? TextStyle.Normal;
            }
        }

        for (var y = 0; y < height; y++)
        {
            var line = GetLine(dy + y);
            if (line is null)
            {
                continue;
            }

            for (var x = 0; x < width; x++)
            {
                var cell = snapshot[y, x];
                if (cell is null)
                {
                    continue;
                }

                line.SetChar(dx + x, cell.Length == 0 ? ' ' : char.ConvertToUtf32(cell, 0), styles[y, x]);
            }
        }
    }

    /// <summary>Fills a rectangle with a code point and style.</summary>
    public void BlockSet(int sx, int sy, int width, int height, int codePoint, long style)
    {
        for (var y = 0; y < height; y++)
        {
            var line = GetLine(sy + y);
            if (line is null)
            {
                continue;
            }

            for (var x = 0; x < width; x++)
            {
                line.SetChar(sx + x, codePoint, style);
            }
        }
    }

    /// <summary>Transcript of the whole buffer, one line per row, trailing blanks trimmed.</summary>
    public string GetTranscriptText()
    {
        var builder = new System.Text.StringBuilder();
        foreach (var line in _lines)
        {
            builder.Append(line.GetText().TrimEnd());
            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Reflows the transcript into a new geometry, joining auto-wrapped rows back into logical lines and re-wrapping
    /// them at <paramref name="newColumns"/> (ADR-0041 task N-TERM1-05). The cursor is carried by character offset and
    /// clamped into the new screen; scrollback beyond <paramref name="newTotalRows"/> is dropped from the front.
    /// </summary>
    public void Reflow(int newColumns, int newRows, int newTotalRows, ref int cursorX, ref int cursorY, long style)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(newTotalRows, newRows);

        // 1. Capture the old content as logical lines (auto-wrapped rows join their successor).
        var groups = new List<string>();
        var current = new System.Text.StringBuilder();
        var cursorGroup = -1;
        var cursorCharsInGroup = -1;
        var screenStart = _lines.Count - ScreenRows;
        for (var internalRow = 0; internalRow < _lines.Count; internalRow++)
        {
            var row = _lines[internalRow];
            var externalRow = internalRow - screenStart;
            var rowStart = current.Length;
            var beforeCursor = 0;
            var atCursorRow = externalRow == cursorY;
            for (var x = 0; x < Columns; x++)
            {
                if (row.IsContinuation(x))
                {
                    continue;
                }

                var cell = row.GetCellText(x);
                if (cell.Length == 0)
                {
                    cell = " ";
                }

                if (atCursorRow && x < cursorX)
                {
                    beforeCursor += cell.Length;
                }

                current.Append(cell);
            }

            if (atCursorRow)
            {
                // Previous rows of the same logical line (wrapped rows already appended to `current`) come first.
                cursorGroup = groups.Count;
                cursorCharsInGroup = rowStart + beforeCursor;
            }

            if (!row.LineWrap)
            {
                // Trailing blanks on a non-wrapped row are padding, not content.
                groups.Add(current.ToString().TrimEnd());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            groups.Add(current.ToString().TrimEnd());
        }

        // Blank rows at the bottom of the screen are padding: keep only those the cursor needs.
        while (groups.Count > 0 && groups[^1].Length == 0 && groups.Count - 1 > cursorGroup)
        {
            groups.RemoveAt(groups.Count - 1);
        }

        if (cursorGroup < 0 && groups.Count > 0)
        {
            cursorGroup = groups.Count - 1;
            cursorCharsInGroup = groups[^1].Length;
        }

        // 2. Re-wrap every logical line at the new width.
        var rebuilt = new List<TerminalRow>();
        var newCursorRow = -1;
        var newCursorColumn = 0;
        for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var text = groups[groupIndex];
            if (text.Length == 0)
            {
                rebuilt.Add(new TerminalRow(newColumns, style));
                if (groupIndex == cursorGroup && newCursorRow < 0)
                {
                    newCursorRow = rebuilt.Count - 1;
                }

                continue;
            }

            var row = new TerminalRow(newColumns, style);
            rebuilt.Add(row);
            var column = 0;
            var isCursorGroup = groupIndex == cursorGroup;
            var charsSeen = 0;
            for (var i = 0; i < text.Length;)
            {
                var length = char.IsSurrogatePair(text, i) ? 2 : 1;
                var codePoint = char.ConvertToUtf32(text, i);
                var width = Math.Max(1, WcWidth.Width(codePoint));
                if (column + width > newColumns)
                {
                    row.LineWrap = true;
                    row = new TerminalRow(newColumns, style);
                    rebuilt.Add(row);
                    column = 0;
                }

                if (isCursorGroup && newCursorRow < 0 && charsSeen >= cursorCharsInGroup)
                {
                    newCursorRow = rebuilt.Count - 1;
                    newCursorColumn = column;
                }

                row.SetChar(column, codePoint, style);
                i += length;
                column += width;
                charsSeen += length;
                while (i < text.Length && WcWidth.Width(char.ConvertToUtf32(text, i)) <= 0)
                {
                    var combiningLength = char.IsSurrogatePair(text, i) ? 2 : 1;
                    row.SetChar(Math.Max(0, column - width), char.ConvertToUtf32(text, i), style);
                    i += combiningLength;
                    charsSeen += combiningLength;
                }
            }

            if (isCursorGroup && newCursorRow < 0)
            {
                newCursorRow = rebuilt.Count - 1;
                newCursorColumn = Math.Min(column, newColumns - 1);
            }
        }

        // Shrinking rows leaves blank space below the content, not above it (blank rows at the top would read as
        // scrollback that the user never saw).
        while (rebuilt.Count < newRows)
        {
            rebuilt.Add(new TerminalRow(newColumns, style));
        }

        while (rebuilt.Count > newTotalRows)
        {
            rebuilt.RemoveAt(0);
            if (newCursorRow > 0)
            {
                newCursorRow--;
            }
        }

        _lines.Clear();
        _lines.AddRange(rebuilt);
        Columns = newColumns;
        ScreenRows = newRows;
        TotalRows = newTotalRows;

        var externalCursorRow = newCursorRow - (_lines.Count - ScreenRows);
        cursorY = Math.Clamp(externalCursorRow, 0, newRows - 1);
        cursorX = Math.Clamp(newCursorColumn, 0, newColumns - 1);
    }

    /// <summary>
    /// Text between two screen-relative positions (0 = top visible row, negative = scrollback), ported from upstream
    /// <c>getSelectedText</c>: wrapped rows keep their trailing spaces, other rows are trimmed, and wide characters are
    /// copied once (their continuation column contributes nothing).
    /// </summary>
    public string GetSelectedText(int selX1, int selY1, int selX2, int selY2, bool joinBackLines = true, bool joinFullLines = false)
    {
        selY1 = Math.Max(selY1, -ActiveTranscriptRows);
        selY2 = Math.Min(selY2, ScreenRows - 1);

        var builder = new System.Text.StringBuilder();
        for (var row = selY1; row <= selY2; row++)
        {
            var x1 = row == selY1 ? selX1 : 0;
            var x2 = row == selY2 ? Math.Min(selX2 + 1, Columns) : Columns;
            var line = GetLine(row);
            if (line is null || x2 <= x1)
            {
                continue;
            }

            var rowText = new System.Text.StringBuilder();
            var lastPrinting = -1;
            for (var x = x1; x < x2; x++)
            {
                if (line.IsContinuation(x))
                {
                    continue;
                }

                var cell = line.GetCellText(x);
                if (cell.Length == 0)
                {
                    cell = " ";
                }

                rowText.Append(cell);
                if (!string.IsNullOrWhiteSpace(cell))
                {
                    lastPrinting = rowText.Length;
                }
            }

            var lineWrap = line.LineWrap;
            if (!(lineWrap && x2 == Columns))
            {
                // Trailing blanks belong to the padded row, not to the selection.
                if (lastPrinting < 0)
                {
                    rowText.Clear();
                }
                else
                {
                    rowText.Length = lastPrinting;
                }
            }

            if (rowText.Length > 0)
            {
                builder.Append(rowText);
            }

            var lineFillsWidth = lastPrinting == rowText.Length && rowText.Length > 0;
            if ((!joinBackLines || !lineWrap)
                && (!joinFullLines || !lineFillsWidth)
                && row < selY2 && row < ScreenRows - 1)
            {
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    /// <summary>The whitespace-delimited word under a cell, joining wrapped rows first (upstream <c>getWordAtLocation</c>).</summary>
    public string GetWordAtLocation(int x, int y)
    {
        var y1 = y;
        var y2 = y;
        while (y1 > -ActiveTranscriptRows && !GetSelectedText(0, y1 - 1, Columns, y, true, true).Contains('\n'))
        {
            y1--;
        }

        while (y2 < ScreenRows - 1 && !GetSelectedText(0, y, Columns, y2 + 1, true, true).Contains('\n'))
        {
            y2++;
        }

        var text = GetSelectedText(0, y1, Columns, y2, true, true);
        var offset = ((y - y1) * Columns) + x;
        if (offset >= text.Length)
        {
            return string.Empty;
        }

        var start = text.LastIndexOf(' ', Math.Min(offset, text.Length - 1));
        var end = text.IndexOf(' ', offset);
        if (end < 0)
        {
            end = text.Length;
        }

        if (start == end || start + 1 >= end)
        {
            return string.Empty;
        }

        return text[(start + 1)..end];
    }
}
