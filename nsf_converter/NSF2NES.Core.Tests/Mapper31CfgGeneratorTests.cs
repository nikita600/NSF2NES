using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class Mapper31CfgGeneratorTests
{
    [Fact]
    public void Compute_FloorsSmallDataToEightBanks()
    {
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 100, hasImage: false);

        Assert.Equal(1, layout.DataBanks);
        Assert.Equal(8, layout.TotalBanks);
        Assert.Equal(7, layout.DriverBankIndex);
        Assert.Equal(2, layout.PrgRomUnits);
    }

    [Fact]
    public void Compute_RoundsUpToNextPowerOfTwoBanks()
    {
        // 10 data banks + 1 driver = 11, rounds up to 16 (next power of two),
        // not just to a 16KB (4-bank) multiple - see BankLayout.Compute for
        // why: register 7's real hardware power-on default ($FF) only lands
        // on the driver's own bank (TotalBanks-1) when TotalBanks is a power
        // of two.
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 40000, hasImage: false);

        Assert.Equal(10, layout.DataBanks);
        Assert.Equal(16, layout.TotalBanks);
        Assert.Equal(15, layout.DriverBankIndex);
        Assert.Equal(4, layout.PrgRomUnits);
    }

    [Fact]
    public void Compute_ExactPowerOfTwoNeedsNoExtraRounding()
    {
        // 7 data banks + 1 driver = 8, already a power of two.
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 7 * 4096, hasImage: false);

        Assert.Equal(7, layout.DataBanks);
        Assert.Equal(8, layout.TotalBanks);
    }

    [Fact]
    public void Compute_OneBankPastAPowerOfTwoRoundsUpToTheNextOne()
    {
        // 8 data banks + 1 driver = 9, one past the power of two at 8, so it
        // must round all the way up to 16, not down to 8 (which would leave
        // no room for the data).
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 8 * 4096, hasImage: false);

        Assert.Equal(8, layout.DataBanks);
        Assert.Equal(16, layout.TotalBanks);
        Assert.Equal(15, layout.DriverBankIndex);
    }

    [Fact]
    public void Compute_IncludesPaddingWhenCountingDataBanks()
    {
        // 4000 (pad) + 200 (data) = 4200 bytes -> spans 2 banks, not 1.
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 4000, nsfDataLength: 200, hasImage: false);

        Assert.Equal(2, layout.DataBanks);
    }

    [Fact]
    public void Compute_ThrowsWhenTotalBanksExceedsRegisterRange()
    {
        Assert.Throws<NotSupportedException>(() =>
            Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 256 * 4096, hasImage: false));
    }

    [Fact]
    public void Generate_SizesPrgMemoryAreaToDataBanksOnly()
    {
        // 40000 bytes -> 16 total banks -> PRG (data) area is 15 banks (0xF000),
        // LAST (driver) is always exactly one 4KB bank.
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, nsfDataLength: 40000, hasImage: false);

        Assert.Contains("PRG:    start = $8000, size = $F000", cfg);
        Assert.Contains("LAST:   start = $F000, size = $1000", cfg);
    }

    [Fact]
    public void Generate_PinsCodeAndVectorsToTheLastBank()
    {
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, nsfDataLength: 40000, hasImage: false);

        Assert.Contains("CODE:     load = LAST, start = $F000", cfg);
        Assert.Contains("VECTORS:  load = LAST, start = $FFFA", cfg);
    }

    [Fact]
    public void Generate_RunsRamcodeFromRamButLoadsItFromTheDriverBank()
    {
        // The Init/Play call trampoline (core/main.s) must execute from RAM,
        // not from whatever ROM bank is currently in slot 7 - see README.md.
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, nsfDataLength: 40000, hasImage: false);

        Assert.Contains("RAM:    start = $0200, size = $00E0, type = rw, file = \"\";", cfg);
        Assert.Contains("RAMCODE:  load = LAST, run = RAM,        type = rw, define = yes;", cfg);
    }

    [Fact]
    public void Compute_WithImageReservesSpriteAndBackgroundBanksBeforeTheDriver()
    {
        // 10 data banks + driver + image background + image sprites = 13 -> 16.
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 40000, hasImage: true);

        Assert.Equal(16, layout.TotalBanks);
        Assert.Equal(15, layout.DriverBankIndex);
        Assert.Equal(14, layout.ImageBankIndex);
        Assert.Equal(13, layout.ImageSprBankIndex);
    }

    [Fact]
    public void Compute_WithTitlesReservesABankBeforeTheImageBanks()
    {
        // 10 data banks + driver + 2 image + titles = 14 -> 16.
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 40000, hasImage: true, hasTitles: true);

        Assert.Equal(16, layout.TotalBanks);
        Assert.Equal(12, layout.TitlesBankIndex);
    }

    [Fact]
    public void Generate_WithTitlesLaysOutTitlesBankBeforeImageBanks()
    {
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, nsfDataLength: 40000, hasImage: true, hasTitles: true);

        Assert.Contains("PRG:    start = $8000, size = $C000", cfg);
        int titles = cfg.IndexOf("TITLESBANK: start = $E000, size = $1000", StringComparison.Ordinal);
        int spr = cfg.IndexOf("IMAGESPRBANK: start = $E000", StringComparison.Ordinal);
        Assert.True(titles >= 0 && titles < spr);
        Assert.Contains("TITLES:   load = TITLESBANK, start = $E000", cfg);
    }

    [Fact]
    public void Generate_WithImageLaysOutSpriteBankBeforeBackgroundBank()
    {
        // Memory areas are written in declaration order, so this order is what
        // puts IMAGESPRBANK at TotalBanks-3 and IMAGEBANK at TotalBanks-2.
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, nsfDataLength: 40000, hasImage: true);

        Assert.Contains("PRG:    start = $8000, size = $D000", cfg);
        int spr = cfg.IndexOf("IMAGESPRBANK: start = $E000, size = $1000", StringComparison.Ordinal);
        int bg = cfg.IndexOf("IMAGEBANK: start = $E000, size = $1000", StringComparison.Ordinal);
        int last = cfg.IndexOf("LAST:   start = $F000", StringComparison.Ordinal);
        Assert.True(spr >= 0 && spr < bg && bg < last);
        Assert.Contains("IMAGESPRDATA: load = IMAGESPRBANK, start = $E000", cfg);
    }
}
