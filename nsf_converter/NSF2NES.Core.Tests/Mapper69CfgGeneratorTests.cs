using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class Mapper69CfgGeneratorTests
{
    [Fact]
    public void Compute_ReservesOneBankForTheDriverOnTopOfData()
    {
        // 40000 bytes -> ceil(40000/8192) = 5 data banks + 1 driver = 6,
        // already even.
        var layout = Mapper69CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 40000);

        Assert.Equal(5, layout.DataBanks);
        Assert.Equal(6, layout.TotalBanks);
        Assert.Equal(5, layout.DriverBankIndex);
        Assert.Equal(3, layout.PrgRomUnits);
    }

    [Fact]
    public void Compute_RoundsUpToAnEvenBankCountForWholeInesUnits()
    {
        // 4 data banks (32768 bytes exactly) + 1 driver = 5, odd - must round
        // up to 6 so PRG-ROM stays a whole number of 16KB iNES units.
        var layout = Mapper69CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 4 * 8192);

        Assert.Equal(4, layout.DataBanks);
        Assert.Equal(6, layout.TotalBanks);
        Assert.Equal(3, layout.PrgRomUnits);
    }

    [Fact]
    public void Compute_DoesNotNeedPowerOfTwoRoundingUnlikeMapper31()
    {
        // 3 data banks + 1 driver = 4 - already even, no extra rounding
        // needed even though 4 happens to also be a power of two here; the
        // real point is 6 (odd+1) above proves it's *even*-rounding, not
        // power-of-two rounding like Mapper31CfgGenerator.
        var layout = Mapper69CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 3 * 8192);

        Assert.Equal(4, layout.TotalBanks);
    }

    [Fact]
    public void Compute_IncludesPaddingWhenCountingDataBanks()
    {
        // 8000 (pad) + 200 (data) = 8200 bytes -> spans 2 banks, not 1.
        var layout = Mapper69CfgGenerator.BankLayout.Compute(pad: 8000, nsfDataLength: 200);

        Assert.Equal(2, layout.DataBanks);
    }

    [Fact]
    public void Compute_ThrowsWhenTotalBanksExceedsTheFiveBitBankSelectRange()
    {
        Assert.Throws<NotSupportedException>(() =>
            Mapper69CfgGenerator.BankLayout.Compute(pad: 0, nsfDataLength: 32 * 8192));
    }

    [Fact]
    public void Generate_SizesPrgMemoryAreaToDataBanksOnly()
    {
        // 40000 bytes -> 6 total banks -> PRG (data) area is 5 banks (0xA000).
        string cfg = Mapper69CfgGenerator.Generate(pad: 0, nsfDataLength: 40000);

        Assert.Contains("PRG:    start = $8000, size = $A000", cfg);
        Assert.Contains("LAST:   start = $E000, size = $2000", cfg);
    }

    [Fact]
    public void Generate_PinsCodeAndVectorsToTheFixedLastBank()
    {
        string cfg = Mapper69CfgGenerator.Generate(pad: 0, nsfDataLength: 40000);

        Assert.Contains("CODE:     load = LAST, start = $E000", cfg);
        Assert.Contains("VECTORS:  load = LAST, start = $FFFA", cfg);
    }
}
