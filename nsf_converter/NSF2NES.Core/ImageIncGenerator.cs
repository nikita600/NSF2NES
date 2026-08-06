using System.Text;
using NSF2NES.Nes2Bpp;

namespace NSF2NES.Core;

/// <summary>
/// Converts an optional 64x64 PNG into the two ca65 sources
/// <c>nes_player/res/image.inc</c> / <c>nes_player/res/image.s</c> that
/// <c>nes_player/core/ppu.s</c> (<c>upload_image</c>) uploads at boot -
/// see README.md "How it works" and Mapper31RomBuilder.
///
/// The image is placed in the top-right corner of the screen (rows 0-7,
/// columns 24-31 - see IMAGE_ROW/IMAGE_COL in ppu.s), entirely outside the
/// rows core/song.s uses for song/artist/copyright/track text (rows 10-19),
/// so it never collides with NSF header text regardless of how long that
/// text is. Converted via <see cref="NSF2NES.Nes2Bpp.Converter"/> (the
/// nes2bpp PNG-to-CHR tool, ported into this solution as a library) in
/// background-only mode - the player never initializes OAM/sprites (see
/// ppu.s enable_rendering).
/// </summary>
public static class ImageIncGenerator
{
    public const int ImageTilesW = 8;
    public const int ImageTilesH = 8;

    /// <summary>
    /// Pattern table tiles 0-63 are the font (see res/font.inc FONT_SIZE),
    /// uploaded first at boot - the image's tiles are placed right after it,
    /// so it must never touch that reserved range.
    /// </summary>
    public const int FontTileCount = 64;

    /// <summary>
    /// Background palette 0 stays the font's black/white (core/ppu.s
    /// setup_palette) - the image gets its own palettes starting at 1, up to
    /// the hardware's max of 3 (palettes 1-3).
    /// </summary>
    public const int ImagePaletteBase = 1;
    public const int ImageBgPalettes = 4 - ImagePaletteBase;

    /// <summary>Must match the screen's universal background color (core/ppu.s setup_palette: $0F, black) - <c>$3F00</c> is shared by every background palette on real hardware, so the image can't pick its own.</summary>
    public const int SharedBackdrop = 0x0F;

    public readonly record struct Sources(string Inc, string Data);

    public static Sources Generate(string? pngPath)
    {
        if (pngPath is null)
        {
            return new Sources(RenderInc(tileCount: 0, chrPages: 0), RenderEmptyData());
        }

        var options = new Options
        {
            Input = pngPath,
            TilesW = ImageTilesW,
            TilesH = ImageTilesH,
            Fit = "stretch",
            NoSprites = true,
            BgPalettes = ImageBgPalettes,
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

        var chr = new List<byte>();
        foreach (byte[] tile in result.BgTiles)
        {
            chr.AddRange(Writer.PackTile(tile));
        }

        int chrPages = (chr.Count + 255) / 256;
        while (chr.Count < chrPages * 256)
        {
            chr.Add(0);
        }

        var nametable = new byte[ImageTilesW * ImageTilesH];
        for (int i = 0; i < nametable.Length; i++)
        {
            nametable[i] = (byte)(FontTileCount + result.BgMap[i]);
        }

        byte[] attributes = BuildAttributes(result);
        byte[] palette = BuildPalette(result);

        string inc = RenderInc(result.BgTiles.Length, chrPages);
        string data = RenderData(chr, nametable, attributes, palette);
        return new Sources(inc, data);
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
    private static byte[] BuildPalette(ConvertResult result)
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

    private static string RenderInc(int tileCount, int chrPages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli (NSF2NES.Core/ImageIncGenerator.cs) - do not edit by hand.");
        sb.AppendLine("; See image.s for the actual data and core/ppu.s (upload_image) for the loader.");
        sb.AppendLine();
        sb.AppendLine($"IMAGE_TILE_COUNT = {tileCount}");
        sb.AppendLine($"IMAGE_CHR_PAGES  = {chrPages}");
        sb.AppendLine();
        sb.AppendLine(".import image_chr, image_nt, image_attr, image_pal");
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
        sb.AppendLine();
        sb.AppendLine(".segment \"CODE\"");
        sb.AppendLine("image_chr:  .byte 0");
        sb.AppendLine("image_nt:   .byte 0");
        sb.AppendLine("image_attr: .byte 0");
        sb.AppendLine("image_pal:  .byte 0");
        return sb.ToString();
    }

    private static string RenderData(List<byte> chr, byte[] nametable, byte[] attributes, byte[] palette)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by NSF2NES.Cli (NSF2NES.Core/ImageIncGenerator.cs) - do not edit by hand.");
        sb.AppendLine("; PNG -> NES background tiles via NSF2NES.Nes2Bpp (nes_2bpp), uploaded by");
        sb.AppendLine("; core/ppu.s (upload_image) into the top-right corner of the menu screen.");
        sb.AppendLine();
        sb.AppendLine(".export image_chr, image_nt, image_attr, image_pal");
        sb.AppendLine();
        sb.AppendLine(".segment \"CODE\"");
        sb.AppendLine("image_chr:");
        AppendBytes(sb, chr);
        sb.AppendLine("image_nt:");
        AppendBytes(sb, nametable);
        sb.AppendLine("image_attr:");
        AppendBytes(sb, attributes);
        sb.AppendLine("image_pal:");
        AppendBytes(sb, palette);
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
