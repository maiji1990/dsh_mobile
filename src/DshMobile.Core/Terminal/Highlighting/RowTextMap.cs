using System.Text;

namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
/// Linearises a row's cells into scannable text while keeping an exact <c>char index → terminal column</c> map.
/// Wide characters (one cell, two columns) and combining marks (several chars, one cell) would otherwise shift every
/// painted run, which is why the overlay never indexes a match straight into the style array.
/// </summary>
public readonly struct RowTextMap
{
    private readonly int[] _charToColumn;

    private RowTextMap(string text, int[] charToColumn)
    {
        Text = text;
        _charToColumn = charToColumn;
    }

    /// <summary>Row text from the requested start column; continuation columns contribute nothing.</summary>
    public string Text { get; }

    /// <summary>Terminal column that holds the character at <paramref name="charIndex"/>.</summary>
    public int ColumnOf(int charIndex) => _charToColumn[charIndex];

    /// <summary>
    /// Column that owns the last character of a match: a wide glyph also owns its continuation column, so a run ends on
    /// the second half instead of leaving a one-column gap.
    /// </summary>
    public int EndColumnOf(int charIndex, IReadOnlyList<string> cells)
    {
        var column = _charToColumn[charIndex];
        while (column + 1 < cells.Count && cells[column + 1].Length == 0)
        {
            column++;
        }

        return column;
    }

    public static RowTextMap Build(IReadOnlyList<string> cells, int startColumn = 0)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var start = Math.Max(0, startColumn);
        var builder = new StringBuilder(Math.Max(0, cells.Count - start));
        var map = new List<int>(Math.Max(0, cells.Count - start));
        for (var column = start; column < cells.Count; column++)
        {
            var cell = cells[column];
            if (cell.Length == 0)
            {
                continue; // continuation half of a wide character
            }

            builder.Append(cell);
            for (var i = 0; i < cell.Length; i++)
            {
                map.Add(column);
            }
        }

        return new RowTextMap(builder.ToString(), map.ToArray());
    }
}
