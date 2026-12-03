#region

using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>
///     Row double for the highlighting overlay tests; cells are built by the real <see cref="TerminalRow" /> so wide
///     characters and continuation columns behave exactly like the emulator.
/// </summary>
internal sealed record TestHighlightRow
(
    long RowId,
    int Revision,
    TerminalRowZone Zone,
    int InputStartColumn,
    IReadOnlyList<string> Cells,
    IReadOnlyList<long> Styles
) : ITerminalHighlightRow;

internal static class HighlightTestRows
{
    private static long s_nextId;

    public static (string[] Cells, long[] Styles) Cells(string text, int columns, long? style = null)
    {
        var cellStyle = style ?? TextStyle.Normal;
        var row = new TerminalRow(columns, cellStyle);
        var column = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (column >= columns) break;

            row.SetChar(column, rune.Value, cellStyle);
            column += Math.Max(1, WcWidth.Width(rune.Value));
        }

        var cells = new string[columns];
        var styles = new long[columns];
        for (var i = 0; i < columns; i++)
        {
            cells[i] = row.GetCellText(i);
            styles[i] = row.GetStyle(i);
        }

        return (cells, styles);
    }

    public static TestHighlightRow Row
    (
        string text,
        int columns = 80,
        TerminalRowZone zone = TerminalRowZone.Unknown,
        int inputStart = -1,
        long? style = null
    )
    {
        var (cells, styles) = Cells(text, columns, style);
        return new TestHighlightRow(Interlocked.Increment(ref s_nextId), 1, zone, inputStart, cells, styles);
    }
}
