#region

using System.Text.RegularExpressions;

#endregion

namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
///     Colours "plain" command output the way ChromaTerm does: a small, deliberate rule set that only paints cells the
///     program left at the default style.
/// </summary>
/// <remarks>
///     Three invariants keep this safe on a live terminal:
///     <list type="number">
///         <item>
///             Nothing is painted over an existing ANSI colour, background or inverse cell (<see cref="IsUnstyledCell" />
///             ),
///             so <c>ls --color</c>, <c>grep --color</c> and <c>git</c> output always wins.
///         </item>
///         <item>
///             Every pattern is <see cref="RegexOptions.NonBacktracking" /> (a finite automaton, no look-around, no
///             back-references), so a hostile log line cannot pin the render thread; rows above
///             <see cref="MaxHighlightableLength" /> characters are skipped outright.
///         </item>
///         <item>Higher-priority rules claim their cells first, so rules never fight over a run.</item>
///     </list>
/// </remarks>
public static partial class ChromaOutputHighlighter
{
    /// <summary>Rows longer than this (minified JSON, base64 blobs) are not scanned at all.</summary>
    public const int MaxHighlightableLength = 512;

    // ANSI 0-15 indices; the renderer maps them through the active theme (dark / light / OLED).
    public const int UrlColor = 6;
    public const int ErrorColor = 1;
    private const int WarnColor = 3;
    private const int OkColor = 2;
    private const int DebugColor = 8;
    private const int UuidColor = 5;
    public const int IpColor = 14;
    public const int TimestampColor = 8;
    public const int PermissionColor = 4;
    public const int MetricColor = 12;

    // Priority order: the first rule to match a cell owns it.
    private static readonly OutputRule[] Rules =
    [
        new(UrlRegex(), UrlColor, TextStyle.Underline),
        new(ErrorWordRegex(), ErrorColor, TextStyle.Bold),
        new(WarnWordRegex(), WarnColor, TextStyle.Bold),
        new(OkWordRegex(), OkColor, 0),
        new(DebugWordRegex(), DebugColor, 0),
        new(UuidRegex(), UuidColor, 0),
        new(Ipv4Regex(), IpColor, 0),
        new(TimestampRegex(), TimestampColor, 0),
        new(PermissionRegex(), PermissionColor, 0),
        new(MetricUnitRegex(), MetricColor, 0)
    ];

    // SYSLIB1044: the generator cannot emit a NonBacktracking implementation and falls back to a cached runtime
    // Regex that keeps the option. NonBacktracking is a deliberate DoS invariant (see the type remarks), so the
    // fallback is accepted rather than dropping the guarantee for these simple patterns.
#pragma warning disable SYSLIB1044
    [GeneratedRegex(@"https?://[A-Za-z0-9\-._~:/?#\[\]@!$&'()*+,;=%]+", RegexOptions.NonBacktracking)]
    private static partial Regex UrlRegex();

    [GeneratedRegex
        (
            @"\b(?:FATAL|PANIC|ERROR|FAIL|FAILED|FAILURE|EXCEPTION|CRITICAL|DENIED|REFUSED)\b",
            RegexOptions.NonBacktracking | RegexOptions.IgnoreCase
        )]
    private static partial Regex ErrorWordRegex();

    [GeneratedRegex
        (
            @"\b(?:WARN|WARNING|DEPRECATED|TIMEOUT|TIMED OUT|RETRY|RETRYING)\b",
            RegexOptions.NonBacktracking | RegexOptions.IgnoreCase
        )]
    private static partial Regex WarnWordRegex();

    [GeneratedRegex
        (@"\b(?:OK|PASS|PASSED|SUCCESS|SUCCEEDED|READY|CONNECTED|RUNNING|ACTIVE)\b", RegexOptions.NonBacktracking)]
    private static partial Regex OkWordRegex();

    [GeneratedRegex(@"\b(?:DEBUG|TRACE|VERBOSE|SKIPPED)\b", RegexOptions.NonBacktracking)]
    private static partial Regex DebugWordRegex();

    [GeneratedRegex
        (
            @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
            RegexOptions.NonBacktracking
        )]
    private static partial Regex UuidRegex();

    [GeneratedRegex
        (
            @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:/\d{1,2}|:\d{1,5})?\b",
            RegexOptions.NonBacktracking
        )]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex
        (
            @"\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?\b|\b\d{2}:\d{2}:\d{2}(?:\.\d{3,6})?\b",
            RegexOptions.NonBacktracking
        )]
    private static partial Regex TimestampRegex();

    // No word-boundary anchors: a permission string starts with '-' or 'd', and `\b` never matches before a non-word
    // character, so anchored forms silently miss "-rwxr-xr-x" and every permission ending in '-'.
    [GeneratedRegex(@"[dlcbps\-][r\-][w\-][xsStT\-][r\-][w\-][xsStT\-][r\-][w\-][xtT\-]", RegexOptions.NonBacktracking)]
    private static partial Regex PermissionRegex();

    [GeneratedRegex(@"\b\d+(?:\.\d+)?(?:ms|us|ns|KiB|MiB|GiB|TiB|KB|MB|GB|TB|%)", RegexOptions.NonBacktracking)]
    private static partial Regex MetricUnitRegex();
#pragma warning restore SYSLIB1044

    /// <summary>
    ///     ChromaTerm's core gate: a cell may be painted only while it still has the default foreground, the default
    ///     background and no inverse effect. Anything a program already styled is left untouched.
    /// </summary>
    public static bool IsUnstyledCell(long style)
    {
        var foreground = TextStyle.DecodeForeColor(style);
        var background = TextStyle.DecodeBackColor(style);
        var effect = TextStyle.DecodeEffect(style);
        return foreground == TextStyle.ColorIndexForeground
            && background == TextStyle.ColorIndexBackground
            && (effect & TextStyle.Inverse) == 0;
    }

    /// <summary>
    ///     Paints <paramref name="styles" /> in place (a copy of the row's styles) for the given row cells. Returns
    ///     <c>true</c> when at least one cell was painted.
    /// </summary>
    public static bool ApplyToRow(IReadOnlyList<string> cells, long[] styles, int startColumn = 0)
    {
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(styles);
        if (styles.Length == 0) return false;

        var map = RowTextMap.Build(cells, startColumn);
        if (map.Text.Length == 0 || map.Text.Length > MaxHighlightableLength) return false;

        var claimed = styles.Length <= MaxHighlightableLength
                          ? stackalloc bool[styles.Length]
                          : new bool[styles.Length];
        var painted = false;

        foreach (var rule in Rules)
        foreach (var match in rule.Pattern.EnumerateMatches(map.Text))
        {
            if (match.Length == 0) continue;

            var startCol = map.ColumnOf(match.Index);
            var endCol = map.EndColumnOf(match.Index + match.Length - 1, cells);
            if (!CanPaint(styles, claimed, startCol, endCol)) continue;

            for (var column = startCol; column <= endCol && column < styles.Length; column++)
            {
                var effect = TextStyle.DecodeEffect(styles[column]);
                styles[column] = TextStyle.Encode
                    (rule.ColorIndex, TextStyle.ColorIndexBackground, effect | rule.Effects);
                claimed[column] = true;
                painted = true;
            }
        }

        return painted;
    }

    /// <summary>A run is painted only when every cell in it is still default-styled and unclaimed.</summary>
    private static bool CanPaint(long[] styles, ReadOnlySpan<bool> claimed, int startColumn, int endColumn)
    {
        for (var column = startColumn; column <= endColumn && column < styles.Length; column++)
            if (claimed[column] || !IsUnstyledCell(styles[column]))
                return false;

        return true;
    }

    private readonly record struct OutputRule(Regex Pattern, int ColorIndex, int Effects);
}
