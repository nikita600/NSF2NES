using NSF2NES.Core;
using NSF2NES.Core.ApuCapture;

namespace NSF2NES.Core.Tests;

public class PlayerRamAllocatorTests
{
    private const int Size = 0x40;

    [Fact]
    public void Allocate_AvoidsRamTheSongTouchesAndZeroPageItReads()
    {
        // Play: LDA $FE / STA $0600
        NsfTracer tracer = Trace([0xA5, 0xFE, 0x8D, 0x00, 0x06]);

        PlayerRamLayout ram = PlayerRamAllocator.Allocate(tracer, Size, PlayerRamOptions.Auto);

        Assert.True(ram.RamBase + Size <= 0x0600 - 8, $"${ram.RamBase:X4}");
        Assert.True(ram.RamBase >= 0x0200);
        Assert.Equal(0, ram.RamBase % 16);
        Assert.Equal(0xFA, ram.ZpBase); // highest 4 bytes below $FE
        Assert.Empty(ram.Notes);
    }

    [Fact]
    public void Allocate_ZeroPageMayOverlapBytesTheSongOnlyWrites()
    {
        // Play: STA $FC / STA $FF
        NsfTracer tracer = Trace([0x85, 0xFC, 0x85, 0xFF]);

        Assert.Equal(0xFC, PlayerRamAllocator.Allocate(tracer, Size, PlayerRamOptions.Auto).ZpBase);
    }

    [Fact]
    public void Allocate_OverrideIsKeptButWarnsAboutSongRam()
    {
        NsfTracer tracer = Trace([0xA5, 0xFE, 0x8D, 0x00, 0x06]);

        PlayerRamLayout ram = PlayerRamAllocator.Allocate(tracer, Size, new PlayerRamOptions(0x05F0, 0xFC));

        Assert.Equal(0x05F0, ram.RamBase);
        Assert.Equal(0xFC, ram.ZpBase);
        Assert.Equal(2, ram.Notes.Count);
    }

    [Fact]
    public void Allocate_FallsBackToStackPageWhenSongClearsAllRam()
    {
        // Play: LDX #0 / loop: STA $0200,X .. STA $0700,X / INX / BNE loop
        byte[] play = [0xA2, 0x00];
        for (int page = 2; page < 8; page++)
        {
            play = [.. play, 0x9D, 0x00, (byte)page];
        }
        play = [.. play, 0xE8, 0xD0, (byte)(256 - (6 * 3 + 3))];
        NsfTracer tracer = Trace(play);

        PlayerRamLayout ram = PlayerRamAllocator.Allocate(tracer, Size, PlayerRamOptions.Auto);

        Assert.InRange(ram.RamBase, 0x0100, 0x01FC - 32 - Size);
        Assert.Contains(ram.Notes, n => n.Contains("stack page"));
    }

    [Fact]
    public void Allocate_RejectsOverridesOutOfRange()
    {
        NsfTracer tracer = Trace([]);

        Assert.Throws<InvalidOperationException>(() =>
            PlayerRamAllocator.Allocate(tracer, Size, new PlayerRamOptions(RamBase: 0x00F0)));
        Assert.Throws<InvalidOperationException>(() =>
            PlayerRamAllocator.Allocate(tracer, Size, new PlayerRamOptions(RamBase: 0x07F0)));
        Assert.Throws<InvalidOperationException>(() =>
            PlayerRamAllocator.Allocate(tracer, Size, new PlayerRamOptions(ZpBase: 0xFD)));
        Assert.Null(PlayerRamAllocator.TryAllocate(tracer, Size, new PlayerRamOptions(RamBase: 0x07F0)));
    }

    [Theory]
    [InlineData("$0600", 0x0600)]
    [InlineData("0x0600", 0x0600)]
    [InlineData("600", 0x0600)]
    [InlineData(" fc ", 0xFC)]
    public void TryParseAddress_AcceptsHexForms(string text, int expected)
    {
        Assert.True(PlayerRamOptions.TryParseAddress(text, 0x07FF, out int? value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData(null)]
    public void TryParseAddress_EmptyMeansAuto(string? text)
    {
        Assert.True(PlayerRamOptions.TryParseAddress(text, 0x07FF, out int? value));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("$0800")]
    [InlineData("zz")]
    public void TryParseAddress_RejectsInvalid(string text) =>
        Assert.False(PlayerRamOptions.TryParseAddress(text, 0x07FF, out _));

    /// <summary>Init at $8000 (RTS); Play at $8001 runs <paramref name="play"/> then RTS.</summary>
    private static NsfTracer Trace(byte[] play)
    {
        byte[] program = [0x60, .. play, 0x60];
        var header = new NsfHeader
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
        var tracer = new NsfTracer(header, program);
        tracer.TraceAllSongs(2);
        return tracer;
    }
}
