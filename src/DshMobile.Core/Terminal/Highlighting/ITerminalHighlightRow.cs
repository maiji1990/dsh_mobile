namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
///     One screen row as the highlighting overlay sees it: the raw cells and styles copied by the viewport snapshot plus
///     the
///     OSC 133 metadata. Implemented by the Application viewport row so the overlay never copies or owns screen state.
/// </summary>
public interface ITerminalHighlightRow
{
    /// <summary>Process-unique row identity (see <see cref="TerminalRow.RowId" />); part of the overlay cache key.</summary>
    long RowId { get; }

    /// <summary>Change token of the row contents and styles; part of the overlay cache key.</summary>
    int Revision { get; }

    /// <summary>Semantic zone reported by OSC 133.</summary>
    TerminalRowZone Zone { get; }

    /// <summary>First input column for <see cref="TerminalRowZone.Input" /> rows, otherwise <c>-1</c>.</summary>
    int InputStartColumn { get; }

    /// <summary>Per-cell glyphs (wide characters occupy their lead column, continuation columns are empty strings).</summary>
    IReadOnlyList<string> Cells { get; }

    /// <summary>Per-cell 64-bit <see cref="TextStyle" /> values, exactly as the emulator stored them.</summary>
    IReadOnlyList<long> Styles { get; }
}
