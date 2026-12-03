namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
///     Per-row style overlays produced by <see cref="TerminalHighlightEngine" />: <c>null</c> means "draw the row exactly
///     as
///     the emulator stored it". The arrays are owned by the engine's cache and must be treated as read-only by callers.
/// </summary>
public sealed class TerminalHighlightOverlay
{
    private readonly long[]?[] _rows;

    public TerminalHighlightOverlay(long[]?[] rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _rows = rows;
    }

    /// <summary>Overlay with no painted row (alternate screen, highlighting disabled, empty viewport).</summary>
    public static TerminalHighlightOverlay Empty { get; } = new([]);

    public int Count => _rows.Length;

    /// <summary>Styles for one row, or <c>null</c> when the row keeps the emulator's own styles.</summary>
    public long[]? this[int row] => (uint)row < (uint)_rows.Length ? _rows[row] : null;
}
