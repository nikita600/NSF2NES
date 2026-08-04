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
    public void Generate_UsesHeaderTableWhenBankswitched()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains(".byte 1, 0, 0, 0, 0, 0, 0, 2", result);
    }

    [Fact]
    public void Generate_EmitsInitPlayAddressesAndStartingSong()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100);

        Assert.Contains("NSF_STARTING_SONG = 1", result);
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
    public void Generate_ThrowsWhenLoadAddressIsNotSupported()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8], loadAddress: 0xC000);

        Assert.Throws<NotSupportedException>(
            () => SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100));
    }

    [Fact]
    public void Generate_ThrowsWhenNsfDataIsTooLarge()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        Assert.Throws<NotSupportedException>(() => SongIncGenerator.Generate(
            header, @"C:\songs\test.nsf", nsfDataLength: SongIncGenerator.MaxNsfDataLength + 1));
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
