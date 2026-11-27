using System.Text;
using NSF2NES.Core.ApuCapture;

namespace NSF2NES.Core;

/// <summary>
/// Generates the ca65/ld65 linker config for the Mapper 31 (NSF) target,
/// sized to fit however many 4KB banks a given NSF's data actually needs -
/// see README.md "Mapper 31: driver code must live at $F000".
/// </summary>
public static class Mapper31CfgGenerator
{
    /// <summary>APU register shadow ($4000-$401F) at the start of the player RAM block.</summary>
    public const int ShadowSize = 0x20;

    /// <summary>RAMCODE + BSS, right after the shadow. ld65 fails the build if they outgrow it.</summary>
    public const int RamSize = 0x70;

    /// <summary>Player RAM block without the APU shims, which follow it.</summary>
    public const int FixedRamSize = ShadowSize + RamSize;

    /// <summary>
    /// Bank accounting for a Mapper 31 build: how many 4KB banks the NSF
    /// data needs, how many the physical PRG-ROM ends up with once rounded
    /// up to a power of two, and which physical bank indices are reserved
    /// for the player's own driver code and (optionally) --image PNG data.
    /// </summary>
    public readonly record struct BankLayout
    {
        public const int BankSize = 0x1000;
        public const int BanksPerPrgRomUnit = 4; // 16KB / 4KB

        /// <summary>Minimum physical ROM size, in banks - matches the original fixed 32KB scaffold, so small NSFs don't shrink below it.</summary>
        public const int MinTotalBanks = 8;

        /// <summary>
        /// Largest bank index a single byte register ($5FF8-$5FFF) can
        /// address - the hard ceiling on how large a Mapper 31 build can be.
        /// </summary>
        public const int MaxTotalBanks = 256;

        public required int DataBanks { get; init; }
        public required int TotalBanks { get; init; }

        /// <summary>
        /// Whether a bank is reserved for --image PNG data (see
        /// NSF2NES.Core/ImageIncGenerator.cs) - true whenever NSF2NES.Cli's
        /// --image flag was passed for this build.
        /// </summary>
        public required bool HasImageBank { get; init; }

        /// <summary>Whether a bank is reserved for the track title table (TITLESBANK, see Generate).</summary>
        public required bool HasTitlesBank { get; init; }

        /// <summary>Physical bank always reserved for the player's own code - the true last bank of the ROM, whatever size it ends up being.</summary>
        public int DriverBankIndex => TotalBanks - 1;

        /// <summary>
        /// Physical bank reserved for --image PNG data (IMAGEBANK/IMAGEDATA,
        /// see Generate below) when HasImageBank - the bank immediately
        /// before the driver's own. Meaningless (and not actually reserved
        /// in the .cfg) when !HasImageBank.
        /// </summary>
        public int ImageBankIndex => TotalBanks - 2;

        /// <summary>
        /// Physical bank for the image's sprite layer (IMAGESPRBANK/IMAGESPRDATA: sprite
        /// CHR, sprite palette, OAM) when HasImageBank - right before ImageBankIndex. Its own
        /// bank because the background data alone nearly fills ImageBankIndex.
        /// </summary>
        public int ImageSprBankIndex => TotalBanks - 3;

        /// <summary>
        /// Physical bank for the track title table when HasTitlesBank - right
        /// before the image banks (or the driver's, without an image).
        /// </summary>
        public int TitlesBankIndex => TotalBanks - ReservedBanks(HasImageBank, HasTitlesBank);

        /// <summary>iNES header PRG-ROM-size byte (16KB units).</summary>
        public int PrgRomUnits => TotalBanks / BanksPerPrgRomUnit;

        /// <summary>
        /// TotalBanks must be a power of two. Real Mapper 31 hardware (and
        /// emulators modeling it) initializes register 7 ($5FFF, the slot 7
        /// / $F000-$FFFF bank select) to the literal value $FF at power-on -
        /// not "the last bank of however big this ROM is" - before any of
        /// our own code has a chance to run mapper31_init and fix it up. $FF
        /// is 255, all-ones in binary, so whatever bank that resolves to
        /// physically (mod TotalBanks, or masked against TotalBanks-1 -
        /// implementations vary) only lands on our driver's own bank
        /// (TotalBanks-1) if TotalBanks is a power of two: for any such N,
        /// 255 mod N and 255 AND (N-1) are both N-1, since 255's low bits
        /// are all 1s. For a non-power-of-two size, $FF could resolve to an
        /// arbitrary NSF data bank instead, which crashes at the very first
        /// instruction fetch (no valid reset vector there) - see README.md
        /// "Mapper 31: driver code must live at $F000".
        /// </summary>
        /// <param name="hasImage">
        /// Reserves a second bank (ImageBankIndex, right before the driver's
        /// own) for --image PNG data when true - see Generate. Costs nothing
        /// for most NSFs (the power-of-two rounding already leaves slack),
        /// but can occasionally force one extra doubling of PRG-ROM size for
        /// an NSF whose data lands exactly on a power-of-two boundary.
        /// </param>
        /// <param name="hasTitles">Reserves one more bank for the track title table.</param>
        public static BankLayout Compute(int pad, long nsfDataLength, bool hasImage, bool hasTitles = false)
        {
            long paddedLength = pad + nsfDataLength;
            int dataBanks = (int)((paddedLength + BankSize - 1) / BankSize);
            int reservedBanks = ReservedBanks(hasImage, hasTitles);
            int rawTotalBanks = Math.Max(dataBanks + reservedBanks, MinTotalBanks);
            int totalBanks = NextPowerOfTwo(rawTotalBanks);

            if (totalBanks > MaxTotalBanks)
            {
                throw new NotSupportedException(
                    $"NSF data needs {totalBanks} 4KB banks, which exceeds the " +
                    $"{MaxTotalBanks}-bank (1MB) limit Mapper 31's single-byte " +
                    "bankswitch registers ($5FF8-$5FFF) can address.");
            }

            return new BankLayout
            {
                DataBanks = dataBanks, TotalBanks = totalBanks, HasImageBank = hasImage, HasTitlesBank = hasTitles,
            };
        }

        /// <summary>Driver bank, plus the image's background and sprite banks and the title bank if any.</summary>
        public static int ReservedBanks(bool hasImage, bool hasTitles = false) => 1 + (hasImage ? 2 : 0) + (hasTitles ? 1 : 0);

        private static int NextPowerOfTwo(int value)
        {
            int power = 1;
            while (power < value)
            {
                power *= 2;
            }

            return power;
        }
    }

    /// <param name="pad">Load-address padding - see <see cref="SongIncGenerator.PadLength"/>.</param>
    /// <param name="nsfDataLength">Length of the NSF file's data past its 128-byte header.</param>
    /// <param name="hasImage">See <see cref="BankLayout.Compute"/> - must match the value passed to <see cref="SongIncGenerator.Generate"/> for the same build, so both agree on TotalBanks/bank indices.</param>
    /// <param name="apuCapture">When enabled, adds the APURAM area and APUSHIM segment for its shims.</param>
    /// <param name="hasTitles">Adds TITLESBANK for the track title table - must match <see cref="SongText.HasTrackTitles"/> for the same build.</param>
    /// <param name="ram">Player RAM placement; null = <see cref="PlayerRamLayout.Default"/>.</param>
    public static string Generate(
        int pad, long nsfDataLength, bool hasImage, ApuCapturePlan? apuCapture = null, bool hasTitles = false,
        PlayerRamLayout? ram = null)
    {
        bool capture = apuCapture is { Enabled: true };
        ram ??= PlayerRamLayout.Default(FixedRamSize);
        BankLayout layout = BankLayout.Compute(pad, nsfDataLength, hasImage, hasTitles);
        int reservedBanks = BankLayout.ReservedBanks(hasImage, hasTitles);
        int prgDataSize = (layout.TotalBanks - reservedBanks) * BankLayout.BankSize;

        var sb = new StringBuilder();
        sb.AppendLine("# Generated by NSF2NES.Cli - do not edit by hand.");
        sb.AppendLine("#");
        sb.AppendLine("# ld65 linker config for the Mapper 31 (NSF) target, sized for this NSF's");
        sb.AppendLine("# data. Memory areas are written to the output file in the order declared");
        sb.AppendLine("# below:");
        sb.AppendLine("#");
        sb.AppendLine("#  - PRG holds NSFDATA only. Its declared \"start\" ($8000) is never used to");
        sb.AppendLine("#    take an address (NSFDATA exports no symbols), so it can safely be much");
        sb.AppendLine("#    larger than the 16-bit address space without ld65 range errors.");
        if (hasTitles)
        {
            sb.AppendLine("#  - TITLESBANK holds TITLES (the track title table), anchored at $E000 and read");
            sb.AppendLine("#    through register 6 by core/song.s's draw_track_title (NSF_TITLES_BANK).");
        }
        if (hasImage)
        {
            sb.AppendLine("#  - IMAGEBANK holds IMAGEDATA (the --image PNG's background CHR/nametable/palette -");
            sb.AppendLine("#    see NSF2NES.Core/ImageIncGenerator.cs), genuinely anchored at $E000: this");
            sb.AppendLine("#    data is read through Mapper 31 bank-select register 6 ($5FFE), which");
            sb.AppendLine("#    core/ppu.s's upload_image temporarily points at this bank (NSF_IMAGE_BANK,");
            sb.AppendLine("#    song.inc) before reading it and restores immediately after - see");
            sb.AppendLine("#    upload_image's own comments. It's the second-to-last physical bank,");
            sb.AppendLine("#    right before the driver's own (LAST), so its bank number is always");
            sb.AppendLine("#    TotalBanks-2 regardless of how large NSFDATA is.");
            sb.AppendLine("#  - IMAGESPRBANK holds IMAGESPRDATA (the image's sprite CHR/palette/OAM),");
            sb.AppendLine("#    also anchored at $E000 and read the same way, at TotalBanks-3. It also");
            sb.AppendLine("#    holds the load images of RAMCODE/APUSHIM, copied to RAM once at boot");
            sb.AppendLine("#    (core/main.s), to keep LAST's space for code.");
        }
        sb.AppendLine("#  - LAST holds CODE + VECTORS, genuinely anchored at $F000: this is the other");
        sb.AppendLine("#    memory area whose addresses are real (JMP/JSR/.addr all resolve within");
        sb.AppendLine("#    it), and it always ends up as the physical last bank of the ROM, which");
        sb.AppendLine("#    is what Mapper 31 hardware maps into CPU slot 7 ($F000-$FFFF) at");
        sb.AppendLine("#    power-on - see README.md \"Mapper 31: driver code must live at $F000\".");
        sb.AppendLine("#");
        sb.AppendLine("# RAM (no file backing) holds RAMCODE: the Init/Play call trampoline. It runs");
        sb.AppendLine("# from RAM, not from whichever ROM bank happens to be in slot 7, because it's");
        sb.AppendLine("# the one piece of our own code that must still be reachable via JSR/RTS at the");
        sb.AppendLine("# moment slot 7 is switched away to the NSF's own bank for an Init/Play call -");
        sb.AppendLine("# see core/main.s and README.md \"Mapper 31: driver code must live at $F000\".");
        sb.AppendLine("# RAM also holds BSS (the player's own state). The player RAM block is the");
        sb.AppendLine("# APU register shadow (APU_SHADOW, song.inc), then RAM, then APURAM, placed");
        sb.AppendLine("# where the song doesn't touch RAM (NSF2NES.Core/PlayerRam.cs). ZP holds the");
        sb.AppendLine("# only zero-page variables, the string/copy pointers.");
        if (capture)
        {
            sb.AppendLine("# APURAM holds APUSHIM: the APU store shims the patched NSF code JSRs to -");
            sb.AppendLine("# see NSF2NES.Core/ApuCapture/ApuWritePatcher.cs.");
        }
        sb.AppendLine("#");
        sb.AppendLine($"# NSF data needs {layout.DataBanks} bank(s); the physical ROM is " +
            $"{layout.TotalBanks} bank(s) ({layout.PrgRomUnits} x 16KB) after rounding up to a");
        sb.AppendLine("# power of two (required so register 7's real $FF power-on default lands on");
        sb.AppendLine($"# the driver's own bank - see BankLayout) and the original 32KB floor" +
            (hasImage ? "," : "."));
        if (hasImage)
        {
            sb.AppendLine("# plus two banks reserved for --image PNG data (BankLayout.Compute, hasImage).");
        }
        sb.AppendLine();
        sb.AppendLine("MEMORY {");
        sb.AppendLine($"    ZP:     start = ${ram.ZpBase:X4}, size = ${PlayerRamLayout.ZpSize:X4}, type = rw, file = \"\";");
        sb.AppendLine($"    RAM:    start = ${ram.RamBase + ShadowSize:X4}, size = ${RamSize:X4}, type = rw, file = \"\";");
        if (capture)
        {
            sb.AppendLine($"    APURAM: start = ${apuCapture!.ShimRamStart:X4}, size = ${apuCapture.ShimRamSize:X4}, type = rw, file = \"\";");
        }
        sb.AppendLine("    HEADER: start = $0000, size = $0010, file = %O, fill = yes;");
        sb.AppendLine($"    PRG:    start = $8000, size = ${prgDataSize:X}, file = %O, fill = yes;");
        if (hasTitles)
        {
            sb.AppendLine("    TITLESBANK: start = $E000, size = $1000, file = %O, fill = yes;");
        }
        if (hasImage)
        {
            sb.AppendLine("    IMAGESPRBANK: start = $E000, size = $1000, file = %O, fill = yes;");
            sb.AppendLine("    IMAGEBANK: start = $E000, size = $1000, file = %O, fill = yes;");
        }
        sb.AppendLine("    LAST:   start = $F000, size = $1000, file = %O, fill = yes;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("SEGMENTS {");
        sb.AppendLine("    ZEROPAGE: load = ZP,                    type = zp;");
        sb.AppendLine("    HEADER:   load = HEADER,                type = ro;");
        sb.AppendLine("    NSFDATA:  load = PRG,                    type = ro;");
        if (hasTitles)
        {
            sb.AppendLine("    TITLES:   load = TITLESBANK, start = $E000, type = ro;");
        }
        if (hasImage)
        {
            sb.AppendLine("    IMAGESPRDATA: load = IMAGESPRBANK, start = $E000, type = ro;");
            sb.AppendLine("    IMAGEDATA: load = IMAGEBANK, start = $E000, type = ro;");
        }
        sb.AppendLine("    CODE:     load = LAST, start = $F000,    type = ro;");
        string ramLoad = hasImage ? "IMAGESPRBANK" : "LAST";
        sb.AppendLine($"    RAMCODE:  load = {ramLoad}, run = RAM,        type = rw, define = yes;");
        sb.AppendLine("    BSS:      load = RAM,                    type = bss;");
        if (capture)
        {
            sb.AppendLine($"    APUSHIM:  load = {ramLoad}, run = APURAM,     type = rw, define = yes;");
        }
        sb.AppendLine("    VECTORS:  load = LAST, start = $FFFA,    type = ro;");
        sb.AppendLine("}");

        return sb.ToString();
    }
}
