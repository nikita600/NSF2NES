using System.Text;
using NSF2NES.Png2Chr;

namespace NSF2NES.Core;

/// <summary>
/// Converts an optional 128x128 PNG into the two ca65 sources
/// <c>nes_player/res/image.inc</c> / <c>nes_player/res/image.s</c> that
/// <c>nes_player/core/ppu.s</c> (<c>upload_image</c>) uploads at boot -
/// see README.md "How it works" and Mapper31RomBuilder.
///
/// The image sits near-centered on the screen (rows 7-22, columns 8-23 -
/// see IMAGE_ROW/IMAGE_COL below and in ppu.s). Text lives entirely outside
/// those rows (song.s: song/artist/copyright top-left in rows 1/3/5,
/// TRACK/TIME bottom-center in rows 26/28, all with a 1-tile screen-edge
/// margin), so there's no text/image collision risk regardless of NSF header
/// field length.
///
/// Converted via <see cref="NSF2NES.Png2Chr.Converter"/> (the png2chr
/// PNG-to-CHR tool, ported into this solution as a library) in its normal
/// two-layer mode - background tiles PLUS a sprite layer painted on top
/// wherever the background alone can't hit the target color, exactly like
/// png2chr's own full-screen conversion (see nsf_converter/NSF2NES.Png2Chr/README.md
/// "How it works"). Background and sprite palettes live in entirely
/// separate PPU palette RAM ($3F00-$3F0F vs $3F10-$3F1F); the background
/// side shares its palette 0 with the font (see TextPalette), sprites get
/// all 4 palettes to themselves.
///
/// Unlike the old 64x64 image, this data does NOT live in core/ppu.s's own
/// fixed 4KB ROM bank (where it would have to compete with the player's own
/// code for space) - it gets its own dedicated 4KB bank instead (IMAGEBANK/
/// IMAGEDATA, see Mapper31CfgGenerator.Generate hasImage), reached at
/// runtime through Mapper 31 bank-select register 6 ($5FFE, CPU slot
/// $E000-$EFFF - see NSF_IMAGE_BANK, SongIncGenerator.cs, and
/// core/ppu.s upload_image, which does the actual bankswitch-read-restore).
/// That's what makes ImageBgTileLimit's 192 - the full pattern-table ceiling
/// after the font - actually reachable, unlike the old design where the ROM
/// byte budget (not the pattern table) was the binding constraint.
/// </summary>
public static class ImageIncGenerator
{
    public const int ImageTilesW = 16;
    public const int ImageTilesH = 16;

    /// <summary>Screen position (in tiles) - must match IMAGE_ROW/IMAGE_COL in core/ppu.s exactly (sprite OAM coordinates are computed here in C#, not derived at assembly time, and BuildAttributes' per-block palette data assumes upload_image's attribute read-modify-write loop is using the same origin). ImageRow=7 is deliberately odd - see the matching comment on IMAGE_ROW in ppu.s for the resulting top-row palette-sharing artifact this accepts.</summary>
    public const int ImageRow = 7;
    public const int ImageCol = 8;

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
    /// Background palette 0 is the text palette (core/ppu.s setup_palette):
    /// the four NES grays, font drawn in color 3 (white). The image may use it
    /// too, as a fixed palette png2chr can assign blocks to but never refits;
    /// palettes 1-3 are fitted freely. Order must match setup_palette.
    /// </summary>
    public static readonly int[] TextPalette = [0x00, 0x10, 0x30];
    public const int ImageBgPalettes = 4;
    public const int ImageSprPalettes = 4;

    /// <summary>
    /// The image has 256 cells (16x16 tiles), but the pattern table only has
    /// 192 slots free after the font (256 - FontTileCount) - the true ceiling,
    /// now that CHR data lives in its own dedicated bank (see the type doc
    /// comment) instead of competing with the player's own code for space.
    /// At 192 of 256 cells getting a unique tile, most images still see some
    /// reuse, but far less than the old 64-of-256 ratio.
    /// </summary>
    public const int ImageBgTileLimit = 256 - FontTileCount;

    /// <summary>
    /// The dedicated image bank is a fixed 4096 bytes (IMAGEBANK,
    /// Mapper31CfgGenerator.Generate); with ImageBgTileLimit maxed at 192
    /// tiles (3072 bytes) plus the other fixed-size tables it holds
    /// (nametable 256B, attributes 64B - one raw byte per 2x2-tile block,
    /// see BuildAttributes - bg palette 11B, sprite palette 15B, OAM 256B =
    /// 602B), there's room for exactly one more 256-byte CHR page
    /// (16 tiles) before the bank overflows - verified against the worst
    /// case (a maximally noisy source image that defeats png2chr's tile
    /// dedup entirely, so both layers hit their limits simultaneously).
    /// Nowhere near png2chr's hardware default (64, the OAM-wide budget for
    /// a whole screen), but this is a 128x128px centered image, not a full
    /// screen - real source art needs nowhere near that many corrective
    /// sprites in practice (png2chr only spends one where the background
    /// layer's own error there exceeds --min-gain).
    /// </summary>
    public const int ImageMaxSprites = 16;

    /// <summary>Must match the screen's universal background color (core/ppu.s setup_palette: $0F, black) - <c>$3F00</c> is shared by every background AND sprite palette on real hardware, so the image can't pick its own.</summary>
    public const int SharedBackdrop = 0x0F;

    public readonly record struct Sources(string Inc, string Data);

    /// <summary>png2chr options for the menu image; the GUI preview uses the same ones.</summary>
    public static Options BuildOptions(string pngPath, ImageSettings settings) => new()
    {
        Input = pngPath,
        TilesW = ImageTilesW,
        TilesH = ImageTilesH,
        Fit = "stretch",
        BgPalettes = ImageBgPalettes,
        FixedBgPalettes = [TextPalette],
        SprPalettes = ImageSprPalettes,
        MaxSprites = ImageMaxSprites,
        BgTileLimit = ImageBgTileLimit,
        Backdrop = SharedBackdrop,
        Grayscale = settings.Grayscale,
        TintHues = settings.TintHues,
        Dither = settings.Dither,
        DitherStrength = settings.DitherStrength,
    };

    public static Sources Generate(string? pngPath, ImageSettings? settings = null)
    {
        if (pngPath is null)
        {
            return new Sources(RenderInc(bgTileCount: 0, bgChrPages: 0, sprChrPages: 0), RenderEmptyData());
        }

        Options options = BuildOptions(pngPath, settings ?? ImageSettings.Color);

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
    /// One raw palette value (0-3, not bit-packed) per 16x16px block (2x2
    /// tiles) - the finest granularity NES attribute hardware supports.
    /// Palette 0 is the fixed text palette (TextPalette). Emitted row-major (block (0,0), (0,1),
    /// ..., (0,7), (1,0), ...) across the image's 8x8 grid of blocks
    /// (BlockW/BlockH, always 8 for a 16x16-tile image).
    ///
    /// Unlike the old version of this method, this does NOT pre-pack blocks
    /// into hardware attribute bytes (4 blocks -> 1 byte, 4x4-tile cells):
    /// that packing assumed each of the image's cells maps 1:1 onto a real
    /// attribute-table cell, true only when ImageRow/ImageCol are multiples
    /// of 4. With ImageRow now 7 (odd - see its own comment), a block's
    /// hardware attribute byte depends on where it lands on the *screen*,
    /// not just its position within the image, and different blocks in the
    /// same packed byte here could need different real bytes - so
    /// upload_image (ppu.s) works from this raw one-value-per-block form
    /// instead and does the packing itself, per block, against whatever
    /// hardware byte that block's screen position actually resolves to
    /// (read-modify-write, since that byte may be shared with non-image
    /// content).
    /// </summary>
    private static byte[] BuildAttributes(ConvertResult result)
    {
        var attr = new byte[result.BlockH * result.BlockW];
        for (int by = 0; by < result.BlockH; by++)
        {
            for (int bx = 0; bx < result.BlockW; bx++)
            {
                int pal = result.BlkAssign[by * result.BlockW + bx];
                attr[by * result.BlockW + bx] = (byte)pal;
            }
        }
        return attr;
    }

    /// <summary>
    /// 11-byte burst for upload_image (ppu.s) to write starting at $3F05,
    /// covering PPU background palettes 1-3 (3 colors each; palette 0 is the
    /// fixed TextPalette, already written by setup_palette) in one
    /// contiguous PPUDATA loop - the byte at each palette's own $3Fx0 slot is
    /// a color-0 mirror of the universal backdrop ($3F00, see setup_palette)
    /// that hardware never reads for rendering, so the 2 filler bytes this
    /// leaves at $3F08/$3F0C are harmless.
    /// </summary>
    private static byte[] BuildBgPalette(ConvertResult result)
    {
        var pal = new byte[11];
        int w = 0;
        for (int p = 1; p < result.BgPals.Length; p++)
        {
            if (p > 1)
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
    /// share palette 0 with anything - $3F10-$3F1F is entirely separate PPU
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
    /// layout, same as NSF2NES.Png2Chr/Conversion/Writer.cs's oam.bin), uploaded
    /// directly via $2003/$2004 (no DMA - the image is static, loaded once
    /// at boot, so there's no per-frame reason to want DMA's speed). Unused
    /// entries are $FF (y=$FF is off the bottom of the visible 240-line
    /// screen - the standard "hide this sprite" convention), and sprite
    /// coordinates are offset by the image's own screen position
    /// (ImageRow/ImageCol) since png2chr computes them in the image's local
    /// 0-127px space.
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
        sb.AppendLine("; PNG -> NES background+sprite tiles via NSF2NES.Png2Chr (png2chr), uploaded");
        sb.AppendLine("; by core/ppu.s (upload_image) centered on the menu screen.");
        sb.AppendLine(";");
        sb.AppendLine("; IMAGEDATA, not CODE: this lives in its own dedicated ROM bank (IMAGEBANK,");
        sb.AppendLine("; Mapper31CfgGenerator.Generate), reached at runtime through Mapper 31");
        sb.AppendLine("; bank-select register 6 - see upload_image (ppu.s) and NSF_IMAGE_BANK");
        sb.AppendLine("; (SongIncGenerator.cs).");
        sb.AppendLine();
        sb.AppendLine(".export image_chr, image_nt, image_attr, image_pal");
        sb.AppendLine(".export image_spr_chr, image_spr_pal, image_oam");
        sb.AppendLine();
        sb.AppendLine(".segment \"IMAGEDATA\"");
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
