using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class Mapper69SongIncGeneratorTests
{
    private static NsfHeader MakeHeader(
        ushort loadAddress = 0x8000,
        ushort initAddress = 0x8010,
        ushort playAddress = 0x8020,
        byte[]? bankswitchInit = null,
        byte startingSong = 1,
        byte totalSongs = 1) => new()
    {
        Version = 1,
        TotalSongs = totalSongs,
        StartingSong = startingSong,
        LoadAddress = loadAddress,
        InitAddress = initAddress,
        PlayAddress = playAddress,
        SongName = "Test",
        Artist = "Artist",
        Copyright = "Copyright",
        NtscSpeed = 0,
        BankswitchInit = bankswitchInit ?? new byte[8],
        PalSpeed = 0,
        RegionFlags = 0,
        ExpansionChips = ExpansionChips.Sunsoft5B,
    };

    [Fact]
    public void Generate_EmitsHeaderConstantsFromNsf()
    {
        NsfHeader header = MakeHeader(
            startingSong: 3, totalSongs: 106, initAddress: 0x9F30, playAddress: 0x8009,
            bankswitchInit: [0, 1, 2, 3, 0xC, 0xD, 6, 7]);
        string inc = Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 40000);

        Assert.Contains("NSF_STARTING_SONG = 3", inc);
        Assert.Contains("NSF_TOTAL_SONGS   = 106", inc);
        Assert.Contains("NSF_INIT_ADDR     = $9F30", inc);
        Assert.Contains("NSF_PLAY_ADDR     = $8009", inc);
    }

    [Fact]
    public void Generate_ThrowsWhenInitAddressIsInsideTheFixedDriverBank()
    {
        NsfHeader header = MakeHeader(initAddress: 0xE000);

        Assert.Throws<NotSupportedException>(() =>
            Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 100));
    }

    [Fact]
    public void Generate_ThrowsWhenPlayAddressIsInsideTheFixedDriverBank()
    {
        NsfHeader header = MakeHeader(playAddress: 0xFFF0);

        Assert.Throws<NotSupportedException>(() =>
            Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 100));
    }

    [Fact]
    public void Generate_EmbedsTheWholeNsfDataBlobNotJustTheInitTimePages()
    {
        // Real Sunsoft 5B engines (confirmed against Gimmick!) dynamically
        // rewrite the FME-7 bank registers themselves during Init/Play to
        // reach each track's own data table, so every byte of the NSF's data
        // - not just the six pages the Init-time table references - must be
        // reachable, the same native-passthrough principle as Mapper 31.
        byte[] table = [0, 1, 2, 3, 0xC, 0xD, 6, 7];
        NsfHeader header = MakeHeader(bankswitchInit: table);
        string inc = Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 40000);

        Assert.Contains($".incbin \"song.nsf\", {NsfHeader.HeaderSize}", inc);
    }

    [Fact]
    public void Generate_ComputesFme7BankNumbersAsPageDividedByTwo()
    {
        byte[] table = [0, 1, 2, 3, 0xC, 0xD, 6, 7]; // Gimmick!'s real table
        NsfHeader header = MakeHeader(bankswitchInit: table);
        string inc = Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 40000);

        Assert.Contains("NSF69_BANK9 = 0", inc); // pages 0/1
        Assert.Contains("NSF69_BANKA = 1", inc); // pages 2/3
        Assert.Contains("NSF69_BANKB = 6", inc); // pages 12/13
    }

    [Fact]
    public void Generate_UsesIdentityPageMappingWhenNotBankswitched()
    {
        NsfHeader header = MakeHeader(bankswitchInit: new byte[8]);
        string inc = Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 100);

        Assert.Contains("NSF69_BANK9 = 0", inc); // pages 0/1
        Assert.Contains("NSF69_BANKA = 1", inc); // pages 2/3
        Assert.Contains("NSF69_BANKB = 2", inc); // pages 4/5
    }

    [Fact]
    public void Generate_ThrowsWhenAHeaderPagePairIsNotANaturalEvenOddAdjacentPair()
    {
        // Page 5 (odd, and not page4+1) can't be represented by a single
        // FME-7 8KB bank once the blob is embedded in its own natural order.
        byte[] table = [5, 6, 2, 3, 4, 5, 6, 7];
        NsfHeader header = MakeHeader(bankswitchInit: table);

        Assert.Throws<NotSupportedException>(() =>
            Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 40000));
    }

    [Fact]
    public void Generate_PadsTheStartOfTheBlobWhenLoadAddressIsNotPageAligned()
    {
        NsfHeader header = MakeHeader(loadAddress: 0x8010, bankswitchInit: new byte[8]);
        string inc = Mapper69SongIncGenerator.Generate(header, "song.nsf", nsfDataLength: 4096);

        Assert.Contains(".res 16, 0 ; load-address padding", inc);
    }
}
