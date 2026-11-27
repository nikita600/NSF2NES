using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class SongTextTests
{
    [Theory]
    [InlineData("CONTRA FORCE", 10)]
    [InlineData("AB", 15)]
    [InlineData("", 16)]
    public void Column_Centers(string text, int expected)
    {
        Assert.Equal(expected, SongText.Column(text));
    }

    [Fact]
    public void Column_KeepsLongTextOnItsRow()
    {
        string text = new('X', SongText.MaxLength);

        int col = SongText.Column(text);

        Assert.InRange(col, 0, SongText.ScreenCols - text.Length);
    }

    [Fact]
    public void TrackTitle_TruncatesAndTreatsMissingAsEmpty()
    {
        NsfHeader header = Header(3, new string('X', 40), "Intro  ");

        Assert.Equal(new string('X', SongText.MaxLength), SongText.TrackTitle(header, 1));
        Assert.Equal("Intro", SongText.TrackTitle(header, 2));
        Assert.Equal("", SongText.TrackTitle(header, 3));
    }

    [Fact]
    public void HasTrackTitles_IgnoresBlankAndExtraEntries()
    {
        Assert.False(SongText.HasTrackTitles(Header(1, "   ", "beyond the last track")));
        Assert.True(SongText.HasTrackTitles(Header(2, "", "Boss")));
    }

    [Fact]
    public void TrackTitlesSize_CountsPointersColumnsAndTerminators()
    {
        // 3 x 2 pointer bytes + shared empty entry (2) + "Boss" (1 + 4 + 1).
        Assert.Equal(14, SongText.TrackTitlesSize(Header(3, "", "Boss")));
    }

    internal static NsfHeader Header(byte totalSongs, params string[] titles) => new()
    {
        Version = 1,
        TotalSongs = totalSongs,
        StartingSong = 1,
        LoadAddress = 0x8000,
        InitAddress = 0x8003,
        PlayAddress = 0x8000,
        SongName = "Test",
        Artist = "Test",
        Copyright = "Test",
        NtscSpeed = 0,
        BankswitchInit = new byte[8],
        PalSpeed = 0,
        RegionFlags = 0,
        ExpansionChips = ExpansionChips.None,
        TrackTitles = titles,
    };
}
