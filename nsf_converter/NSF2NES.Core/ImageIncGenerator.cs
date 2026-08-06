using System.Text;
using NSF2NES.Nes2Bpp;

namespace NSF2NES.Core;

/// <summary>
/// Converts an optional 64x64 PNG into the two ca65 sources
/// <c>nes_player/res/image.inc</c> / <c>nes_player/res/image.s</c> that
/// <c>nes_player/core/ppu.s</c> (<c>upload_image</c>) uploads at boot -
/// see README.md "How it works" and Mapper31RomBuilder.
///
/// The image is placed on the right side, vertically centered (rows 12-19,
/// columns 20-27 - see IMAGE_ROW/IMAGE_COL below and in ppu.s). This
/// overlaps the rows core/song.s uses for artist/copyright/track text (12,
/// 14, 17 - TEXT_COL=2), just at different columns (2-19 vs 20-27), so it's
/// only collision-free as long as those NSF header fields don't run past
/// column 19.
///
/// Converted via <see cref="NSF2NES.Nes2Bpp.Converter"/> (the nes2bpp
/// PNG-to-CHR tool, ported into this solution as a library) in its normal
/// two-layer mode - background tiles PLUS a sprite layer painted on top
/// wherever the background alone can't hit the target color, exactly like
/// nes2bpp's own full-screen conversion (see nsf_converter/NSF2NES.Nes2Bpp/README.md
/// "Как это работает"). Background and sprite palettes live in entirely
/// separate PPU palette RAM ($3F00-$3F0F vs $3F10-$3F1F), so only the
/// background side needs to give up a palette to the font (see
/// ImagePaletteBase) - sprites get the full 4-palette budget. Total color
/// budget: 1 shared backdrop + 3 bg palettes x 3 colors + 4 sprite palettes
/// x 3 colors = up to 22 colors, close to nes2bpp's usual 25 (13 bg + 12
/// sprite) full-screen ceiling.
/// </summary>
public static class ImageIncGenerator
{
    public const int ImageTilesW = 8;
    public const int ImageTilesH = 8;

    /// <summary>Screen position (in tiles) - must match IMAGE_ROW/IMAGE_COL in core/ppu.s exactly (sprite OAM coordinates are computed here in C#, not derived at assembly time). ImageRow must stay a multiple of 4 - see the matching comment on IMAGE_ROW in ppu.s for why.</summary>
    public const int ImageRow = 12;
    public const int ImageCol = 20;

    /// <summary>
    /// Pattern table tiles 0-63 are the font (see res/font.inc FONT_SIZE),
    /// uploaded first at boot - the image's background tiles are placed
    /// right after it, so it must never touch that reserved range. Sprite
    /// tiles don't need this offset: they live in the PPU's other pattern
    /// table (PPUCTRL bit 3 selects $1000 for sprites - see ppu.s
    /// enable_rendering), which nothing else in this player uses.
    /// </summary>
    public const int FontTileCount = 64;

    /// <summary>
    /// Background palette 0 stays the font's black/white (core/ppu.s
    /// setup_palette) - the image's background layer gets its own palettes
    /// starting at 1, up to the hardware's max of 3 (palettes 1-3). The
    /// sprite layer has no such reservation (see the type doc comment).
    /// </summary>
    public const int ImagePaletteBase = 1;
    public const int ImageBgPalettes = 4 - ImagePaletteBase;
    public const int ImageSprPalettes = 4;

    /// <summary>
    /// nes2bpp's hardware default (64) is the OAM-wide budget for a whole
    /// screen; capped lower here because upload_image's CHR data has to fit
    /// in core/ppu.s's own ROM bank alongside all the player's code (the
    /// Mapper 31 driver bank is a fixed 4KB, see README.md "Mapper 31:
    /// driver code must live at $F000") - 64 background tiles (worst case,
    /// always reachable since the image is exactly 64 cells) plus 64 sprite
    /// tiles (worst case, adversarial/very noisy source images) overflowed
    /// that bank by a couple hundred bytes in testing. Halving the sprite
    /// budget comfortably clears it even in that worst case, and this is a
    /// 64x64px corner image, not a full screen - real source art needs
    /// nowhere near 64 corrective sprites in practice (nes2bpp only spends
    /// one where the background layer's own error there exceeds --min-gain).
    /// </summary>
    public const int ImageMaxSprites = 32;

    /// <summary>Must match the screen's universal background color (core/ppu.s setup_palette: $0F, black) - <c>$3F00</c> is shared by every background AND sprite palette on real hardware, so the image can't pick its own.</summary>
    public const int SharedBackdrop = 0x0F;

    public readonly record struct Sources(string Inc, string Data);

    public static Sources Generate(string? pngPath)
    {
        if (pngPath is null)
        {
            return new Sources(RenderInc(bgTileCount: 0, bgChrPages: 0, sprChrPages: 0), RenderEmptyData());
        }

        var options = new Options
        {
            Input = pngPath,
            TilesW = ImageTilesW,
            TilesH = ImageTilesH,
            Fit = "stretch",
            BgPalettes = ImageBgPalettes,
            SprPalettes = ImageSprPalettes,
            MaxSprites = ImageMaxSprites,
            BgTileLimit = 256 - FontTileCount,
            Backdrop = SharedBackdrop,
        };

        ConvertResult result;
        try
        {
            result = Converter.Run(options);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new InvalidOperationException($"Failed to convert image '{pngPath}': {ex.Message}", ex);
        }

        List<byte> bgChr = PackPadded(result.BgTiles);
        List<byte> sprChr = PackPadded(result.SprTiles);

        var nametable = new byte[ImageTilesW * ImageTilesH];
        for (int i = 0; i < nametable.Length; i++)
        {
            nametable[i] = (byte)(FontTileCount + result.BgMap[i]);
        }

        byte[] attributes = BuildAttributes(result);
        byte[] bgPalette = BuildBgPalette(result);
        byte[] sprPalette = BuildSprPalette(result);
        byte[] oam = BuildOam(result);

        string inc = RenderInc(result.BgTiles.Length, bgChr.Count / 256, sprChr.Count / 256);
        string data = RenderData(bgChr, nametable, attributes, bgPalette, sprChr, sprPalette, oam);
        return new Sources(inc, data);
    }

    private static List<byte> PackPadded(byte[][] tiles)
    {
        var packed = new List<byte>();
        foreach (byte[] tile in tiles)
        {
            packed.AddRange(Writer.PackTile(tile));
        }

        int pages = (packed.Count + 255) / 256;
        while (packed.Count < pages * 256)
        {
            packed.Add(0);
        }
        return packed;
    }

    /// <summary>
    /// One attribute byte per 32x32px cell (4x4 tiles), packing four 16x16px
    /// quadrants (2x2 tiles) at 2 bits each - the same convention
    /// NSF2NES.Nes2Bpp/Writer.cs uses for the full-screen case, restricted
    /// here to the image's own 2x2 cells (BlockW/BlockH are always 4 for an
    /// 8x8-tile image) and offset by ImagePaletteBase so the image never
    /// picks background palette 0 (reserved for text).
    /// </summary>
    private static byte[] BuildAttributes(ConvertResult result)
    {
        var attr = new byte[4];
        (int dy, int dx)[] quadrants = [(0, 0), (0, 1), (1, 0), (1, 1)];
        for (int ay = 0; ay < 2; ay++)
        {
            for (int ax = 0; ax < 2; ax++)
            {
                int v = 0;
                for (int q = 0; q < 4; q++)
                {
                    int by = ay * 2 + quadrants[q].dy;
                    int bx = ax * 2 + quadrants[q].dx;
                    int pal = result.BlkAssign[by * result.BlockW + bx];
                    v |= (ImagePaletteBase + pal) << (q * 2);
                }
                attr[ay * 2 + ax] = (byte)v;
            }
        }
        return attr;
    }

    /// <summary>
    /// 11-byte burst for upload_image (ppu.s) to write starting at $3F05,
    /// covering PPU background palettes 1-3 (3 colors each) in one
    /// contiguous PPUDATA loop - the byte at each palette's own $3Fx0 slot is
    /// a color-0 mirror of the universal backdrop ($3F00, see setup_palette)
    /// that hardware never reads for rendering, so the 2 filler bytes this
    /// leaves at $3F08/$3F0C are harmless.
    /// </summary>
    private static byte[] BuildBgPalette(ConvertResult result)
    {
        var pal = new byte[11];
        int w = 0;
        for (int p = 0; p < result.BgPals.Length; p++)
        {
            if (p > 0)
            {
                pal[w++] = 0;
            }
            foreach (int c in result.BgPals[p])
            {
                pal[w++] = (byte)NesPalette.Usable[c];
            }
        }
        return pal;
    }

    /// <summary>
    /// 15-byte burst for upload_image to write starting at $3F11, covering
    /// all four sprite palettes (unlike the background side, sprites don't
    /// give up palette 0 to anything - $3F10-$3F1F is entirely separate PPU
    /// palette RAM from the background's $3F00-$3F0F). Same mirror-skipping
    /// shape as BuildBgPalette, just one palette wider.
    /// </summary>
    private static byte[] BuildSprPalette(ConvertResult result)
    {
        var pal = new byte[15];
        int w = 0;
        for (int p = 0; p < ImageSprPalettes; p++)
        {
            if (p > 0)
            {
                pal[w++] = 0;
            }
            for (int k = 0; k < 3; k++)
            {
                pal[w++] = p < result.SprPalettes.Count ? (byte)NesPalette.Usable[result.SprPalettes[p][k]] : (byte)0x0F;
            }
        }
        return pal;
    }

    /// <summary>
    /// 256-byte OAM shadow (y-1, tile, attr, x - the standard hardware OAM
    /// layout, same as NSF2NES.Nes2Bpp/Writer.cs's oam.bin), uploaded
    /// directly via $2003/$2004 (no DMA - the image is static, loaded once
    /// at boot, so there's no per-frame reason to want DMA's speed). Unused
    /// entries are $FF (y=$FF is off the bottom of the visible 240-line
    /// screen - the standard "hide this sprite" convention), and sprite
    /// coordinates are offset by the image's own screen position
    /// (ImageRow/ImageCol) since nes2bpp computes them in the image's local
    /// 0-63px space.
    /// </summary>
    private static byte[] BuildOam(ConvertResult result)
    {
        var oam = new byte[256];
        Array.Fill(oam, (byte)0xFF);
        for (int k = 0; k < result.Oam.Count && k < 64; k++)
        {
            (int y, int x, int pal) = result.Oam[k];
            int screenY = y + ImageRow * 8;
            int screenX = x + ImageCol * 8;
            oam[k * 4] = (byte)Math.Max(0, screenY - 1);
            oam[k * 4 + 1] = (byte)(result.SprMap[k] & 0xFF);
            oam[k * 4 + 2] = (byte)(pal & 3);
            oam[k * 4 + 3] = (byte)(screenX & 0xFF);
        }
        return oam;
    }

    private static string RenderInc(int bgTileCount, int bgChrPages, int sprChrPages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli (NSF2NES.Core/ImageIncGenerator.cs) - do not edit by hand.");
        sb.AppendLine("; See image.s for the actual data and core/ppu.s (upload_image) for the loader.");
        sb.AppendLine();
        sb.AppendLine($"IMAGE_TILE_COUNT = {bgTileCount}");
        sb.AppendLine($"IMAGE_CHR_PAGES  = {bgChrPages}");
        sb.AppendLine($"IMAGE_SPR_CHR_PAGES = {sprChrPages}");
        sb.AppendLine();
        sb.AppendLine(".import image_chr, image_nt, image_attr, image_pal");
        sb.AppendLine(".import image_spr_chr, image_spr_pal, image_oam");
        return sb.ToString();
    }

    private static string RenderEmptyData()
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli (NSF2NES.Core/ImageIncGenerator.cs) - do not edit by hand.");
        sb.AppendLine("; No --image was supplied for this build - upload_image (ppu.s) is a no-op");
        sb.AppendLine("; (IMAGE_TILE_COUNT = 0), so these placeholder bytes are never read.");
        sb.AppendLine();
        sb.AppendLine(".export image_chr, image_nt, image_attr, image_pal");
        sb.AppendLine(".export image_spr_chr, image_spr_pal, image_oam");
        sb.AppendLine();
        sb.AppendLine(".segment \"CODE\"");
        sb.AppendLine("image_chr:      .byte 0");
        sb.AppendLine("image_nt:       .byte 0");
        sb.AppendLine("image_attr:     .byte 0");
        sb.AppendLine("image_pal:      .byte 0");
        sb.AppendLine("image_spr_chr:  .byte 0");
        sb.AppendLine("image_spr_pal:  .byte 0");
        sb.AppendLine("image_oam:      .byte 0");
        return sb.ToString();
    }

    private static string RenderData(
        List<byte> bgChr, byte[] nametable, byte[] attributes, byte[] bgPalette,
        List<byte> sprChr, byte[] sprPalette, byte[] oam)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli (NSF2NES.Core/ImageIncGenerator.cs) - do not edit by hand.");
        sb.AppendLine("; PNG -> NES background+sprite tiles via NSF2NES.Nes2Bpp (nes_2bpp), uploaded");
        sb.AppendLine("; by core/ppu.s (upload_image) into the top-right corner of the menu screen.");
        sb.AppendLine();
        sb.AppendLine(".export image_chr, image_nt, image_attr, image_pal");
        sb.AppendLine(".export image_spr_chr, image_spr_pal, image_oam");
        sb.AppendLine();
        sb.AppendLine(".segment \"CODE\"");
        sb.AppendLine("image_chr:");
        AppendBytes(sb, bgChr);
        sb.AppendLine("image_nt:");
        AppendBytes(sb, nametable);
        sb.AppendLine("image_attr:");
        AppendBytes(sb, attributes);
        sb.AppendLine("image_pal:");
        AppendBytes(sb, bgPalette);
        sb.AppendLine("image_spr_chr:");
        AppendBytes(sb, sprChr.Count > 0 ? sprChr : [0]);
        sb.AppendLine("image_spr_pal:");
        AppendBytes(sb, sprPalette);
        sb.AppendLine("image_oam:");
        AppendBytes(sb, oam);
        return sb.ToString();
    }

    private static void AppendBytes(StringBuilder sb, IReadOnlyList<byte> bytes)
    {
        for (int i = 0; i < bytes.Count; i += 16)
        {
            int count = Math.Min(16, bytes.Count - i);
            var line = new string[count];
            for (int j = 0; j < count; j++)
            {
                line[j] = $"${bytes[i + j]:X2}";
            }
            sb.AppendLine($"    .byte {string.Join(", ", line)}");
        }
    }
}
