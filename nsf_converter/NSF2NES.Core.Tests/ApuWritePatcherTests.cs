using NSF2NES.Core;
using NSF2NES.Core.ApuCapture;

namespace NSF2NES.Core.Tests;

public class ApuWritePatcherTests
{
    // Init at $8000 (RTS), Play at $8001. Offsets below are from $8000.
    private const int StaAbs = 0x03;      // STA $4000
    private const int StaAbsX = 0x08;     // STA $4000,X  (X=2)
    private const int StyAbs = 0x0D;      // STY $4015
    private const int StaInd = 0x1C;      // STA ($10),Y -> $4003, not patchable
    private const int ReadAsData = 0x21;  // STA $4001, also read by LDA $8021
    private const int DeadCode = 0x25;    // STA $4000 after RTS, never executed

    private static readonly byte[] Program =
    [
        0x60,                   // $8000 Init: RTS
        0xA9, 0x3F,             // $8001 Play: LDA #$3F
        0x8D, 0x00, 0x40,       // $8003 STA $4000
        0xA2, 0x02,             // $8006 LDX #$02
        0x9D, 0x00, 0x40,       // $8008 STA $4000,X
        0xA0, 0x07,             // $800B LDY #$07
        0x8C, 0x15, 0x40,       // $800D STY $4015
        0xA9, 0x03, 0x85, 0x10, // $8010 LDA #$03 / STA $10
        0xA9, 0x40, 0x85, 0x11, // $8014 LDA #$40 / STA $11
        0xA0, 0x00,             // $8018 LDY #$00
        0xA9, 0x11,             // $801A LDA #$11
        0x91, 0x10,             // $801C STA ($10),Y
        0xAD, 0x21, 0x80,       // $801E LDA $8021
        0x8D, 0x01, 0x40,       // $8021 STA $4001
        0x60,                   // $8024 RTS
        0x8D, 0x00, 0x40,       // $8025 STA $4000 (dead)
    ];

    [Fact]
    public void Plan_PatchesExecutedAbsoluteStoresOnly()
    {
        ApuCapturePlan plan = Plan(BuildHeader(), Program).Capture;

        Assert.True(plan.Enabled);
        Assert.Equal(3, plan.PatchedSites);
        Assert.Equal(2, plan.UnpatchedSites); // indirect store + store read as data
        Assert.Equal(0x20, plan.Data[StaAbs]);
        Assert.Equal(0x20, plan.Data[StaAbsX]);
        Assert.Equal(0x20, plan.Data[StyAbs]);
        Assert.Equal(0x91, plan.Data[StaInd]);
        Assert.Equal(0x8D, plan.Data[ReadAsData]);
        Assert.Equal(0x8D, plan.Data[DeadCode]);
    }

    [Fact]
    public void Plan_PointsEachPatchAtAMatchingShim()
    {
        ApuCapturePlan plan = Plan(BuildHeader(), Program).Capture;

        foreach ((int offset, byte opcode) in new[] { (StaAbs, (byte)0x8D), (StaAbsX, (byte)0x9D), (StyAbs, (byte)0x8C) })
        {
            ushort target = (ushort)(plan.Data[offset + 1] | (plan.Data[offset + 2] << 8));
            ApuShim shim = Assert.Single(plan.Shims, s => s.Address == target);
            Assert.Equal(opcode, shim.Opcode);
            Assert.Equal((ushort)(Program[offset + 1] | (Program[offset + 2] << 8)), shim.Register);
        }

        Assert.All(plan.Shims, s => Assert.InRange(s.Address, plan.ShadowAddress + Mapper31CfgGenerator.FixedRamSize, 0x07FF));
    }

    [Fact]
    public void Verify_PatchedCodeProducesIdenticalApuWrites()
    {
        NsfHeader header = BuildHeader();
        ApuCapturePlan plan = Plan(header, Program).Capture;

        Assert.Null(ApuWritePatcher.Verify(header, Program, plan, framesPerSong: 4));
    }

    [Fact]
    public void Plan_PlacesPlayerRamAwayFromSongRam()
    {
        byte[] program = [0x60, 0x8D, 0xF0, 0x07, 0x8D, 0x00, 0x40, 0x60]; // Play: STA $07F0 / STA $4000

        var (capture, ram) = Plan(BuildHeader(), program, framesPerSong: 1);

        Assert.True(capture.Enabled);
        Assert.Equal(ram.RamBase, capture.ShadowAddress);
        Assert.True(ram.RamBase + ram.RamSize <= 0x07F0, $"block at ${ram.RamBase:X4} overlaps $07F0");
        Assert.Equal(Mapper31CfgGenerator.FixedRamSize + capture.ShimRamSize, ram.RamSize);
    }

    [Fact]
    public void Plan_DisablesCaptureWhenShimsDoNotFitAtOverride()
    {
        var options = new PlayerRamOptions(RamBase: (ushort)(0x0800 - Mapper31CfgGenerator.FixedRamSize));

        var (capture, ram) = Plan(BuildHeader(), Program, options: options);

        Assert.False(capture.Enabled);
        Assert.Equal(options.RamBase, ram.RamBase);
        Assert.Equal(Program, capture.Data);
    }

    [Fact]
    public void GenerateShimSource_EmitsStoreToRegisterAndShadow()
    {
        ApuCapturePlan plan = Plan(BuildHeader(), Program).Capture;

        string asm = ApuWritePatcher.GenerateShimSource(plan);

        Assert.Contains(".segment \"APUSHIM\"", asm);
        Assert.Contains($"sta $4000,x\n    sta ${plan.ShadowAddress:X4},x", asm.Replace("\r\n", "\n"));
        Assert.Contains($"sty $4015\n    sty ${plan.ShadowAddress + 0x15:X4}", asm.Replace("\r\n", "\n"));
    }

    [Fact]
    public void SongIncAndCfg_UsePatchedDataAndShimSegment()
    {
        NsfHeader header = BuildHeader();
        var (plan, ram) = Plan(header, Program);

        string inc = SongIncGenerator.Generate(
            header, @"C:\songs\test.nsf", Program.Length, hasImage: false, apuCapture: (plan, @"C:\out\nsf_data.bin"), ram);
        string cfg = Mapper31CfgGenerator.Generate(pad: 0, Program.Length, hasImage: false, plan, ram: ram);

        Assert.Contains("NSF_APU_CAPTURE   = 1", inc);
        Assert.Contains(".incbin \"C:/out/nsf_data.bin\"", inc);
        Assert.DoesNotContain("test.nsf\", $80", inc);
        Assert.Contains($"APURAM: start = ${plan.ShimRamStart:X4}, size = ${plan.ShimRamSize:X4}", cfg);
        Assert.Contains("APUSHIM:  load = LAST, run = APURAM", cfg);
        Assert.Contains($"APU_SHADOW        = ${ram.RamBase:X4}", inc);
        Assert.Contains($"RAM:    start = ${ram.RamBase + Mapper31CfgGenerator.ShadowSize:X4}", cfg);
        Assert.Contains($"ZP:     start = ${ram.ZpBase:X4}, size = $0004", cfg);
    }

    private static (ApuCapturePlan Capture, PlayerRamLayout Ram) Plan(
        NsfHeader header, byte[] program, int framesPerSong = 4, PlayerRamOptions? options = null) =>
        Mapper31RomBuilder.Plan(header, program, options ?? PlayerRamOptions.Auto, framesPerSong, verifyFrames: framesPerSong);

    private static NsfHeader BuildHeader() => new()
    {
        Version = 1,
        TotalSongs = 1,
        StartingSong = 1,
        LoadAddress = 0x8000,
        InitAddress = 0x8000,
        PlayAddress = 0x8001,
        SongName = "Test",
        Artist = "Test",
        Copyright = "Test",
        NtscSpeed = 0,
        BankswitchInit = new byte[8],
        PalSpeed = 0,
        RegionFlags = 0,
        ExpansionChips = ExpansionChips.None,
    };
}
