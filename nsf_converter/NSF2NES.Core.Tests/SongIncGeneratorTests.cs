using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class SongIncGeneratorTests
{
    [Fact]
    public void Generate_UsesIdentityMappingWhenNotBankswitched()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains(".byte 0, 1, 2, 3, 4, 5, 6, 7", result);
    }

    [Fact]
    public void Generate_EmitsBothImageBanksWhenImagePresent()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        // 100 bytes -> 8 banks (floor): driver 7, image background 6, image sprites 5.
        string result = SongIncGenerator.Generate(header, @"C:\songs	est.nsf", nsfDataLength: 100, hasImage: true);

        Assert.Contains("NSF_IMAGE_BANK    = 6", result);
        Assert.Contains("NSF_IMAGE_SPR_BANK = 5", result);
    }

    [Fact]
    public void Generate_WithoutTrackTitlesEmitsEmptyTables()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: true);

        Assert.Contains("NSF_TRACK_TITLES = 0", result);
        Assert.Contains("track_title_lo:", result);
        Assert.DoesNotContain(".segment \"TITLES\"", result);
    }

    [Fact]
    public void Generate_WithTrackTitlesPutsThemInTheirOwnBank()
    {
        NsfHeader header = SongTextTests.Header(2, "", "AB");

        // 100 bytes -> 8 banks: driver 7, image 6 and 5, titles 4.
        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: true);

        Assert.Contains("NSF_TITLES_BANK   = 4", result);
        Assert.Contains("NSF_TRACK_TITLES = 1", result);
        Assert.Contains(".segment \"TITLES\"", result);
        Assert.Contains(".byte <track_title_none, <track_title_2", result);
        Assert.Contains($"track_title_2:{Environment.NewLine}    .byte 15, 65, 66, 0", result);
    }

    [Fact]
    public void Generate_RejectsTrackTitlesLargerThanTheirBank()
    {
        string[] titles = [.. Enumerable.Repeat(new string('X', SongText.MaxLength), 255)];
        NsfHeader header = SongTextTests.Header(255, titles);

        Assert.Throws<NotSupportedException>(() =>
            SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: true));
    }

    [Fact]
    public void Generate_UsesHeaderTableForRegisters0To6WhenBankswitched()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        // Register 7 is always the player's own page, never the header's value (2 here).
        Assert.Contains(".byte 1, 0, 0, 0, 0, 0, 0, 7", result);
    }

    [Fact]
    public void Generate_AllowsNonStandardLoadAddressWhenBankswitched()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table, loadAddress: 0x885D);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains(".byte 1, 0, 0, 0, 0, 0, 0, 7", result);
    }

    [Fact]
    public void Generate_EmitsInitPlayAddressesAndStartingSong()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_STARTING_SONG = 1", result);
        Assert.Contains("NSF_TOTAL_SONGS   = 1", result);
        Assert.Contains("NSF_INIT_ADDR     = $8003", result);
        Assert.Contains("NSF_PLAY_ADDR     = $8000", result);
    }

    [Fact]
    public void Generate_ConvertsBackslashesInIncbinPath()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains(".incbin \"C:/songs/test.nsf\", $80", result);
    }

    [Fact]
    public void Generate_PadsDataToLoadAddressAlignment()
    {
        // Per the NSF spec, bank numbering counts from the padded blob's
        // start: LoadAddress $8010 needs 16 bytes of padding so bank
        // boundaries land where the header's bankswitch table expects.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8], loadAddress: 0x8010);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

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
    public void Generate_UsesMinimumEightBankRomForSmallData()
    {
        // Small NSFs still get the original 32KB (8-bank) floor, so register
        // 7 stays 7 and existing small builds don't shrink/change.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_PRG_ROM_UNITS = 2", result);
    }

    [Fact]
    public void Generate_GrowsDriverBankAndPrgRomUnitsForLargeData()
    {
        // 40000 bytes of data needs 10 x 4KB banks; +1 for the driver = 11,
        // rounded up to the next power of two = 16 banks (4 PRG-ROM units -
        // see Mapper31CfgGenerator.BankLayout for why it's a power of two,
        // not just a 16KB multiple), so the driver's own bank (register 7's
        // value) is bank 15, not 7.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 40000, hasImage: false);

        Assert.Contains(".byte 0, 1, 2, 3, 4, 5, 6, 15", result);
        Assert.Contains("NSF_PRG_ROM_UNITS = 4", result);
    }

    [Fact]
    public void Generate_UsesIdentityPageSevenAsSongRegisterWhenNotBankswitched()
    {
        // Non-bankswitched NSFs still get a natural "page 7" for slot
        // $F000-$FFFF - core/main.s's trampoline needs this in case Init/Play
        // themselves fall in that range, even though nothing here is
        // formally "bankswitched".
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_REG7_SONG     = 7", result);
        Assert.Contains("NSF_DRIVER_REG7   = 7", result);
    }

    [Fact]
    public void Generate_UsesHeadersOwnRegisterSevenAsSongRegisterWhenBankswitched()
    {
        // The header's real register-7 value (2 here) is preserved as
        // NSF_REG7_SONG for the RAM trampoline to swap in around Init/Play
        // calls, even though nsf_bankswitch_init's own byte 7 is clobbered
        // to the driver's page for the player's resting state.
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_REG7_SONG     = 2", result);
        Assert.Contains("NSF_DRIVER_REG7   = 7", result);
    }

    [Fact]
    public void Generate_DriverRegisterSevenTracksTheGrownBankCount()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 2];
        NsfHeader header = BuildHeader(bankswitchInit: table);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 40000, hasImage: false);

        Assert.Contains("NSF_REG7_SONG     = 2", result);
        Assert.Contains("NSF_DRIVER_REG7   = 15", result);
    }

    [Fact]
    public void Generate_ThrowsWhenBankCountExceedsRegisterRange()
    {
        // 256 banks of data alone already needs a 257th (driver) bank,
        // rounding past the 256-bank ceiling a single byte register can
        // address ($5FF8-$5FFF).
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        Assert.Throws<NotSupportedException>(() => SongIncGenerator.Generate(
            header, @"C:\songs\test.nsf", nsfDataLength: 256 * 4096, hasImage: false));
    }

    [Fact]
    public void Generate_SkipsPlaySideRegisterSevenSwapWhenPlayIsOutsideTheDriverSlot()
    {
        // NSF_PLAY_ADDR ($8000, from BuildHeader) is not in $F000-$FFFF, so
        // call_nsf_play should leave register 7 alone (native passthrough,
        // like registers 0-6) rather than resetting it every frame and
        // fighting any dynamic bankswitching the song does itself.
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8]);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_PLAY_NEEDS_REG7_SWAP = 0", result);
    }

    [Fact]
    public void Generate_RequiresPlaySideRegisterSevenSwapWhenPlayIsInsideTheDriverSlot()
    {
        NsfHeader header = BuildHeader(bankswitchInit: new byte[8], playAddress: 0xF800);

        string result = SongIncGenerator.Generate(header, @"C:\songs\test.nsf", nsfDataLength: 100, hasImage: false);

        Assert.Contains("NSF_PLAY_NEEDS_REG7_SWAP = 1", result);
    }

    private static NsfHeader BuildHeader(
        byte[] bankswitchInit, ushort loadAddress = 0x8000, ushort playAddress = 0x8000) => new()
    {
        Version = 1,
        TotalSongs = 1,
        StartingSong = 1,
        LoadAddress = loadAddress,
        InitAddress = 0x8003,
        PlayAddress = playAddress,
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
