namespace DshMobile.Application.Terminal;

/// <summary>One row of a viewport snapshot (text plus per-cell style bits, ADR-0041 PR-TERM-3).</summary>
public sealed record TerminalViewportRow(string Text, IReadOnlyList<long> Styles, bool Wrapped);

/// <summary>A consistent snapshot of the visible screen, copied under the session lock so the renderer never sees a
/// half-applied chunk.</summary>
public sealed record TerminalViewport(int Columns, int Rows, IReadOnlyList<TerminalViewportRow> Lines);
