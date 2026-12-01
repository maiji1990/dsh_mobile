namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
/// Builds the read-only style overlay that sits between the viewport snapshot and the renderer: output rows go through
/// <see cref="ChromaOutputHighlighter"/>, the command line goes through <see cref="ShellInputHighlighter"/>, and rows the
/// shell did not label are treated as output.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here mutates the terminal buffer: the overlay returns a per-row copy of the style array (or <c>null</c> when
/// the row is drawn as stored), so reflow, selection and copying keep operating on the emulator's own cells.
/// </para>
/// <para>
/// The alternate screen is skipped wholesale: <c>vim</c>, <c>htop</c>, <c>tmux</c>, <c>less</c> and <c>nano</c> own every
/// colour on that screen, and painting over them would be both wrong and slow.
/// </para>
/// </remarks>
public sealed class TerminalHighlightEngine
{
    /// <summary>Rows kept in the per-row style cache (roughly two screens of scrollback).</summary>
    public const int CacheCapacity = 128;

    private readonly Dictionary<RowKey, long[]?> _cache = new();
    private readonly Queue<RowKey> _insertionOrder = new();
    private int _generation;

    /// <summary>Drops every cached row; call when the options or the known-command set change.</summary>
    public void Invalidate()
    {
        _cache.Clear();
        _insertionOrder.Clear();
        _generation++;
    }

    /// <summary>
    /// Produces the overlay for one viewport snapshot. The returned arrays are reused across frames while a row is
    /// unchanged and must be treated as read-only.
    /// </summary>
    public TerminalHighlightOverlay Highlight(
        IReadOnlyList<ITerminalHighlightRow> rows,
        TerminalHighlightOptions options,
        bool alternateScreen)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);

        if (rows.Count == 0 || alternateScreen)
        {
            return TerminalHighlightOverlay.Empty;
        }

        var input = options.EnableInputHighlight;
        var output = options.EnableOutputHighlight;
        if (!input && !output)
        {
            return TerminalHighlightOverlay.Empty;
        }

        var overlays = new long[]?[rows.Count];
        var painted = false;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (input && row.Zone == TerminalRowZone.Input)
            {
                var last = index;
                while (last + 1 < rows.Count && rows[last + 1].Zone == TerminalRowZone.Input)
                {
                    last++;
                }

                painted |= ApplyInputLine(rows, index, last, options, overlays);
                index = last;
                continue;
            }

            if (output && row.Zone is TerminalRowZone.Output or TerminalRowZone.Unknown)
            {
                var styles = HighlightOutputRow(row);
                if (styles is not null)
                {
                    overlays[index] = styles;
                    painted = true;
                }
            }
        }

        return painted ? new TerminalHighlightOverlay(overlays) : TerminalHighlightOverlay.Empty;
    }

    private long[]? HighlightOutputRow(ITerminalHighlightRow row)
    {
        var key = new RowKey(row.RowId, row.Revision, row.Zone, row.InputStartColumn, _generation);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var styles = CopyStyles(row);

        // A row that no rule matched is cached as "nothing to paint" so a static screen never re-runs the patterns.
        long[]? result = ChromaOutputHighlighter.ApplyToRow(row.Cells, styles) ? styles : null;
        Remember(key, result);
        return result;
    }

    /// <summary>
    /// Paints one logical input line: consecutive zone-B rows are joined, the first row contributes the prompt boundary,
    /// and the lexer runs once over the joined text so a soft-wrapped command is highlighted as one command.
    /// </summary>
    private static bool ApplyInputLine(
        IReadOnlyList<ITerminalHighlightRow> rows,
        int first,
        int last,
        TerminalHighlightOptions options,
        long[]?[] overlays)
    {
        var text = new System.Text.StringBuilder();
        var rowOfChar = new List<int>();
        var columnOfChar = new List<int>();
        for (var index = first; index <= last; index++)
        {
            var row = rows[index];
            var cells = row.Cells;
            var startColumn = index == first ? Math.Max(0, row.InputStartColumn) : 0;
            for (var column = startColumn; column < cells.Count; column++)
            {
                var cell = cells[column];
                if (cell.Length == 0)
                {
                    continue; // continuation half of a wide character
                }

                text.Append(cell);
                for (var i = 0; i < cell.Length; i++)
                {
                    rowOfChar.Add(index);
                    columnOfChar.Add(column);
                }
            }
        }

        var length = text.Length;
        while (length > 0 && char.IsWhiteSpace(text[length - 1]))
        {
            length--;
        }

        if (length == 0)
        {
            return false;
        }

        var spans = ShellInputHighlighter.Highlight(text.ToString(0, length), options.KnownCommands);
        if (spans.Count == 0)
        {
            return false;
        }

        for (var index = first; index <= last; index++)
        {
            overlays[index] = CopyStyles(rows[index]);
        }

        foreach (var span in spans)
        {
            var end = Math.Min(span.Start + span.Length, length);
            for (var i = span.Start; i < end; i++)
            {
                var styles = overlays[rowOfChar[i]];
                var column = columnOfChar[i];
                if (styles is null || column >= styles.Length)
                {
                    continue;
                }

                // Same gate as output: never repaint a cell the shell already styled (e.g. coloured paste).
                if (!ChromaOutputHighlighter.IsUnstyledCell(styles[column]))
                {
                    continue;
                }

                styles[column] = TextStyle.Encode(span.ColorIndex, TextStyle.ColorIndexBackground, span.Effects);
            }
        }

        return true;
    }

    private static long[] CopyStyles(ITerminalHighlightRow row)
    {
        var styles = new long[row.Styles.Count];
        for (var i = 0; i < styles.Length; i++)
        {
            styles[i] = row.Styles[i];
        }

        return styles;
    }

    private void Remember(RowKey key, long[]? styles)
    {
        if (_cache.Count >= CacheCapacity && _insertionOrder.Count > 0)
        {
            _cache.Remove(_insertionOrder.Dequeue());
        }

        _cache[key] = styles;
        _insertionOrder.Enqueue(key);
    }

    /// <summary>Content identity of one row for the overlay cache; zone and options are part of the key.</summary>
    private readonly record struct RowKey(
        long RowId,
        int Revision,
        TerminalRowZone Zone,
        int InputStartColumn,
        int Generation);
}
