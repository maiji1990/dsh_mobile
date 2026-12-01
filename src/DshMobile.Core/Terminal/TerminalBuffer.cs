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

            replacement.SetZone(row.Zone, row.InputStartColumn);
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
    /// Reflows the transcript into a new geometry, joining auto-wrapped rows into logical lines and re-wrapping them at
    /// <paramref name="newColumns"/>. Per-cell colours and effects are carried across the re-wrap (a resize must not
    /// repaint the whole scrollback in the current style). The cursor keeps its cell offset; scrollback beyond
    /// <paramref name="newTotalRows"/> is dropped from the front.
    /// </summary>
    public void Reflow(int newColumns, int newRows, int newTotalRows, ref int cursorX, ref int cursorY, long style)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(newTotalRows, newRows);

        // 1. Capture logical lines as style-carrying cells (auto-wrapped rows join their successor).
        var groups = new List<List<(string Text, long Style)>>();
        var groupZones = new List<TerminalRowZone>();
        var groupInputStarts = new List<int>();
        var currentCells = new List<(string Text, long Style)>();
        var currentZone = TerminalRowZone.Unknown;
        var currentInputStart = -1;
        var cursorGroup = -1;
        var cursorCellIndex = -1;
        var screenStart = _lines.Count - ScreenRows;
        for (var internalRow = 0; internalRow < _lines.Count; internalRow++)
        {
            var row = _lines[internalRow];
            var externalRow = internalRow - screenStart;
            var atCursorRow = externalRow == cursorY;
            var rowStartCells = currentCells.Count;
            var beforeCursor = 0;
            if (rowStartCells == 0)
            {
                // First row of a logical line: its zone labels the whole group until an input marker appears.
                currentZone = row.Zone;
                currentInputStart = -1;
            }

            for (var x = 0; x < Columns; x++)
            {
                if (row.IsContinuation(x))
                {
                    continue;
                }

                if (currentInputStart < 0 && row.Zone == TerminalRowZone.Input && x >= row.InputStartColumn)
                {
                    currentInputStart = currentCells.Count;
                }

                var cell = row.GetCellText(x);
                if (cell.Length == 0)
                {
                    cell = " ";
                }

                if (atCursorRow && x < cursorX)
                {
                    beforeCursor++;
                }

                currentCells.Add((cell, row.GetStyle(x)));
            }

            if (atCursorRow)
            {
                cursorGroup = groups.Count;
                cursorCellIndex = rowStartCells + beforeCursor;
            }

            if (!row.LineWrap)
            {
                // Trailing blanks on a non-wrapped row are padding, not content.
                while (currentCells.Count > 0 && currentCells[^1].Text == " ")
                {
                    currentCells.RemoveAt(currentCells.Count - 1);
                }

                groups.Add(currentCells);
                groupZones.Add(currentZone);
                groupInputStarts.Add(currentInputStart);
                currentCells = [];
                currentZone = TerminalRowZone.Unknown;
                currentInputStart = -1;
            }
        }

        if (currentCells.Count > 0)
        {
            groups.Add(currentCells);
            groupZones.Add(currentZone);
            groupInputStarts.Add(currentInputStart);
        }

        while (groups.Count > 0 && groups[^1].Count == 0 && groups.Count - 1 > cursorGroup)
        {
            groups.RemoveAt(groups.Count - 1);
            groupZones.RemoveAt(groupZones.Count - 1);
            groupInputStarts.RemoveAt(groupInputStarts.Count - 1);
        }

        if (cursorGroup < 0 && groups.Count > 0)
        {
            cursorGroup = groups.Count - 1;
            cursorCellIndex = Math.Max(0, groups[^1].Count - 1);
        }

        // 2. Re-wrap every logical line at the new width, keeping each cell's style.
        var rebuilt = new List<TerminalRow>();
        var newCursorRow = -1;
        var newCursorColumn = 0;
        for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var cells = groups[groupIndex];
            var groupZone = groupZones[groupIndex];
            var inputStartCell = groupInputStarts[groupIndex];
            var row = new TerminalRow(newColumns, style);
            rebuilt.Add(row);
            MarkReflowedRow(row, groupZone, inputStartCell, placed: 0);
            var isCursorGroup = groupIndex == cursorGroup;
            if (cells.Count == 0)
            {
                if (isCursorGroup && newCursorRow < 0)
                {
                    newCursorRow = rebuilt.Count - 1;
                    newCursorColumn = 0;
                }

                continue;
            }

            var column = 0;
            var placed = 0;
            foreach (var (cellText, cellStyle) in cells)
            {
                var width = CellWidth(cellText);
                if (column + width > newColumns && column > 0)
                {
                    row.LineWrap = true;
                    row = new TerminalRow(newColumns, style);
                    rebuilt.Add(row);
                    MarkReflowedRow(row, groupZone, inputStartCell, placed);
                    column = 0;
                }

                if (inputStartCell >= 0 && placed == inputStartCell)
                {
                    row.MarkInput(column);
                }

                if (isCursorGroup && newCursorRow < 0 && placed == cursorCellIndex)
                {
                    newCursorRow = rebuilt.Count - 1;
                    newCursorColumn = column;
                }

                PlaceCell(row, column, cellText, cellStyle);
                column += width;
                placed++;
            }

            if (isCursorGroup && newCursorRow < 0)
            {
                newCursorRow = rebuilt.Count - 1;
                newCursorColumn = Math.Min(column, newColumns - 1);
            }
        }

        // Shrinking rows leaves blank space below the content, not above it.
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

    private static int CellWidth(string text) => Math.Max(1, WcWidth.Width(char.ConvertToUtf32(text, 0)));

    /// <summary>
    /// Re-applies OSC 133 metadata to a row produced by <see cref="Reflow"/>: cells before the input marker stay a
    /// prompt, the marker cell and everything after it are user input. Rows without an input marker keep the zone of
    /// the logical line they came from.
    /// </summary>
    private static void MarkReflowedRow(TerminalRow row, TerminalRowZone zone, int inputStartCell, int placed)
    {
        if (inputStartCell >= 0)
        {
            if (placed < inputStartCell)
            {
                row.MarkPrompt();
            }
            else
            {
                row.MarkInput(0);
            }

            return;
        }

        if (zone != TerminalRowZone.Unknown)
        {
            row.SetZone(zone, -1);
        }
    }

    /// <summary>Writes a captured cell (base + combining marks) at an exact column, preserving its style.</summary>
    private static void PlaceCell(TerminalRow row, int column, string text, long cellStyle)
    {
        for (var i = 0; i < text.Length;)
        {
            var length = char.IsSurrogatePair(text, i) ? 2 : 1;
            row.SetChar(column, char.ConvertToUtf32(text, i), cellStyle);
            i += length;
        }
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
