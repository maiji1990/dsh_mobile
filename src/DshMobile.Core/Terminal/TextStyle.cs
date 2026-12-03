namespace DshMobile.Core.Terminal;

/// <summary>
///     Encodes effects and foreground/background colours into the 64-bit value stored per cell (ADR-0041 port of
///     <c>terminal-emulator/.../TextStyle.java</c> @ 5b657c6). Bit layout is byte-compatible with upstream: 16 flag bits,
///     24 bits of foreground (9 bits when indexed), 24 bits of background (9 bits when indexed).
/// </summary>
public static class TextStyle
{
    public const int Bold = 1;
    public const int Italic = 1 << 1;
    public const int Underline = 1 << 2;
    public const int Blink = 1 << 3;
    public const int Inverse = 1 << 4;
    public const int Invisible = 1 << 5;
    public const int Strikethrough = 1 << 6;
    public const int Protected = 1 << 7;
    public const int Dim = 1 << 8;
    private const int TruecolorForeground = 1 << 9;
    private const int TruecolorBackground = 1 << 10;

    public const int ColorIndexForeground = 256;
    public const int ColorIndexBackground = 257;
    public const int ColorIndexCursor = 258;
    public const int NumIndexedColors = 259;

    /// <summary>Normal foreground/background and no effects.</summary>
    public static readonly long Normal = Encode(ColorIndexForeground, ColorIndexBackground, 0);

    public static long Encode(int foreColor, int backColor, int effect)
    {
        var result = (long)(effect & 0b1_1111_1111);
        result |= (foreColor & unchecked((int)0xff000000)) == unchecked((int)0xff000000)
                      ? TruecolorForeground | ((long)(foreColor & 0x00ffffff) << 40)
                      : (long)(foreColor & 0b1_1111_1111) << 40;
        result |= (backColor & unchecked((int)0xff000000)) == unchecked((int)0xff000000)
                      ? TruecolorBackground | ((long)(backColor & 0x00ffffff) << 16)
                      : (long)(backColor & 0b1_1111_1111) << 16;
        return result;
    }

    /// <summary>Index when the foreground is indexed, otherwise <c>0xff_RR_GGBB</c>.</summary>
    public static int DecodeForeColor(long style)
    {
        return (style & TruecolorForeground) == 0
                   ? (int)((style >> 40) & 0b1_1111_1111)
                   : unchecked((int)0xff000000) | (int)((style >> 40) & 0x00ffffff);
    }

    public static int DecodeBackColor(long style)
    {
        return (style & TruecolorBackground) == 0
                   ? (int)((style >> 16) & 0b1_1111_1111)
                   : unchecked((int)0xff000000) | (int)((style >> 16) & 0x00ffffff);
    }

    public static int DecodeEffect(long style)
    {
        return (int)(style & 0b111_1111_1111);
    }
}
