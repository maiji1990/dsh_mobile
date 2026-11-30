namespace DshMobile.Application.Terminal;

/// <summary>One row of a viewport snapshot: text, per-cell strings (wide chars and combining marks included) and
/// per-cell style bits (ADR-0041 PR-TERM-3/4).</summary>
public sealed record TerminalViewportRow(string Text, IReadOnlyList<string> Cells, IReadOnlyList<long> Styles, bool Wrapped);

/// <summary>A consistent snapshot of the visible screen, copied under the session lock so the renderer never sees a
/// half-applied chunk.</summary>
public sealed record TerminalViewport(int Columns, int Rows, IReadOnlyList<TerminalViewportRow> Lines);
