using System.Globalization;
using System.Text;

namespace NSF2NES.Png2Chr;

public static class Writer
{
    public static byte[] PackTile(byte[] idx64)
    {
        var outBytes = new byte[16];
        for (int r = 0; r < 8; r++)
        {
            int lo = 0, hi = 0;
            for (int c = 0; c < 8; c++)
            {
                int v = idx64[r * 8 + c];
                lo |= (v & 1) << (7 - c);
                hi |= ((v >> 1) & 1) << (7 - c);
            }
            outBytes[r] = (byte)lo;
            outBytes[r + 8] = (byte)hi;
        }
        return outBytes;
    }

    public static Dictionary<string, string> Write(ConvertResult r, Options o)
    {
        Directory.CreateDirectory(o.Out);
        string P(string n) => Path.Combine(o.Out, n);

        int tw = r.TilesW, th = r.TilesH, W = r.Width, H = r.Height;

        // ---- CHR
        var bgChr = new List<byte>();
        foreach (var t in r.BgTiles) bgChr.AddRange(PackTile(t));
        if (o.PadChr) while (bgChr.Count < o.BgTileLimit * 16) bgChr.Add(0);
        File.WriteAllBytes(P("bg.chr"), bgChr.ToArray());

        var sprChr = new List<byte>();
        foreach (var t in r.SprTiles) sprChr.AddRange(PackTile(t));
        if (o.PadChr) while (sprChr.Count < 4096) sprChr.Add(0);
        File.WriteAllBytes(P("spr.chr"), sprChr.ToArray());
        if (r.SprTiles.Length > 256)
            Console.WriteLine($"ВНИМАНИЕ: спрайтовых тайлов {r.SprTiles.Length} > 256");

        // ---- nametable
        var nt = new byte[tw * th];
        for (int i = 0; i < nt.Length; i++) nt[i] = (byte)(r.BgMap[i] & 0xFF);
        File.WriteAllBytes(P("nametable.bin"), nt);

        // ---- attribute table
        var attr = new byte[64];
        for (int ay = 0; ay < 8; ay++)
            for (int ax = 0; ax < 8; ax++)
            {
                int v = 0;
                int[,] d = { { 0, 0 }, { 0, 1 }, { 1, 0 }, { 1, 1 } };
                for (int i = 0; i < 4; i++)
                {
                    int by = ay * 2 + d[i, 0], bx = ax * 2 + d[i, 1];
                    int p = (by < r.BlockH && bx < r.BlockW) ? r.BlkAssign[by * r.BlockW + bx] : 0;
                    v |= (p & 3) << (i * 2);
                }
                attr[ay * 8 + ax] = (byte)v;
            }
        File.WriteAllBytes(P("attributes.bin"), attr);

        var full = new byte[1024];
        Array.Copy(nt, full, Math.Min(nt.Length, 960));
        Array.Copy(attr, 0, full, 960, 64);
        File.WriteAllBytes(P("nametable_full.bin"), full);

        // ---- OAM
        var oam = new byte[256];
        for (int i = 0; i < 256; i++) oam[i] = 0xFF;
        for (int k = 0; k < r.Oam.Count && k < 64; k++)
        {
            var (y, x, pal) = r.Oam[k];
            oam[k * 4] = (byte)Math.Max(0, y - 1);
            oam[k * 4 + 1] = (byte)(r.SprMap[k] & 0xFF);
            oam[k * 4 + 2] = (byte)(pal & 3);
            oam[k * 4 + 3] = (byte)(x & 0xFF);
        }
        File.WriteAllBytes(P("oam.bin"), oam);

        // ---- палитры
        int bd = NesPalette.Usable[r.Backdrop];
        var pal32 = new byte[32];
        for (int p = 0; p < 4; p++)
        {
            pal32[p * 4] = (byte)bd;
            for (int k = 0; k < 3; k++)
                pal32[p * 4 + 1 + k] = (byte)(p < r.BgPals.Length ? NesPalette.Usable[r.BgPals[p][k]] : 0x0F);
        }
        for (int p = 0; p < 4; p++)
        {
            pal32[16 + p * 4] = (byte)bd;
            for (int k = 0; k < 3; k++)
                pal32[16 + p * 4 + 1 + k] = (byte)(p < r.SprPalettes.Count ? NesPalette.Usable[r.SprPalettes[p][k]] : 0x0F);
        }
        File.WriteAllBytes(P("palette.bin"), pal32);

        var inc = new StringBuilder();
        inc.AppendLine("; NES palette, $3F00-$3F1F");
        inc.AppendLine("palette_data:");
        for (int i = 0; i < 8; i++)
        {
            var parts = new List<string>();
            for (int k = 0; k < 4; k++) parts.Add($"${pal32[i * 4 + k]:X2}");
            inc.AppendLine($"    .byte {string.Join(", ", parts)}   ; {(i < 4 ? "bg" : "spr")}{i % 4}");
        }
        File.WriteAllText(P("palette.inc"), inc.ToString());

        // ---- превью
        r.FinalImage.Save(P("preview_final.png"));
        r.BgImage.Save(P("preview_bg.png"));

        var sprVis = new Image(W, H);
        for (int i = 0; i < W * H; i++)
        {
            if (r.SprAlpha[i])
            {
                sprVis.Rgb[i * 3] = r.SprImage.Rgb[i * 3];
                sprVis.Rgb[i * 3 + 1] = r.SprImage.Rgb[i * 3 + 1];
                sprVis.Rgb[i * 3 + 2] = r.SprImage.Rgb[i * 3 + 2];
            }
            else { sprVis.Rgb[i * 3] = 255; sprVis.Rgb[i * 3 + 1] = 0; sprVis.Rgb[i * 3 + 2] = 255; }
        }
        sprVis.Save(P("preview_sprites.png"));

        var cmp = new Image(W * 3, H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                Copy(r.Target, x, y, cmp, x, y);
                Copy(r.BgImage, x, y, cmp, W + x, y);
                Copy(r.FinalImage, x, y, cmp, W * 2 + x, y);
            }
        cmp.Save(P("preview_compare.png"));

        // ---- отчёт
        double psnrFinal = Psnr(r.Target, r.FinalImage);
        double psnrBg = Psnr(r.Target, r.BgImage);

        var used = new HashSet<int> { bd };
        foreach (var p in r.BgPals) foreach (int c in p) used.Add(NesPalette.Usable[c]);
        foreach (var p in r.SprPalettes) foreach (int c in p) used.Add(NesPalette.Usable[c]);

        var rows = new Dictionary<int, int>();
        foreach (var (y, _, _) in r.Oam)
            for (int rr = 0; rr < r.SpriteHeight / 8; rr++)
            {
                int key = y / 8 + rr;
                rows[key] = rows.GetValueOrDefault(key) + 1;
            }
        int maxRow = rows.Count > 0 ? rows.Values.Max() : 0;

        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine($"  \"size\": [{W}, {H}],");
        sb.AppendLine($"  \"tiles\": [{tw}, {th}],");
        sb.AppendLine($"  \"backdrop\": \"${bd:X2}\",");
        sb.AppendLine($"  \"sprite_size\": \"8x{r.SpriteHeight}\",");
        sb.AppendLine("  \"bg_palettes\": [");
        for (int p = 0; p < r.BgPals.Length; p++)
        {
            var cols = new List<string> { $"\"${bd:X2}\"" };
            foreach (int c in r.BgPals[p]) cols.Add($"\"${NesPalette.Usable[c]:X2}\"");
            sb.AppendLine($"    [{string.Join(", ", cols)}]{(p < r.BgPals.Length - 1 ? "," : "")}");
        }
        sb.AppendLine("  ],");
        sb.AppendLine("  \"sprite_palettes\": [");
        for (int p = 0; p < r.SprPalettes.Count; p++)
        {
            var cols = new List<string> { "\"transparent\"" };
            foreach (int c in r.SprPalettes[p]) cols.Add($"\"${NesPalette.Usable[c]:X2}\"");
            sb.AppendLine($"    [{string.Join(", ", cols)}]{(p < r.SprPalettes.Count - 1 ? "," : "")}");
        }
        sb.AppendLine("  ],");
        sb.AppendLine($"  \"unique_colors\": {used.Count},");
        sb.AppendLine($"  \"bg_tiles\": {r.BgTiles.Length},");
        sb.AppendLine($"  \"sprite_tiles\": {r.SprTiles.Length},");
        sb.AppendLine($"  \"sprites_used\": {r.Oam.Count},");
        sb.AppendLine($"  \"max_sprites_per_row\": {maxRow},");
        sb.AppendLine($"  \"psnr_bg_only\": {psnrBg.ToString("0.00", CultureInfo.InvariantCulture)},");
        sb.AppendLine($"  \"psnr_final\": {psnrFinal.ToString("0.00", CultureInfo.InvariantCulture)}");
        sb.AppendLine("}");
        File.WriteAllText(P("report.json"), sb.ToString());

        return new Dictionary<string, string>
        {
            ["colors"] = used.Count.ToString(),
            ["backdrop"] = $"${bd:X2}",
            ["bg_tiles"] = r.BgTiles.Length.ToString(),
            ["spr_tiles"] = r.SprTiles.Length.ToString(),
            ["sprites"] = r.Oam.Count.ToString(),
            ["max_row"] = maxRow.ToString(),
            ["psnr_bg"] = psnrBg.ToString("0.00", CultureInfo.InvariantCulture),
            ["psnr_final"] = psnrFinal.ToString("0.00", CultureInfo.InvariantCulture),
        };
    }

    static void Copy(Image src, int sx, int sy, Image dst, int dx, int dy)
    {
        int si = (sy * src.Width + sx) * 3, di = (dy * dst.Width + dx) * 3;
        dst.Rgb[di] = src.Rgb[si];
        dst.Rgb[di + 1] = src.Rgb[si + 1];
        dst.Rgb[di + 2] = src.Rgb[si + 2];
    }

    static double Psnr(Image a, Image b)
    {
        double mse = 0;
        for (int i = 0; i < a.Rgb.Length; i++)
        {
            double d = a.Rgb[i] - b.Rgb[i];
            mse += d * d;
        }
        mse /= a.Rgb.Length;
        return mse <= 1e-9 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
    }
}
