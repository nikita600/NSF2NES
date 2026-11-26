using System.Collections.Concurrent;

namespace NSF2NES.Png2Chr;

public static partial class Converter
{
    /// <summary>
    /// Diagnostic quality ceiling, not bound to real hardware: the image is
    /// split into independent BlockSize x BlockSize blocks (16 or 32), and
    /// each block gets its own 4 background colors
    /// (<see cref="BestColorsFromHist"/> with fixedC=-1, no shared backdrop)
    /// plus its own 3 sprite colors (<see cref="FitSpritePalette"/>), with no
    /// OAM/scanline budget and no 4-palettes-per-screen limit. The result
    /// can't be built into a ROM; it shows the best a background+sprite pair
    /// could do (up to 7 colors per block) compared to <see cref="Run"/>,
    /// where both budgets are hard and screen-wide.
    /// </summary>
    public static BlockCeilingResult RunBlockCeiling(BlockCeilingOptions o)
    {
        if (o.BlockSize != 16 && o.BlockSize != 32)
            throw new ArgumentException("BlockSize must be 16 or 32");

        Image src = Image.Load(o.Input);
        int bs = o.BlockSize;
        int W = Math.Max(bs, (src.Width / bs) * bs);
        int H = Math.Max(bs, (src.Height / bs) * bs);
        Image target = FitContain(src, W, H);

        var targetLab = new double[W * H * 3];
        var qu = new int[W * H];
        for (int i = 0; i < W * H; i++)
        {
            double[] lab = NesPalette.SrgbToLab(target.Rgb[i * 3], target.Rgb[i * 3 + 1], target.Rgb[i * 3 + 2]);
            targetLab[i * 3] = lab[0]; targetLab[i * 3 + 1] = lab[1]; targetLab[i * 3 + 2] = lab[2];

            double best = double.MaxValue;
            int bi = 0;
            for (int c = 0; c < NU; c++)
            {
                double[] pl = NesPalette.UsableLab[c];
                double d0 = lab[0] - pl[0], d1 = lab[1] - pl[1], d2 = lab[2] - pl[2];
                double d = d0 * d0 + d1 * d1 + d2 * d2;
                if (d < best) { best = d; bi = c; }
            }
            qu[i] = bi;
        }

        int bw = W / bs, bh = H / bs;
        var bgImage = new Image(W, H);
        var sprImage = new Image(W, H);
        var finalImage = new Image(W, H);
        var usedColors = new ConcurrentDictionary<int, byte>();

        Parallel.For(0, bw * bh, blk =>
        {
            int bx = blk % bw, by = blk / bw;
            int x0 = bx * bs, y0 = by * bs;
            int n = bs * bs;

            // this block's own 4-color background palette, independent of
            // the backdrop and neighboring blocks' palettes
            var hist = new double[NU];
            for (int dy = 0; dy < bs; dy++)
                for (int dx = 0; dx < bs; dx++)
                    hist[qu[(y0 + dy) * W + x0 + dx]]++;

            int[] bgCols = BestColorsFromHist(hist, -1, 4);
            var bgLab = new double[4][];
            for (int k = 0; k < 4; k++) bgLab[k] = NesPalette.UsableLab[bgCols[k]];

            var blockQu = new int[n];
            var blockBgCost = new double[n];
            var blockBgCol = new byte[n];

            for (int dy = 0; dy < bs; dy++)
                for (int dx = 0; dx < bs; dx++)
                {
                    int px = (y0 + dy) * W + x0 + dx;
                    int j = dy * bs + dx;
                    blockQu[j] = qu[px];

                    double best = double.MaxValue;
                    int bk = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        double d0 = targetLab[px * 3] - bgLab[k][0];
                        double d1 = targetLab[px * 3 + 1] - bgLab[k][1];
                        double d2 = targetLab[px * 3 + 2] - bgLab[k][2];
                        double d = d0 * d0 + d1 * d1 + d2 * d2;
                        if (d < best) { best = d; bk = k; }
                    }
                    blockBgCost[j] = best;
                    blockBgCol[j] = (byte)bk;
                }

            // this block's own 3-color sprite palette over the remaining
            // background error - whole block at once, no OAM budget
            int[] sprCols = FitSpritePalette(new[] { blockQu }, new[] { blockBgCost }, new List<int> { 0 }, 3);

            for (int dy = 0; dy < bs; dy++)
                for (int dx = 0; dx < bs; dx++)
                {
                    int px = (y0 + dy) * W + x0 + dx;
                    int j = dy * bs + dx;

                    int bgCol = bgCols[blockBgCol[j]];
                    double[] bgRgb = NesPalette.UsableRgb[bgCol];
                    for (int ch = 0; ch < 3; ch++) bgImage.Rgb[px * 3 + ch] = (byte)bgRgb[ch];
                    usedColors.TryAdd(bgCol, 0);

                    double bestSpr = double.MaxValue;
                    int bestK = -1;
                    for (int s = 0; s < 3; s++)
                    {
                        double d = D[blockQu[j]][sprCols[s]];
                        if (d < bestSpr) { bestSpr = d; bestK = s; }
                    }

                    if (bestSpr < blockBgCost[j])
                    {
                        int sprCol = sprCols[bestK];
                        double[] sprRgb = NesPalette.UsableRgb[sprCol];
                        for (int ch = 0; ch < 3; ch++)
                        {
                            sprImage.Rgb[px * 3 + ch] = (byte)sprRgb[ch];
                            finalImage.Rgb[px * 3 + ch] = (byte)sprRgb[ch];
                        }
                        usedColors.TryAdd(sprCol, 0);
                    }
                    else
                    {
                        for (int ch = 0; ch < 3; ch++) finalImage.Rgb[px * 3 + ch] = (byte)bgRgb[ch];
                    }
                }
        });

        return new BlockCeilingResult
        {
            Width = W,
            Height = H,
            Target = target,
            BgImage = bgImage,
            SprImage = sprImage,
            FinalImage = finalImage,
            UsedColors = usedColors.Keys.Order().ToArray(),
        };
    }

    static Image FitContain(Image img, int W, int H)
    {
        if (img.Width == W && img.Height == H) return img;

        double sc = Math.Min((double)W / img.Width, (double)H / img.Height);
        int nw = Math.Max(1, (int)(img.Width * sc)), nh = Math.Max(1, (int)(img.Height * sc));
        Image r2 = img.Resize(nw, nh);

        var outImg = new Image(W, H);
        int ox = (W - nw) / 2, oy = (H - nh) / 2;
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                (byte rr, byte gg, byte bb) = r2.Get(x, y);
                int i = ((oy + y) * W + ox + x) * 3;
                outImg.Rgb[i] = rr; outImg.Rgb[i + 1] = gg; outImg.Rgb[i + 2] = bb;
            }
        return outImg;
    }
}
