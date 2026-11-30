namespace DshMobile.Core.Terminal;

/// <summary>
/// Display width of a code point: 0 for combining/format/control characters, 2 for East Asian Wide/Fullwidth, 1 else.
/// </summary>
/// <remarks>
/// PR-TERM-1 ships a compact range table that covers the cases the screen buffer needs (CJK, emoji, combining marks).
/// PR-TERM-2 replaces it with the full Unicode 15 table and the pinned <c>WcWidthTest</c> set (ADR-0041 task N-TERM2-01).
/// </remarks>
public static class WcWidth
{
    public static int Width(int codePoint)
    {
        if (codePoint < 0)
        {
            return 0;
        }

        if (codePoint < 0x20 || (codePoint >= 0x7f && codePoint < 0xa0))
        {
            return 0;
        }

        if (IsZeroWidth(codePoint))
        {
            return 0;
        }

        return IsWide(codePoint) ? 2 : 1;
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

    private static bool IsZeroWidth(int cp) => cp is >= 0x0300 and <= 0x036f
        or >= 0x0483 and <= 0x0489
        or >= 0x0591 and <= 0x05bd or 0x05bf or >= 0x05c1 and <= 0x05c2 or >= 0x05c4 and <= 0x05c5 or 0x05c7
        or >= 0x0610 and <= 0x061a or >= 0x064b and <= 0x065f or 0x0670 or >= 0x06d6 and <= 0x06dc
        or >= 0x06df and <= 0x06e4 or >= 0x06e7 and <= 0x06e8 or >= 0x06ea and <= 0x06ed
        or 0x0711 or >= 0x0730 and <= 0x074a or >= 0x07a6 and <= 0x07b0 or >= 0x07eb and <= 0x07f3
        or >= 0x0900 and <= 0x0902 or 0x093a or 0x093c or >= 0x0941 and <= 0x0948 or 0x094d
        or >= 0x0951 and <= 0x0954 or >= 0x1ab0 and <= 0x1aff or >= 0x1dc0 and <= 0x1dff
        or >= 0x200b and <= 0x200f or >= 0x202a and <= 0x202e or >= 0x2060 and <= 0x2064
        or >= 0x20d0 and <= 0x20f0 or >= 0xfe00 and <= 0xfe0f or >= 0xfe20 and <= 0xfe2f or 0xfeff
        or >= 0xe0100 and <= 0xe01ef;

    private static bool IsWide(int cp) => cp is >= 0x1100 and <= 0x115f
        or 0x2329 or 0x232a
        or >= 0x2e80 and <= 0x303e
        or >= 0x3041 and <= 0x33ff
        or >= 0x3400 and <= 0x4dbf
        or >= 0x4e00 and <= 0x9fff
        or >= 0xa000 and <= 0xa4cf
        or >= 0xa960 and <= 0xa97f
        or >= 0xac00 and <= 0xd7a3
        or >= 0xf900 and <= 0xfaff
        or >= 0xfe10 and <= 0xfe19
        or >= 0xfe30 and <= 0xfe6f
        or >= 0xff00 and <= 0xff60
        or >= 0xffe0 and <= 0xffe6
        or >= 0x1b000 and <= 0x1b001
        or >= 0x1f300 and <= 0x1f64f
        or >= 0x1f900 and <= 0x1f9ff
        or >= 0x20000 and <= 0x3fffd;
}
