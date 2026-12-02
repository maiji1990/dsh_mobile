#region

using DshMobile.Core.Terminal;
using DshMobile.Core.Terminal.Highlighting;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>
///     ChromaTerm-style output rules (ADR-0046): only unstyled cells are painted, patterns never backtrack, and a
///     wide character never shifts the painted run.
/// </summary>
public sealed class ChromaOutputHighlighterTests
{
    [Fact]
    public void Url_IsCyanAndUnderlined()
    {
        var (cells, styles) = HighlightTestRows.Cells("see https://example.com/x now", 40);

        Assert.True(ChromaOutputHighlighter.ApplyToRow(cells, styles));

        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles[4]));
        Assert.Equal(TextStyle.Underline, TextStyle.DecodeEffect(styles[4]) & TextStyle.Underline);
        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles[24]));
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[0]));
    }

    [Fact]
    public void ErrorWord_IsRedAndBold()
    {
        var (cells, styles) = HighlightTestRows.Cells("FATAL: database is locked", 40);

        ChromaOutputHighlighter.ApplyToRow(cells, styles);

        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles[0]));
        Assert.Equal(TextStyle.Bold, TextStyle.DecodeEffect(styles[0]) & TextStyle.Bold);
    }

    [Fact]
    public void ExistingAnsiColour_IsNeverOverwritten()
    {
        var (cells, styles) = HighlightTestRows.Cells("X ERROR", 40);
        styles[0] = TextStyle.Encode(2, TextStyle.ColorIndexBackground, 0);

        Assert.True(ChromaOutputHighlighter.ApplyToRow(cells, styles));

        Assert.Equal(2, TextStyle.DecodeForeColor(styles[0]));
        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles[2]));
    }

    [Fact]
    public void AMatchTouchingAStyledCell_IsSkippedEntirely()
    {
        var (cells, styles) = HighlightTestRows.Cells("ERROR", 20);
        styles[0] = TextStyle.Encode(2, TextStyle.ColorIndexBackground, 0);

        Assert.False(ChromaOutputHighlighter.ApplyToRow(cells, styles));
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[1]));
    }

    [Fact]
    public void InverseCell_IsNeverOverwritten()
    {
        var (cells, styles) = HighlightTestRows.Cells("ERROR", 20);
        styles[0] = TextStyle.Encode(TextStyle.ColorIndexForeground, TextStyle.ColorIndexBackground, TextStyle.Inverse);

        ChromaOutputHighlighter.ApplyToRow(cells, styles);

        Assert.Equal(TextStyle.Inverse, TextStyle.DecodeEffect(styles[0]) & TextStyle.Inverse);
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[0]));
    }

    [Fact]
    public void WideCharacters_KeepTheMatchOnItsRealColumns()
    {
        const string text = "错误 ERROR 192.168.1.1";
        var (cells, styles) = HighlightTestRows.Cells(text, 40);

        Assert.True(ChromaOutputHighlighter.ApplyToRow(cells, styles));

        // 错 = 0..1, 误 = 2..3, space = 4, ERROR = 5..9.
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[0]));
        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles[5]));
        Assert.Equal(ChromaOutputHighlighter.ErrorColor, TextStyle.DecodeForeColor(styles[9]));
        Assert.Equal(ChromaOutputHighlighter.IpColor, TextStyle.DecodeForeColor(styles[11]));
    }

    [Fact]
    public void WideCharactersAfterAMatch_DoNotShiftTheNextRule()
    {
        var (cells, styles) = HighlightTestRows.Cells("错误 https://a.b", 40);

        ChromaOutputHighlighter.ApplyToRow(cells, styles);

        // 错 = 0..1, 误 = 2..3, space = 4, then "https://a.b" starts at column 5.
        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles[5]));
        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles[15]));
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[3]));
    }

    [Fact]
    public void RowsAboveTheLengthLimit_AreSkipped()
    {
        var text = "ERROR " + new string('x', ChromaOutputHighlighter.MaxHighlightableLength);
        var (cells, styles) = HighlightTestRows.Cells(text, text.Length + 2);

        Assert.False(ChromaOutputHighlighter.ApplyToRow(cells, styles));
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(styles[0]));
    }

    [Fact]
    public void HigherPriorityRuleWins_UrlBeatsErrorWord()
    {
        var (cells, styles) = HighlightTestRows.Cells("https://host/ERROR", 40);

        ChromaOutputHighlighter.ApplyToRow(cells, styles);

        Assert.Equal(ChromaOutputHighlighter.UrlColor, TextStyle.DecodeForeColor(styles[14]));
        Assert.NotEqual(TextStyle.Bold, TextStyle.DecodeEffect(styles[14]) & TextStyle.Bold);
    }

    [Fact]
    public void PlainProse_IsNotPainted()
    {
        var (cells, styles) = HighlightTestRows.Cells("the quick brown fox 42", 40);

        Assert.False(ChromaOutputHighlighter.ApplyToRow(cells, styles));
    }

    [Fact]
    public void TimestampsPermissionsAndMetrics_GetTheirColours()
    {
        var (timestampCells, timestampStyles) = HighlightTestRows.Cells("2026-12-01 12:34:56 boot", 40);
        ChromaOutputHighlighter.ApplyToRow(timestampCells, timestampStyles);
        Assert.Equal(ChromaOutputHighlighter.TimestampColor, TextStyle.DecodeForeColor(timestampStyles[0]));

        var (permissionCells, permissionStyles) = HighlightTestRows.Cells("-rwxr-xr-x 1 root", 40);
        ChromaOutputHighlighter.ApplyToRow(permissionCells, permissionStyles);
        Assert.Equal(ChromaOutputHighlighter.PermissionColor, TextStyle.DecodeForeColor(permissionStyles[0]));

        var (metricCells, metricStyles) = HighlightTestRows.Cells("done in 125ms", 40);
        ChromaOutputHighlighter.ApplyToRow(metricCells, metricStyles);
        Assert.Equal(ChromaOutputHighlighter.MetricColor, TextStyle.DecodeForeColor(metricStyles[8]));
    }
}
