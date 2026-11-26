using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class SongTextTests
{
    [Theory]
    [InlineData("CONTRA FORCE", TextAlign.Left, 1)]
    [InlineData("CONTRA FORCE", TextAlign.Center, 10)]
    [InlineData("CONTRA FORCE", TextAlign.Right, 19)]
    [InlineData("", TextAlign.Right, 31)]
    public void Column_KeepsOneTileMargin(string text, TextAlign align, int expected)
    {
        Assert.Equal(expected, SongText.Column(text, align));
    }

    [Theory]
    [InlineData(TextAlign.Left)]
    [InlineData(TextAlign.Center)]
    [InlineData(TextAlign.Right)]
    public void Column_KeepsLongTextOnItsRow(TextAlign align)
    {
        string text = new('X', SongText.MaxLength);

        int col = SongText.Column(text, align);

        Assert.InRange(col, 0, SongText.ScreenCols - text.Length);
    }
}
