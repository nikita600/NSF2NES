using System.Text;
using NSF2NES.Png2Chr;

namespace NSF2NES.Core;

/// <summary>
/// Player font from a PNG atlas (--font): a 1px red grid around 8x8 cells,
/// 16 per row, in ASCII order from space to '_', glyphs drawn in white on
/// black. res/font_atlas.png (the built-in font) is the template. An atlas
/// upscaled by an integer factor, grid included, is accepted too.
/// </summary>
public static class FontAtlas
{
    private const int Columns = 16;
    private const int Rows = 4;
    private const int CellStep = 9; // 8 glyph pixels + 1 grid line
    private const int Width = Columns * CellStep + 1;
    private const int Height = Rows * CellStep + 1;
    private const int TileSize = 16;

    /// <summary>Same size as the built-in font (res/font.inc FONT_SIZE).</summary>
    public const int ChrSize = ImageIncGenerator.FontTileCount * TileSize;

    /// <summary>
    /// Reads the atlas into CHR data. White pixels are set in both bitplanes
    /// (color 3), like the built-in font.
    /// </summary>
    /// <exception cref="InvalidDataException">The PNG can't be read or isn't laid out like an atlas.</exception>
    public static byte[] Load(string path)
    {
        Image image;
        try
        {
            image = Image.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
            or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Can't read font atlas '{path}': {ex.Message}", ex);
        }

        int scale = image.Width / Width;
        if (scale < 1 || image.Width != Width * scale || image.Height != Height * scale)
        {
            throw new InvalidDataException(
                $"Font atlas must be {Width}x{Height} (or an integer multiple), got {image.Width}x{image.Height}.");
        }

        // Atlas pixel (x, y), sampled at the middle of its scaled block.
        (byte r, byte g, byte b) Pixel(int x, int y) => image.Get(x * scale + scale / 2, y * scale + scale / 2);

        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (x % CellStep != 0 && y % CellStep != 0)
                {
                    continue;
                }

                var (r, g, b) = Pixel(x, y);
                if (r < 128 || g >= 128 || b >= 128)
                {
                    throw new InvalidDataException($"Font atlas grid must be red, but pixel ({x * scale}, {y * scale}) isn't.");
                }
            }
        }

        var chr = new byte[ChrSize];
        for (int glyph = 0; glyph < ImageIncGenerator.FontTileCount; glyph++)
        {
            int left = glyph % Columns * CellStep + 1;
            int top = glyph / Columns * CellStep + 1;
            for (int y = 0; y < 8; y++)
            {
                int bits = 0;
                for (int x = 0; x < 8; x++)
                {
                    var (r, g, b) = Pixel(left + x, top + y);
                    if (r >= 128 && g >= 128 && b >= 128)
                    {
                        bits |= 0x80 >> x;
                    }
                }
                chr[glyph * TileSize + y] = chr[glyph * TileSize + 8 + y] = (byte)bits;
            }
        }

        // Tile 0 fills the cleared screen (ppu.s clear_nametable).
        if (chr.AsSpan(0, TileSize).ContainsAnyExcept((byte)0))
        {
            throw new InvalidDataException("The first cell of the font atlas is the space and must stay empty.");
        }

        return chr;
    }

    /// <summary>ca65 source replacing res/font.s.</summary>
    public static string ToAssembly(byte[] chr)
    {
        var sb = new StringBuilder("; Generated from a PNG font atlas - do not edit by hand.\n")
            .Append(".export font_chr\n\n.segment \"CODE\"\nfont_chr:\n");
        foreach (byte[] tile in chr.Chunk(TileSize))
        {
            sb.Append("    .byte ").AppendJoin(", ", tile.Select(b => $"${b:X2}")).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// The source to assemble for the font, relative to nes_player/: the
    /// built-in one, or one generated from <paramref name="chr"/>.
    /// </summary>
    internal static string PrepareSource(string nesPlayerDir, byte[]? chr)
    {
        if (chr is null)
        {
            return "res/font.s";
        }

        const string custom = "res/font_custom.s";
        File.WriteAllText(Path.Combine(nesPlayerDir, custom), ToAssembly(chr));
        return custom;
    }
}
