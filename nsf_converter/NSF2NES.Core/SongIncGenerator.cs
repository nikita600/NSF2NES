using System.Text;
using NSF2NES.Core.ApuCapture;

namespace NSF2NES.Core;

/// <summary>
/// Generates the ca65 <c>song.inc</c> fragment that <c>nes_player/core/main.s</c>
/// includes for the Mapper 31 target - see README.md "How it works" and
/// nes_player/core/song.inc (the original hand-written version this replaces).
/// </summary>
public static class SongIncGenerator
{
    /// <summary>
    /// Per the NSF spec, bank numbering counts 4096-byte pages from the
    /// start of the *padded* data blob, not from its first real byte: pad
    /// with (LoadAddress AND $0FFF) zero bytes first, so bank 0 lines up
    /// with whichever page LoadAddress actually falls in. This is required
    /// for both bankswitched and non-bankswitched NSFs; when LoadAddress is
    /// already page-aligned (e.g. $8000) the padding is simply zero.
    /// </summary>
    public static int PadLength(ushort loadAddress) => loadAddress & 0x0FFF;

    /// <param name="nsfAbsolutePath">
    /// Absolute path to the source .nsf file, embedded verbatim via .incbin - the
    /// generated song.inc does not copy the NSF data itself.
    /// </param>
    /// <param name="nsfDataLength">Length of the NSF file's data past its 128-byte header.</param>
    /// <param name="hasImage">See <see cref="Mapper31CfgGenerator.BankLayout.Compute"/> - must match the value passed to <see cref="Mapper31CfgGenerator.Generate"/> for the same build.</param>
    /// <param name="apuCapture">
    /// Enabled APU capture plan plus the headerless file holding its patched
    /// data; that file is embedded instead of the NSF, and the shims are
    /// emitted into segment APUSHIM. Null (or a disabled plan) embeds the NSF
    /// unchanged and sets NSF_APU_CAPTURE = 0.
    /// </param>
    /// <param name="ram">Player RAM placement - must match the cfg's; the APU shadow is its first bytes.</param>
    public static string Generate(
        NsfHeader header, string nsfAbsolutePath, long nsfDataLength, bool hasImage,
        (ApuCapturePlan Plan, string DataPath)? apuCapture = null, PlayerRamLayout? ram = null)
    {
        ram ??= PlayerRamLayout.Default(Mapper31CfgGenerator.FixedRamSize);
        bool capture = apuCapture is { Plan.Enabled: true };
        int pad = PadLength(header.LoadAddress);
        bool hasTitles = SongText.HasTrackTitles(header);
        var layout = Mapper31CfgGenerator.BankLayout.Compute(pad, nsfDataLength, hasImage, hasTitles);
        byte driverPageIndex = checked((byte)layout.DriverBankIndex);

        // Physical bank holding the --image PNG's CHR/nametable/palette/OAM
        // (IMAGEDATA, Mapper31CfgGenerator.Generate) - core/ppu.s's
        // upload_image reads this via bank-select register 6 ($5FFE, CPU
        // slot $E000-$EFFF), which is otherwise free for the whole boot
        // sequence (nothing else in this player uses it, and the NSF's own
        // code hasn't run yet - see upload_image's own comments). 0 when
        // there's no image; upload_image never reads it in that case
        // (IMAGE_TILE_COUNT = 0, res/image.inc), so the value is unused.
        byte imageBankIndex = hasImage ? checked((byte)layout.ImageBankIndex) : (byte)0;
        byte imageSprBankIndex = hasImage ? checked((byte)layout.ImageSprBankIndex) : (byte)0;

        // The song's own, un-clobbered page for slot 7 ($F000-$FFFF): the
        // header's own table when bankswitched, or the natural identity page
        // (7) for a contiguous, non-bankswitched load. core/main.s's RAM
        // trampoline (call_nsf_init/call_nsf_play) swaps this in for the
        // duration of each Init/Play call, in case that song's own code
        // (Init/Play routines included) actually lives in that slot - see
        // README.md "Mapper 31: driver code must live at $F000".
        byte songPageForReg7 = header.UsesBankswitching ? header.BankswitchInit[7] : (byte)7;

        // Init always resets register 7 to the header's declared starting
        // value (see nsf_bankswitch_init below), matching the NSF spec's own
        // Init-time convention - so call_nsf_init always swaps it in. Play is
        // called every frame, though, and Mapper 31 already lets a song
        // dynamically re-bankswitch registers 0-6 between Play calls with no
        // help from the player (see README.md "Target mapper selection");
        // forcing register 7 back to its Init-time value before every single
        // Play call would undo that same freedom for register 7 specifically
        // whenever a song relies on it, fighting the song's own progression
        // instead of leaving it alone. So call_nsf_play only pre-swaps
        // register 7 when Play's own entry point is itself in that slot -
        // otherwise it's left exactly as the song's own code last set it,
        // same as registers 0-6.
        bool playEntersDriverSlot = header.PlayAddress >= 0xF000;

        // Registers 0-6 come from the NSF header verbatim when bankswitched,
        // or an identity mapping otherwise; register 7 is always overridden
        // to the player's own (dynamically-sized) driver bank, discarding
        // whatever the header specified there - see README.md "Mapper 31:
        // driver code must live at $F000".
        byte[] bankswitchInit = header.UsesBankswitching
            ? [.. header.BankswitchInit[..7], driverPageIndex]
            : [0, 1, 2, 3, 4, 5, 6, driverPageIndex];

        string incbinPath = nsfAbsolutePath.Replace('\\', '/');

        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli - do not edit by hand.");
        sb.AppendLine($"; Source: {Path.GetFileName(nsfAbsolutePath)}");
        sb.AppendLine();
        sb.AppendLine($"NSF_STARTING_SONG = {header.StartingSong}");
        sb.AppendLine($"NSF_TOTAL_SONGS   = {header.TotalSongs}");
        sb.AppendLine($"NSF_INIT_ADDR     = ${header.InitAddress:X4}");
        sb.AppendLine($"NSF_PLAY_ADDR     = ${header.PlayAddress:X4}");
        sb.AppendLine($"NSF_PRG_ROM_UNITS = {layout.PrgRomUnits}");
        sb.AppendLine($"NSF_REG7_SONG     = {songPageForReg7}");
        sb.AppendLine($"NSF_DRIVER_REG7   = {driverPageIndex}");
        sb.AppendLine($"NSF_PLAY_NEEDS_REG7_SWAP = {(playEntersDriverSlot ? 1 : 0)}");
        sb.AppendLine($"NSF_IMAGE_BANK    = {imageBankIndex}");
        sb.AppendLine($"NSF_IMAGE_SPR_BANK = {imageSprBankIndex}");
        sb.AppendLine($"NSF_TITLES_BANK   = {(hasTitles ? layout.TitlesBankIndex : 0)}");
        sb.AppendLine($"NSF_APU_CAPTURE   = {(capture ? 1 : 0)}");
        sb.AppendLine($"APU_SHADOW        = ${ram.RamBase:X4}");
        SongText.AppendColumns(sb, header);
        sb.AppendLine();
        sb.AppendLine(".segment \"CODE\"");
        sb.AppendLine(".export nsf_bankswitch_init");
        sb.AppendLine("nsf_bankswitch_init:");
        sb.AppendLine($"    .byte {string.Join(", ", bankswitchInit)}");
        sb.AppendLine();
        SongText.AppendStrings(sb, header);
        sb.AppendLine();
        SongText.AppendTrackTitles(sb, header, "TITLES");
        sb.AppendLine();
        sb.AppendLine(".segment \"NSFDATA\"");
        sb.AppendLine($"    .res {pad}, 0 ; load-address padding, see PadLength");
        if (capture)
        {
            sb.AppendLine($"    .incbin \"{apuCapture!.Value.DataPath.Replace('\\', '/')}\" ; NSF data with APU stores patched");
            sb.AppendLine();
            sb.Append(ApuWritePatcher.GenerateShimSource(apuCapture.Value.Plan));
        }
        else
        {
            sb.AppendLine($"    .incbin \"{incbinPath}\", $80");
        }

        return sb.ToString();
    }
}
