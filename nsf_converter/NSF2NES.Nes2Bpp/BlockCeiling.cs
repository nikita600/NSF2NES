using System.Collections.Concurrent;

namespace NSF2NES.Nes2Bpp;

public sealed class BlockCeilingOptions
{
    public string Input = "";
    public int BlockSize = 16;   // 16 | 32
}

public sealed class BlockCeilingResult
{
    public int Width, Height;
    public Image Target = null!, BgImage = null!, SprImage = null!, FinalImage = null!;

    /// <summary>
    /// Все различные индексы NesPalette.Usable, реально встретившиеся хоть
    /// в одном блоке (фон или спрайт), отсортированные по возрастанию.
    /// Blocks независимы, так что это не "палитра" в смысле железа - просто
    /// список цветов, которые в сумме понадобились. На реальном железе
    /// единовременно видно не больше 25 (13 фоновых + 12 спрайтовых, минус
    /// пересечения) - если тут заметно больше, это наглядно показывает, что
    /// результат не собираем на PPU.
    /// </summary>
    public int[] UsedColors = [];
}

public static partial class Converter
{
    /// <summary>
    /// Диагностический "потолок качества", не привязанный к реальному
    /// железу: картинка режется на независимые блоки BlockSize x BlockSize
    /// (16 или 32), и КАЖДЫЙ блок получает свои собственные 4 фоновых цвета
    /// (<see cref="BestColorsFromHist"/> с fixedC=-1 - без общего для всего
    /// экрана backdrop) и свои 3 спрайтовых цвета поверх
    /// (<see cref="FitSpritePalette"/>), без бюджета OAM/scanline и без
    /// ограничения "максимум 4 палитры на весь экран" - на реальном железе
    /// с этим бюджетом ROM не собрать, зато честно видно, сколько качества
    /// в принципе даёт связка фон+спрайт (до 7 цветов на блок), если бы
    /// бюджет палитр и спрайтов был неограничен - в отличие от
    /// <see cref="Run"/>, где оба бюджета жёсткие и общие на весь экран.
    /// </summary>
    public static BlockCeilingResult RunBlockCeiling(BlockCeilingOptions o)
    {
        if (o.BlockSize != 16 && o.BlockSize != 32)
            throw new ArgumentException("BlockSize должен быть 16 или 32");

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

            // собственная 4-цветная фоновая палитра этого блока, без
            // привязки к backdrop или палитрам соседних блоков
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

            // собственная 3-цветная спрайтовая палитра поверх остатка
            // ошибки фона - весь блок разом, никакого бюджета OAM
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
