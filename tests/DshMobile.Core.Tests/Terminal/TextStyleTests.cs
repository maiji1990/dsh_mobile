#region

using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Pins the 64-bit cell packing to upstream <c>TextStyle.java</c> (ADR-0041 port).</summary>
public sealed class TextStyleTests
{
    [Fact]
    public void Normal_UsesSpecialIndexesAndNoEffect()
    {
        Assert.Equal(TextStyle.ColorIndexForeground, TextStyle.DecodeForeColor(TextStyle.Normal));
        Assert.Equal(TextStyle.ColorIndexBackground, TextStyle.DecodeBackColor(TextStyle.Normal));
        Assert.Equal(0, TextStyle.DecodeEffect(TextStyle.Normal));
    }

    [Fact]
    public void IndexedColors_RoundTripThroughTheLowNineBits()
    {
        var style = TextStyle.Encode(12, 200, TextStyle.Bold | TextStyle.Underline);

        Assert.Equal(12, TextStyle.DecodeForeColor(style));
        Assert.Equal(200, TextStyle.DecodeBackColor(style));
        Assert.Equal(TextStyle.Bold | TextStyle.Underline, TextStyle.DecodeEffect(style));
    }

    [Fact]
    public void Truecolor_KeepsTheAlphaMarkerAnd24Bits()
    {
        var style = TextStyle.Encode(unchecked((int)0xff112233), unchecked((int)0xff445566), 0);

        Assert.Equal(unchecked((int)0xff112233), TextStyle.DecodeForeColor(style));
        Assert.Equal(unchecked((int)0xff445566), TextStyle.DecodeBackColor(style));
    }

    [Fact]
    public void EffectBits_DoNotLeakIntoColorFields()
    {
        var allEffects = TextStyle.Bold | TextStyle.Italic | TextStyle.Underline | TextStyle.Blink | TextStyle.Inverse
                       | TextStyle.Invisible | TextStyle.Strikethrough | TextStyle.Protected | TextStyle.Dim;
        var style = TextStyle.Encode(1, 2, allEffects);

        Assert.Equal(1, TextStyle.DecodeForeColor(style));
        Assert.Equal(2, TextStyle.DecodeBackColor(style));
        Assert.Equal(allEffects, TextStyle.DecodeEffect(style));
    }
}
