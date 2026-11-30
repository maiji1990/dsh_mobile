namespace DshMobile.Core.Terminal;

/// <summary>
/// Display width of a code point, matching Termux's <c>WcWidth</c> (Unicode 15): 0 for zero-width/control characters,
/// 2 for East Asian Wide/Fullwidth, 1 otherwise. Tables in <see cref="WcWidthTables"/> are generated from upstream.
/// </summary>
public static class WcWidth
{
    public static int Width(int codePoint)
    {
        // Upstream treats these explicit format characters as zero width before consulting the tables.
        if (codePoint == 0
            || codePoint == 0x034F
            || (codePoint >= 0x200B && codePoint <= 0x200F)
            || codePoint == 0x2028
            || codePoint == 0x2029
            || (codePoint >= 0x202A && codePoint <= 0x202E)
            || (codePoint >= 0x2060 && codePoint <= 0x2063))
        {
            return 0;
        }

        // C0/C1 controls are reported as 0 (upstream's Termux change from wcwidth's -1).
        if (codePoint < 32 || (codePoint >= 0x7F && codePoint < 0xA0))
        {
            return 0;
        }

        if (WcWidthTables.InTable(WcWidthTables.ZeroWidth, codePoint))
        {
            return 0;
        }

        return WcWidthTables.InTable(WcWidthTables.WideEastAsian, codePoint) ? 2 : 1;
    }

    /// <summary>Width of the code point starting at <paramref name="index"/> (surrogate pairs are consumed).</summary>
    public static int Width(char[] text, int index)
    {
        ArgumentNullException.ThrowIfNull(text);
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            return Width(char.ConvertToUtf32(c, text[index + 1]));
        }

        return Width(c);
    }

    /// <summary>How many zero-width characters (combining marks etc.) the slice contains, as upstream counts them.</summary>
    public static int ZeroWidthCharsCount(char[] text, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (start < 0 || start >= text.Length)
        {
            return 0;
        }

        var count = 0;
        for (var i = start; i < end && i < text.Length;)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length)
            {
                if (Width(char.ConvertToUtf32(text[i], text[i + 1])) <= 0)
                {
                    count++;
                }

                i += 2;
            }
            else
            {
                if (Width(text[i]) <= 0)
                {
                    count++;
                }

                i++;
            }
        }

        return count;
    }
}
