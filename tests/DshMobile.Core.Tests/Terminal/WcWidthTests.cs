#region

using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Unicode 15 width table pins (generated from upstream WcWidth.java).</summary>
public sealed class WcWidthTests
{
    [Theory]
    [InlineData('a', 1)]
    [InlineData(' ', 1)]
    [InlineData('中', 2)]
    [InlineData('あ', 2)]
    [InlineData('Ａ', 2)]
    [InlineData('\t', 0)]
    [InlineData('\u007f', 0)]
    [InlineData('\u0000', 0)]
    [InlineData('\u200d', 0)] // ZERO WIDTH JOINER
    [InlineData('\u0301', 0)] // COMBINING ACUTE ACCENT
    [InlineData('\u200b', 0)] // ZERO WIDTH SPACE
    [InlineData('\u00a0', 1)] // NBSP is printable, width 1
    public void Width_MatchesUpstreamTable(int codePoint, int expected)
    {
        Assert.Equal(expected, WcWidth.Width(codePoint));
    }

    [Fact]
    public void Width_CountsEmojiAsWide()
    {
        var emoji = "😀";
        var chars = emoji.ToCharArray();

        Assert.Equal(2, WcWidth.Width(char.ConvertToUtf32(emoji, 0)));
        Assert.Equal(2, WcWidth.Width(chars, 0));
    }

    [Fact]
    public void Width_HandlesBoundariesOfKnownRanges()
    {
        Assert.Equal(0, WcWidth.Width(0x0300)); // first zero-width range
        Assert.Equal(0, WcWidth.Width(0x036F));
        Assert.Equal(1, WcWidth.Width(0x0370));
        Assert.Equal(2, WcWidth.Width(0x4E00));  // CJK unified ideographs
        Assert.Equal(2, WcWidth.Width(0x1F600)); // emoji block
    }

    [Fact]
    public void ZeroWidthCharsCount_CountsCombiningMarksOnly()
    {
        var text = "e\u0301a\u0308".ToCharArray();

        Assert.Equal(2, WcWidth.ZeroWidthCharsCount(text, 0, text.Length));
    }
}
