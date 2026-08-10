using System.Text.RegularExpressions;

namespace NSF2NES.Png2Chr;

/// <summary>
/// Собирает картинку обратно из бинарников строго по правилам PPU.
/// Нужен, чтобы убедиться: эмулятор покажет ровно то же, что в превью.
/// </summary>
public static class Decoder
{
    public static void Run(string dir, string outPath, int? spriteHeightOverride)
    {
        byte[] Rd(string n) => File.ReadAllBytes(Path.Combine(dir, n));

        var bg = Rd("bg.chr");
        var spr = Rd("spr.chr");
        var nt = Rd("nametable.bin");
        var at = Rd("attributes.bin");
        var oam = Rd("oam.bin");
        var pal = Rd("palette.bin");

        int tw = 32, th = 30, sh = spriteHeightOverride ?? 8;
        string reportPath = Path.Combine(dir, "report.json");
        if (File.Exists(reportPath))
        {
            string txt = File.ReadAllText(reportPath);
            var m = Regex.Match(txt, "\"tiles\"\\s*:\\s*\\[\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\]");
            if (m.Success) { tw = int.Parse(m.Groups[1].Value); th = int.Parse(m.Groups[2].Value); }
            if (!spriteHeightOverride.HasValue)
            {
                var s = Regex.Match(txt, "\"sprite_size\"\\s*:\\s*\"8x(\\d+)\"");
                if (s.Success) sh = int.Parse(s.Groups[1].Value);
            }
        }

        int W = tw * 8, H = th * 8;
        var img = new Image(W, H);

        // фон
        for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                int ab = at[(ty / 4) * 8 + (tx / 4)];
                int shift = ((ty / 2) % 2) * 2 + ((tx / 2) % 2);
                int p = (ab >> (shift * 2)) & 3;
                var pat = Unpack(bg, nt[ty * tw + tx]);
                for (int r = 0; r < 8; r++)
                    for (int c = 0; c < 8; c++)
                    {
                        var col = NesPalette.Master[pal[p * 4 + pat[r, c]]];
                        int di = ((ty * 8 + r) * W + tx * 8 + c) * 3;
                        img.Rgb[di] = (byte)col[0];
                        img.Rgb[di + 1] = (byte)col[1];
                        img.Rgb[di + 2] = (byte)col[2];
                    }
            }

        // спрайты: меньший индекс в OAM = выше приоритет, поэтому рисуем с конца
        for (int i = 63; i >= 0; i--)
        {
            int y = oam[i * 4], tile = oam[i * 4 + 1], attr = oam[i * 4 + 2], x = oam[i * 4 + 3];
            if (y >= 0xEF) continue;
            int p = attr & 3;
            bool flipH = (attr & 0x40) != 0, flipV = (attr & 0x80) != 0;
            for (int half = 0; half < sh / 8; half++)
            {
                var pat = Unpack(spr, tile + half);
                int yy = y + 1 + half * 8;
                for (int r = 0; r < 8; r++)
                    for (int c = 0; c < 8; c++)
                    {
                        int sr = flipV ? 7 - r : r, sc = flipH ? 7 - c : c;
                        int v = pat[sr, sc];
                        if (v == 0) continue;
                        int py = yy + r, px = x + c;
                        if (py < 0 || py >= H || px < 0 || px >= W) continue;
                        var col = NesPalette.Master[pal[16 + p * 4 + v]];
                        int di = (py * W + px) * 3;
                        img.Rgb[di] = (byte)col[0];
                        img.Rgb[di + 1] = (byte)col[1];
                        img.Rgb[di + 2] = (byte)col[2];
                    }
            }
        }

        string outFile = outPath ?? Path.Combine(dir, "decoded.png");
        img.Save(outFile);
        Console.WriteLine($"собрано -> {outFile}");

        string refPath = Path.Combine(dir, "preview_final.png");
        if (File.Exists(refPath))
        {
            var refImg = Image.Load(refPath);
            if (refImg.Width == W && refImg.Height == H)
            {
                int diff = 0;
                for (int i = 0; i < W * H; i++)
                    if (refImg.Rgb[i * 3] != img.Rgb[i * 3] ||
                        refImg.Rgb[i * 3 + 1] != img.Rgb[i * 3 + 1] ||
                        refImg.Rgb[i * 3 + 2] != img.Rgb[i * 3 + 2]) diff++;
                Console.WriteLine("совпадение с preview_final.png: " +
                                  (diff == 0 ? "полное" : $"различий {diff} px"));
            }
        }
    }

    static byte[,] Unpack(byte[] chr, int tileIndex)
    {
        var outArr = new byte[8, 8];
        int o = tileIndex * 16;
        if (o + 16 > chr.Length) return outArr;
        for (int r = 0; r < 8; r++)
        {
            int lo = chr[o + r], hi = chr[o + r + 8];
            for (int c = 0; c < 8; c++)
                outArr[r, c] = (byte)(((lo >> (7 - c)) & 1) | (((hi >> (7 - c)) & 1) << 1));
        }
        return outArr;
    }
}
