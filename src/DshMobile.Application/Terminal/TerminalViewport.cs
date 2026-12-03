#region

using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;

#endregion

namespace DshMobile.Application.Terminal;

/// <summary>
///     One row of a viewport snapshot: text, per-cell strings (wide chars and combining marks included), per-cell style
///     bits
///     and the OSC 133 semantic zone the highlighting overlay needs (ADR-0041 PR-TERM-3/4, ADR-0046).
/// </summary>
public sealed record TerminalViewportRow
(
    string Text,
    IReadOnlyList<string> Cells,
    IReadOnlyList<long> Styles,
    bool Wrapped,
    TerminalRowZone Zone = TerminalRowZone.Unknown,
    int InputStartColumn = -1,
    long RowId = 0,
    int Revision = 0
) : ITerminalHighlightRow;

/// <summary>
///     A consistent snapshot of the visible screen, copied under the session lock so the renderer never sees a
///     half-applied
///     chunk. <paramref name="AlternateScreen" /> lets the highlighter skip full-screen TUI programs entirely.
/// </summary>
public sealed record TerminalViewport
    (int Columns, int Rows, IReadOnlyList<TerminalViewportRow> Lines, bool AlternateScreen = false);
