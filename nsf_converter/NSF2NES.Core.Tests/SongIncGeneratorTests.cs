using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class SongIncGeneratorTests
{
    [Fact]
    public void Generate_UsesIdentityMappingWhenNotBankswitched()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains(".byte 0, 1, 2, 3, 4, 5, 6, 7", result);
    }

    [Fact]
    public void Generate_UsesHeaderTableForRegisters0To6WhenBankswitched()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        // Register 7 is always the player's own page, never the header's value (2 here).
        Assert.Contains(".byte 1, 0, 0, 0, 0, 0, 0, 7", result);
    }

    [Fact]
    public void Generate_AllowsNonStandardLoadAddressWhenBankswitched()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table, loadAddress: 0x885D);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains(".byte 1, 0, 0, 0, 0, 0, 0, 7", result);
    }

    [Fact]
    public void Generate_EmitsInitPlayAddressesAndStartingSong()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains("NSF_STARTING_SONG = 1", result);
        Assert.Contains("NSF_TOTAL_SONGS   = 1", result);
        Assert.Contains("NSF_INIT_ADDR     = $8003", result);
        Assert.Contains("NSF_PLAY_ADDR     = $8000", result);
    }

    [Fact]
    public void Generate_ConvertsBackslashesInIncbinPath()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains(".incbin \"C:/songs/test.nsf\", $80", result);
    }

    [Fact]
    public void Generate_PadsDataToLoadAddressAlignment()
    {
        // Per the NSF spec, bank numbering counts from the padded blob's
        // start: LoadAddress $8010 needs 16 bytes of padding so bank
        // boundaries land where the header's bankswitch table expects.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8], loadAddress: 0x8010);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains(".res 16, 0", result);
    }

    [Theory]
    [InlineData(0x8000, 0)]
    [InlineData(0x8010, 0x10)]
    [InlineData(0x885D, 0x85D)]
    [InlineData(0x9000, 0)]
    public void PadLength_IsLoadAddressMaskedToPageOffset(int loadAddress, int expectedPad)
    {
        Assert.Equal(expectedPad, SongIncGenerator.PadLength((ushort)loadAddress));
    }

    [Fact]
    public void Generate_ThrowsWhenNsfDataIsTooLarge()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        Assert.Throws<NotSupportedException>(() => SongIncGenerator.Generate(
            header, @"C:\songs\test.nsf", nsfDataLength: SongIncGenerator.MaxNsfDataLength + 1));
    }

    [Fact]
    public void Generate_ThrowsWhenPaddingPushesDataOverTheLimit()
    {
        // Data alone fits, but padding for this load address pushes it over.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8], loadAddress: 0x8FFF);

        Assert.Throws<NotSupportedException>(() => SongIncGenerator.Generate(
            header, @"C:\songs\test.nsf", nsfDataLength: SongIncGenerator.MaxNsfDataLength - 1));
    }

    private static NsfHeader BuildHeader(byte[] bankswitchInit, ushort loadAddress = 0x8000) => new()
    {
        Version = 1,
        TotalSongs = 1,
        StartingSong = 1,
        LoadAddress = loadAddress,
        InitAddress = 0x8003,
        PlayAddress = 0x8000,
        SongName = "Test",
        Artist = "Test",
        Copyright = "Test",
        NtscSpeed = 0,
        BankswitchInit = bankswitchInit,
        PalSpeed = 0,
        RegionFlags = 0,
        ExpansionChips = ExpansionChips.None,
    };
}
