#region

using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.Core.Tests.Terminal;

public sealed class TerminalRowTests
{
    [Fact]
    public void WideCharacter_OccupiesTwoColumns()
    {
        var row = new TerminalRow(10, TextStyle.Normal);

        row.SetChar(0, '中', TextStyle.Normal);

        Assert.Equal("中", row.GetCellText(0));
        Assert.True(row.IsContinuation(1));
        Assert.Equal("中", row.GetCellText(0) + string.Empty);
        Assert.False(row.IsContinuation(2));
    }

    [Fact]
    public void CombiningCharacter_AttachesToThePreviousBase()
    {
        var row = new TerminalRow(10, TextStyle.Normal);
        row.SetChar(0, 'e', TextStyle.Normal);

        row.SetChar(0, 0x0301, TextStyle.Normal); // COMBINING ACUTE ACCENT

        Assert.Equal("e\u0301", row.GetCellText(0));
    }

    [Fact]
    public void OverwritingHalfOfWideCharacter_BlanksTheOtherHalf()
    {
        var row = new TerminalRow(10, TextStyle.Normal);
        row.SetChar(0, '中', TextStyle.Normal);

        row.SetChar(0, 'a', TextStyle.Normal);

        Assert.Equal("a", row.GetCellText(0));
        Assert.False(row.IsContinuation(1));
        Assert.Equal(" ", row.GetCellText(1));
    }

    [Fact]
    public void Clear_FillsWithSpacesAndResetsWrap()
    {
        var row = new TerminalRow(6, TextStyle.Normal);
        row.SetChar(0, 'x', TextStyle.Normal);
        row.LineWrap = true;

        row.Clear(TextStyle.Normal);

        Assert.Equal("      ", row.GetText());
        Assert.False(row.LineWrap);
    }
}
