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
}
