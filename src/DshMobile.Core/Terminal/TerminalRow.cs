using System.Text;

namespace DshMobile.Core.Terminal;

/// <summary>
/// One terminal row: a fixed number of columns, each holding the base code point plus any combining characters it
/// carries, and a 64-bit <see cref="TextStyle"/> value (ADR-0041 port of <c>terminal-emulator/.../TerminalRow.java</c>
/// @ 5b657c6).
/// </summary>
/// <remarks>
/// The port stores one entry per column (<c>string[]</c>) instead of upstream's packed <c>char[]</c> + <c>mSpaceUsed</c>:
/// the observable behaviour (wide characters occupy two columns, combining characters attach to the previous base
/// character, overwriting half of a wide character blanks the other half) is the same, while the C# side stays simple
/// enough to audit. Continuation columns of a wide character report <see cref="IsContinuation"/> and render nothing.
/// </remarks>
public sealed class TerminalRow
{
    /// <summary>Max combining characters kept per column (UAX15-D3 stream-safe limit is 30).</summary>
    public const int MaxCombiningCharacters = 30;

    private static long s_nextRowId;

    private readonly string[] _cells;
    private readonly long[] _styles;
    private readonly bool[] _continuation;
    private bool _lineWrap;

    public TerminalRow(int columns, long style)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(columns);
        Columns = columns;
        RowId = Interlocked.Increment(ref s_nextRowId);
        _cells = new string[columns];
        _styles = new long[columns];
        _continuation = new bool[columns];
        Clear(style);
    }

    public int Columns { get; }

    /// <summary>
    /// Process-unique identity of this row instance. Together with <see cref="Revision"/> it lets the highlighting
    /// overlay cache styles per row without holding the row alive (reflow builds new rows, which get a new id).
    /// </summary>
    public long RowId { get; }

    /// <summary>Incremented on every cell/style/wrap mutation; a cheap change token for the overlay cache.</summary>
    public int Revision { get; private set; }

    /// <summary>Semantic zone reported by OSC 133 (see <see cref="TerminalRowZone"/>). Metadata only.</summary>
    public TerminalRowZone Zone { get; private set; }

    /// <summary>
    /// First column that belongs to the user's input when <see cref="Zone"/> is <see cref="TerminalRowZone.Input"/>;
    /// columns before it are the prompt. <c>-1</c> for every other zone.
    /// </summary>
    public int InputStartColumn { get; private set; } = -1;

    /// <summary>True when text was written past the last column and the line continues on the next row.</summary>
    public bool LineWrap
    {
        get => _lineWrap;
        set
        {
            if (_lineWrap == value)
            {
                return;
            }

            _lineWrap = value;
            Revision++;
        }
    }

    public void Clear(long style)
    {
        Array.Fill(_cells, " ");
        Array.Fill(_styles, style);
        Array.Fill(_continuation, false);
        _lineWrap = false;
        Zone = TerminalRowZone.Unknown;
        InputStartColumn = -1;
        Revision++;
    }

    /// <summary>OSC 133;A: this row starts the shell prompt.</summary>
    public void MarkPrompt() => SetZone(TerminalRowZone.Prompt, -1);

    /// <summary>OSC 133;B: the shell prompt ends at <paramref name="inputStartColumn"/> and the user input begins.</summary>
    public void MarkInput(int inputStartColumn) =>
        SetZone(TerminalRowZone.Input, Math.Max(0, Math.Min(inputStartColumn, Columns - 1)));

    /// <summary>OSC 133;C: this row belongs to command output.</summary>
    public void MarkOutput() => SetZone(TerminalRowZone.Output, -1);

    /// <summary>Copies the semantic metadata of another row (used when a resize rebuilds the screen).</summary>
    public void SetZone(TerminalRowZone zone, int inputStartColumn)
    {
        Zone = zone;
        InputStartColumn = zone == TerminalRowZone.Input
            ? Math.Max(0, Math.Min(inputStartColumn, Columns - 1))
            : -1;
        Revision++;
    }

    public long GetStyle(int column) => _styles[column];

    public string GetCellText(int column) => _cells[column];

    public bool IsContinuation(int column) => _continuation[column];

    /// <summary>Places one code point in a column, resolving wide-character and combining-character edges.</summary>
    public void SetChar(int column, int codePoint, long style)
    {
        if (column < 0 || column >= Columns)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "column out of range");
        }

        Revision++;
        var width = WcWidth.Width(codePoint);
        var glyph = char.ConvertFromUtf32(codePoint);

        // Overwriting the second half of a wide character blanks the character itself.
        if (_continuation[column])
        {
            ClearAt(column - 1, style);
        }

        if (width <= 0)
        {
            // Combining character: append to the base character in this (or the previous) column.
            var target = column;
            if (target > 0 && _continuation[target])
            {
                target--;
            }

            var existing = _cells[target];
            if (_continuation[target] || existing.Length == 0)
            {
                _cells[target] = " ";
            }

            if (CountCombining(_cells[target]) < MaxCombiningCharacters)
            {
                _cells[target] += glyph;
            }

            _styles[target] = style;
            return;
        }

        if (width == 2)
        {
            if (column == Columns - 1)
            {
                // Upstream throws here; a terminal should degrade instead of killing the session.
                ClearAt(column, style);
                return;
            }

            if (_continuation[column + 1])
            {
                ClearAt(column + 1, style);
            }
            else if (_cells[column + 1] != " " && !_continuation[column + 1])
            {
                ClearAt(column + 1, style);
            }
        }

        ClearAt(column, style);
        if (column + 1 < Columns && _continuation[column + 1])
        {
            // The wide character that started here no longer spans two columns.
            ClearAt(column + 1, style);
        }

        _cells[column] = glyph;
        _styles[column] = style;
        if (width == 2)
        {
            _cells[column + 1] = string.Empty;
            _styles[column + 1] = style;
            _continuation[column + 1] = true;
        }
    }

    private void ClearAt(int column, long style)
    {
        if (column < 0 || column >= Columns)
        {
            return;
        }

        _cells[column] = " ";
        _styles[column] = style;
        _continuation[column] = false;
    }

    private static int CountCombining(string cell) => cell.Length <= 1 ? 0 : cell.Length - 1;

    /// <summary>Copies columns <paramref name="sourceX1"/>..<paramref name="sourceX2"/> (exclusive) into <paramref name="destinationX"/>.</summary>
    public void CopyInterval(TerminalRow line, int sourceX1, int sourceX2, int destinationX)
    {
        ArgumentNullException.ThrowIfNull(line);
        var destination = destinationX;
        for (var x = sourceX1; x < sourceX2 && x < line.Columns; x++)
        {
            if (line.IsContinuation(x))
            {
                continue;
            }

            var cell = line.GetCellText(x);
            var codePoint = char.ConvertToUtf32(cell, 0);
            var width = WcWidth.Width(codePoint);
            SetChar(destination, codePoint, line.GetStyle(x));
            for (var i = 1; i < cell.Length;)
            {
                var cp = char.ConvertToUtf32(cell, i);
                i += char.IsSurrogatePair(cell, i) ? 2 : 1;
                SetChar(destination, cp, line.GetStyle(x));
            }

            destination += Math.Max(1, width);
        }
    }

    /// <summary>Plain text of the row (continuation columns contribute nothing, empty cells are spaces).</summary>
    public string GetText()
    {
        var builder = new StringBuilder(Columns);
        for (var x = 0; x < Columns; x++)
        {
            if (_continuation[x])
            {
                continue;
            }

            builder.Append(_cells[x].Length == 0 ? " " : _cells[x]);
        }

        return builder.ToString();
    }
}
