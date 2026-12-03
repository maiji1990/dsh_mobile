namespace DshMobile.Core.Terminal;

/// <summary>
///     The 256 indexed colours plus the three special entries (ADR-0041 port of
///     <c>terminal-emulator/.../TerminalColors.java</c>
///     and the default palette of <c>TerminalColorScheme.java</c> @ 5b657c6). Index 0..15 are the ANSI palette, 16..231
///     the
///     6x6x6 cube, 232..255 the grey ramp, 256/257/258 foreground/background/cursor.
/// </summary>
public sealed class TerminalColors
{
    private readonly int[] _current = new int[TextStyle.NumIndexedColors];

    public TerminalColors()
    {
        Reset();
    }

    public static IReadOnlyList<int> DefaultPalette { get; } = CreateDefaultPalette();

    public int this[int index]
    {
        get => _current[index];
        set => _current[index] = value;
    }

    public void Reset(int index)
    {
        _current[index] = DefaultPalette[index];
    }

    /// <summary>Sets one indexed colour (OSC 4 / default palette entry).</summary>
    public void SetIndexed(int index, int argb)
    {
        if (index >= 0 && index < TextStyle.NumIndexedColors) _current[index] = argb;
    }

    public void SetForeground(int argb)
    {
        _current[TextStyle.ColorIndexForeground] = argb;
    }

    public void SetBackground(int argb)
    {
        _current[TextStyle.ColorIndexBackground] = argb;
    }

    public void SetCursor(int argb)
    {
        _current[TextStyle.ColorIndexCursor] = argb;
    }

    public void Reset()
    {
        Array.Copy(DefaultPalette.ToArray(), _current, TextStyle.NumIndexedColors);
    }

    /// <summary>Copies the current colours out (rendering snapshot; callers must not mutate the array it returns).</summary>
    public int[] Snapshot()
    {
        return (int[])_current.Clone();
    }

    private static int[] CreateDefaultPalette()
    {
        var colors = new int[TextStyle.NumIndexedColors];

        // Base 16: xterm defaults, blue "brightened" as upstream does.
        int[] baseColors =
        [
            unchecked((int)0xff000000), unchecked((int)0xffcd0000), unchecked((int)0xff00cd00),
            unchecked((int)0xffcdcd00),
            unchecked((int)0xff6495ed), unchecked((int)0xffcd00cd), unchecked((int)0xff00cdcd),
            unchecked((int)0xffe5e5e5),
            unchecked((int)0xff7f7f7f), unchecked((int)0xffff0000), unchecked((int)0xff00ff00),
            unchecked((int)0xffffff00),
            unchecked((int)0xff5c5cff), unchecked((int)0xffff00ff), unchecked((int)0xff00ffff),
            unchecked((int)0xffffffff)
        ];
        baseColors.CopyTo(colors, 0);

        // 216-colour cube: levels 0, 95, 135, 175, 215, 255.
        int[] levels = [0, 95, 135, 175, 215, 255];
        var index = 16;
        for (var r = 0; r < 6; r++)
        for (var g = 0; g < 6; g++)
        for (var b = 0; b < 6; b++)
            colors[index++] = unchecked((int)0xff000000) | (levels[r] << 16) | (levels[g] << 8) | levels[b];

        // Grey ramp: 8, 18, ... 238.
        for (var i = 0; i < 24; i++)
        {
            var level = 8 + 10 * i;
            colors[index++] = unchecked((int)0xff000000) | (level << 16) | (level << 8) | level;
        }

        colors[TextStyle.ColorIndexForeground] = unchecked((int)0xffffffff);
        colors[TextStyle.ColorIndexBackground] = unchecked((int)0xff000000);
        colors[TextStyle.ColorIndexCursor] = PerceivedBrightness(colors[TextStyle.ColorIndexBackground]) < 130
                                                 ? unchecked((int)0xffffffff)
                                                 : unchecked((int)0xff000000);
        return colors;
    }

    /// <summary>Parses <c>#RGB</c>/<c>#RRGGBB</c>/<c>#RRRGGGBBB</c>/<c>#RRRRGGGGBBBB</c> and <c>rgb:r/g/b</c>; 0 on failure.</summary>
    public static int Parse(string? value)
    {
        if (string.IsNullOrEmpty(value)) return 0;

        int skipInitial;
        int skipBetween;
        if (value[0] == '#')
        {
            skipInitial = 1;
            skipBetween = 0;
        }
        else if (value.StartsWith("rgb:", StringComparison.Ordinal))
        {
            skipInitial = 4;
            skipBetween = 1;
        }
        else
        {
            return 0;
        }

        var charsForColors = value.Length - skipInitial - 2 * skipBetween;
        if (charsForColors <= 0 || charsForColors % 3 != 0) return 0;

        var componentLength = charsForColors / 3;
        var multiplier = 255 / (Math.Pow(2, componentLength * 4) - 1);
        try
        {
            var position = skipInitial;
            var r = Component(value, position, componentLength, multiplier);
            position += componentLength + skipBetween;
            var g = Component(value, position, componentLength, multiplier);
            position += componentLength + skipBetween;
            var b = Component(value, position, componentLength, multiplier);
            return unchecked((int)0xff000000) | (r << 16) | (g << 8) | b;
        }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException)
        {
            return 0;
        }
    }

    private static int Component(string value, int start, int length, double multiplier)
    {
        var part = value.Substring(start, length);
        return (int)(Convert.ToInt32(part, 16) * multiplier);
    }

    /// <summary>Perceived brightness (0..255), same weighted RMS as upstream; used to pick a visible cursor colour.</summary>
    private static int PerceivedBrightness(int color)
    {
        var r = (color >> 16) & 0xff;
        var g = (color >> 8) & 0xff;
        var b = color & 0xff;
        return (int)Math.Floor(Math.Sqrt(r * r * 0.241 + g * g * 0.691 + b * b * 0.068));
    }
}
