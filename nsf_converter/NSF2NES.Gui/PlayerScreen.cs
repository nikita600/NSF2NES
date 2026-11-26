using System.Text;
using System.Text.RegularExpressions;
using NSF2NES.Core;
using Png2Chr = NSF2NES.Png2Chr;

namespace NSF2NES.Gui;

/// <summary>
/// Software mock of the player's boot screen (before any button press):
/// song info, STOP status, track counter, zeroed timer and the optional image.
/// Layout constants mirror nes_player/core/song.s and main.s (TRACK_COL);
/// the font is read straight from nes_player/res/font.s so it never drifts.
/// </summary>
internal sealed partial class PlayerScreen
{
    public const int Width = 256;
    public const int Height = 240;

    private const int Cols = 32;
    private const int Rows = 30;
    private const int StatusRow = 24;
    private const int TrackRow = 26;
    private const int TimerRow = 28;
    private const int CenterCol = 16;

    // Background palette 0 (ppu.s setup_palette): backdrop + three grays.
    private static readonly int[] TextPalette = [0x0F, 0x00, 0x10, 0x30];

    private readonly byte[][] _font;

    private PlayerScreen(byte[][] font) => _font = font;

    public static PlayerScreen Load(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "nes_player", "res", "font.s");
        var tiles = new List<byte[]>();
        foreach (string rawLine in File.ReadLines(path))
        {
            int comment = rawLine.IndexOf(';');
            string line = comment >= 0 ? rawLine[..comment] : rawLine;
            if (!line.TrimStart().StartsWith(".byte", StringComparison.Ordinal))
            {
                continue;
            }

            byte[] bytes = [.. HexByte().Matches(line).Select(m => Convert.ToByte(m.Groups[1].Value, 16))];
            if (bytes.Length == 16)
            {
                tiles.Add(bytes);
            }
        }

        if (tiles.Count == 0)
        {
            throw new InvalidDataException($"No font tiles found in '{path}'.");
        }

        return new PlayerScreen([.. tiles]);
    }

    public Png2Chr.Image Render(NsfHeader? header, TextAlign textAlign, Png2Chr.Image? image)
    {
        var nt = new byte[Cols * Rows];

        PrintSongText(nt, 1, header?.SongName ?? "SONG TITLE", textAlign);
        PrintSongText(nt, 3, header?.Artist ?? "ARTIST", textAlign);
        PrintSongText(nt, 5, header?.Copyright ?? "COPYRIGHT", textAlign);

        Print(nt, StatusRow, CenterCol - 5 / 2, "STOP ");

        int total = header?.TotalSongs ?? 1;
        int current = header?.StartingSong ?? 1;
        int digits = total >= 100 ? 3 : 2;
        int trackWidth = 6 + digits + 1 + digits;
        Print(nt, TrackRow, CenterCol - trackWidth / 2, $"TRACK {Decimal(current)}/{Decimal(total)}");
        Print(nt, TimerRow, CenterCol - 10 / 2, "TIME 00:00");

        var screen = new Png2Chr.Image(Width, Height);
        for (int ty = 0; ty < Rows; ty++)
        {
            for (int tx = 0; tx < Cols; tx++)
            {
                DrawTile(screen, tx * 8, ty * 8, nt[ty * Cols + tx]);
            }
        }

        if (image is not null)
        {
            Blit(screen, image, ImageIncGenerator.ImageCol * 8, ImageIncGenerator.ImageRow * 8);
        }

        return screen;
    }

    // decimal.s print_decimal: zero-padded to 2 digits below 100.
    private static string Decimal(int value) => value < 100 ? value.ToString("00") : value.ToString();

    private static void PrintSongText(byte[] nt, int row, string text, TextAlign align) =>
        Print(nt, row, SongText.Column(text, align), text);

    // Same bytes SongIncGenerator emits, same folding as ppu.s ascii_to_tile.
    // Writes run on through the nametable like PPUDATA auto-increment does.
    private static void Print(byte[] nt, int row, int col, string text)
    {
        int index = row * Cols + col;
        foreach (byte b in Encoding.ASCII.GetBytes(text))
        {
            if (index >= nt.Length)
            {
                return;
            }

            int c = b is >= (byte)'a' and <= (byte)'z' ? b - 0x20 : b;
            nt[index++] = c is >= 0x20 and <= 0x5A ? (byte)(c - 0x20) : (byte)0;
        }
    }

    private void DrawTile(Png2Chr.Image screen, int x0, int y0, int tile)
    {
        byte[]? chr = tile < _font.Length ? _font[tile] : null;
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                int bit = 7 - x;
                int ci = chr is null ? 0 : ((chr[y] >> bit) & 1) | (((chr[y + 8] >> bit) & 1) << 1);
                int[] rgb = Png2Chr.NesPalette.Master[TextPalette[ci]];
                int i = ((y0 + y) * Width + x0 + x) * 3;
                screen.Rgb[i] = (byte)rgb[0];
                screen.Rgb[i + 1] = (byte)rgb[1];
                screen.Rgb[i + 2] = (byte)rgb[2];
            }
        }
    }

    private static void Blit(Png2Chr.Image screen, Png2Chr.Image image, int x0, int y0)
    {
        int w = Math.Min(image.Width, Width - x0);
        int h = Math.Min(image.Height, Height - y0);
        for (int y = 0; y < h; y++)
        {
            Array.Copy(image.Rgb, y * image.Width * 3, screen.Rgb, ((y0 + y) * Width + x0) * 3, w * 3);
        }
    }

    [GeneratedRegex(@"\$([0-9A-Fa-f]{2})")]
    private static partial Regex HexByte();
}
