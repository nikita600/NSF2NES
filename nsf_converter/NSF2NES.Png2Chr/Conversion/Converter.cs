namespace NSF2NES.Png2Chr;

public static partial class Converter
{
    static readonly double[][] D = NesPalette.Dist;
    static readonly int NU = NesPalette.Usable.Length;

    // =====================================================================
    public static ConvertResult Run(Options o)
    {
        int tw = o.TilesW, th = o.TilesH;
        int W = tw * 8, H = th * 8;
        int sh = o.SpriteHeight;
        if (sh == 16 && th % 2 != 0)
            throw new ArgumentException("8x16 sprites require an even tile height");

        Image target = LoadFitted(o.Input, W, H, o.Fit);

        // source image in Lab
        var targetLab = new double[W * H * 3];
        for (int i = 0; i < W * H; i++)
        {
            var lab = NesPalette.SrgbToLab(target.Rgb[i * 3], target.Rgb[i * 3 + 1], target.Rgb[i * 3 + 2]);
            targetLab[i * 3] = lab[0];
            targetLab[i * 3 + 1] = lab[1];
            targetLab[i * 3 + 2] = lab[2];
        }

        // Candidate colors for every palette fit; null = all usable colors.
        bool tint = o.TintHues > 0;
        if (tint && o.Grayscale) throw new ArgumentException("grayscale and tint are mutually exclusive");
        int[] cands = o.Grayscale ? NesPalette.Grays : null;
        if (o.Grayscale || tint) StretchLightness(targetLab, dropChroma: o.Grayscale);

        // nearest allowed NES color per pixel
        var qu = new int[W * H];
        for (int i = 0; i < W * H; i++)
        {
            double best = double.MaxValue;
            int bi = 0;
            foreach (int c in cands ?? AllColors)
            {
                var pl = NesPalette.UsableLab[c];
                double d0 = targetLab[i * 3] - pl[0];
                double d1 = targetLab[i * 3 + 1] - pl[1];
                double d2 = targetLab[i * 3 + 2] - pl[2];
                double d = d0 * d0 + d1 * d1 + d2 * d2;
                if (d < best) { best = d; bi = c; }
            }
            qu[i] = bi;
        }

        // oy: pixel rows the palette-block grid starts above the image (see Options.BlockOffsetY)
        if (o.BlockOffsetY is < 0 or > 1) throw new ArgumentException("block offset must be 0 or 1 tile");
        int oy = o.BlockOffsetY * 8;
        int bw = (tw + 1) / 2, bh = (th + o.BlockOffsetY + 1) / 2;
        int nblocks = bw * bh;

        // backdrop candidates
        var globalHist = new double[NU];
        foreach (int c in qu) globalHist[c]++;
        List<int> bdCandidates;
        if (o.Backdrop.HasValue)
        {
            int idx = NesPalette.IndexOfMaster(o.Backdrop.Value);
            if (idx < 0) throw new ArgumentException($"color ${o.Backdrop.Value:X2} is not allowed (unsafe on hardware)");
            bdCandidates = new List<int> { idx };
        }
        else
        {
            bdCandidates = (cands ?? AllColors).OrderByDescending(i => globalHist[i]).Take(6).ToList();
            int black = NesPalette.IndexOfMaster(0x0F);
            if (!bdCandidates.Contains(black)) bdCandidates.Add(black);
        }

        int[][] fixedPals = ResolveFixedPalettes(o.FixedBgPalettes, o.BgPalettes);

        var mask = new bool[W * H];
        Array.Fill(mask, true);

        // pick the backdrop by actual background fit cost
        double bestCost = double.MaxValue;
        int backdrop = bdCandidates[0];
        int[][] bgPals = null;
        int[] blkAssign = null;
        if (tint)
        {
            // ramps start at the backdrop, so default it to black
            backdrop = o.Backdrop.HasValue ? bdCandidates[0] : NesPalette.IndexOfMaster(0x0F);
            (bgPals, blkAssign) = FitTint(targetLab, W, bw, bh, oy, backdrop, o.TintHues, o.BgPalettes, fixedPals);
        }
        else
        {
            var hist0 = BlockHist(qu, mask, W, bw, bh, oy);
            foreach (int bd in bdCandidates)
            {
                var (pals, assign, cost) = FitBackground(hist0, bd, o.BgPalettes, cands, fixedPals);
                if (cost < bestCost) { bestCost = cost; backdrop = bd; bgPals = pals; blkAssign = assign; }
            }
        }

        // ---------------------------------------------------- BG<->SPR iterations
        int npxUnit = 8 * sh;
        int unitRows = th / (sh / 8);
        int nUnits = unitRows * tw;

        // A 16x16 metatile = 2x2 tiles = 4 units (sh=8) or 2 units (sh=16).
        // Sprite candidates are whole metatiles, not single units (see
        // BuildBlockUnits), so background+sprite give up to 7 colors across
        // the whole block, not just in its worst part.
        List<int>[] blockUnits = BuildBlockUnits(bw, bh, tw, unitRows, sh, o.BlockOffsetY);

        int[] chosenUnits = null;
        int[] chosenPal = null;
        List<int[]> sprPalettes = null;

        for (int it = 0; it < o.Iters; it++)
        {
            if (it > 0 && !tint)
            {
                var hist = BlockHist(qu, mask, W, bw, bh, oy);
                (bgPals, blkAssign, _) = FitBackground(hist, backdrop, o.BgPalettes, cands, fixedPals);
            }

            var palLab = PalLab(bgPals, backdrop);
            var bgIdx = RenderBackground(targetLab, blkAssign, palLab, W, H, bw, oy, o.Dither, o.DitherStrength, tint);

            // tint picks its sprites after the final render (FitTintSprites)
            if (o.NoSprites || o.MaxSprites <= 0 || tint) { chosenUnits = null; break; }

            // per-pixel background error
            var pxCost = new double[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    int p = blkAssign[((y + oy) / 16) * bw + (x / 16)];
                    var c = palLab[p][bgIdx[i]];
                    double d0 = targetLab[i * 3] - c[0], d1 = targetLab[i * 3 + 1] - c[1], d2 = targetLab[i * 3 + 2] - c[2];
                    pxCost[i] = d0 * d0 + d1 * d1 + d2 * d2;
                }

            var unitCost = MakeUnitsD(pxCost, W, tw, sh, nUnits, npxUnit);
            var quUnits = MakeUnitsI(qu, W, tw, sh, nUnits, npxUnit);

            // candidates: metatiles with at least one valid (not in row 0)
            // unit and nonzero total background error
            var candBlocks = new List<int>();
            var blockErrList = new List<double>();
            for (int b = 0; b < blockUnits.Length; b++)
            {
                if (blockUnits[b].Count == 0) continue;
                double err = 0;
                foreach (int u in blockUnits[b]) foreach (double v in unitCost[u]) err += v;
                if (err <= 0) continue;
                candBlocks.Add(b);
                blockErrList.Add(err);
            }
            if (candBlocks.Count == 0) { chosenUnits = null; break; }

            // merge all unit pixels of a metatile into one candidate so
            // FitSprites picks ONE palette for the whole block
            var cu = new int[candBlocks.Count][];
            var cbg = new double[candBlocks.Count][];
            for (int bi = 0; bi < candBlocks.Count; bi++)
            {
                List<int> units = blockUnits[candBlocks[bi]];
                var colBuf = new List<int>(units.Count * npxUnit);
                var costBuf = new List<double>(units.Count * npxUnit);
                foreach (int u in units)
                {
                    colBuf.AddRange(quUnits[u]);
                    costBuf.AddRange(unitCost[u]);
                }
                cu[bi] = colBuf.ToArray();
                cbg[bi] = costBuf.ToArray();
            }

            var (sPals, sAssign, sCost) = FitSprites(cu, cbg, o.SprPalettes, cands);

            var gain = new double[candBlocks.Count];
            for (int i = 0; i < candBlocks.Count; i++) gain[i] = blockErrList[i] - sCost[i];
            var order = Enumerable.Range(0, candBlocks.Count).OrderByDescending(i => gain[i]).ToArray();

            var rowUsed = new int[th + 2];
            var pickedBlocks = new List<int>();
            int spentSprites = 0;
            foreach (int bi in order)
            {
                if (gain[bi] <= o.MinGain) break;
                if (spentSprites >= o.MaxSprites) break;

                List<int> units = blockUnits[candBlocks[bi]];
                if (spentSprites + units.Count > o.MaxSprites) continue;

                bool ok = true;
                if (o.MaxPerScanline > 0)
                {
                    foreach (int u in units)
                    {
                        int r0 = (u / tw) * (sh / 8);
                        int rows = sh / 8;
                        for (int r = r0; r < r0 + rows; r++)
                            if (rowUsed[r] >= o.MaxPerScanline) { ok = false; break; }
                        if (!ok) break;
                    }
                }
                if (!ok) continue;

                foreach (int u in units)
                {
                    int r0 = (u / tw) * (sh / 8);
                    int rows = sh / 8;
                    for (int r = r0; r < r0 + rows; r++) rowUsed[r]++;
                }
                spentSprites += units.Count;
                pickedBlocks.Add(bi);
            }

            if (pickedBlocks.Count == 0) { chosenUnits = null; break; }

            var pickedUnits = new List<int>();
            var pickedPal = new List<int>();
            foreach (int bi in pickedBlocks)
            {
                foreach (int u in blockUnits[candBlocks[bi]])
                {
                    pickedUnits.Add(u);
                    pickedPal.Add(sAssign[bi]);
                }
            }
            chosenUnits = pickedUnits.ToArray();
            chosenPal = pickedPal.ToArray();
            sprPalettes = sPals;

            // mask of pixels covered by an opaque sprite
            Array.Fill(mask, true);
            for (int k = 0; k < chosenUnits.Length; k++)
            {
                int u = chosenUnits[k];
                var p = sPals[chosenPal[k]];
                int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
                int[] unitCol = quUnits[u];
                double[] unitBgCost = unitCost[u];
                for (int j = 0; j < npxUnit; j++)
                {
                    double m = Math.Min(Math.Min(D[unitCol[j]][p[0]], D[unitCol[j]][p[1]]), D[unitCol[j]][p[2]]);
                    if (m < unitBgCost[j])
                        mask[(y0 + j / 8) * W + x0 + (j % 8)] = false;
                }
            }
        }

        // ------------------------------------------------------- final render
        var palLabF = PalLab(bgPals, backdrop);
        var palRgbF = PalRgb(bgPals, backdrop);
        var bgIdxF = RenderBackground(targetLab, blkAssign, palLabF, W, H, bw, oy, o.Dither, o.DitherStrength, tint);

        // background patterns + reduction to the pattern table limit
        var bgPat = new byte[tw * th][];
        var cellPal = new int[tw * th];
        for (int t = 0; t < tw * th; t++)
        {
            int ty = t / tw, tx = t % tw;
            var pat = new byte[64];
            for (int j = 0; j < 64; j++)
                pat[j] = bgIdxF[(ty * 8 + j / 8) * W + tx * 8 + (j % 8)];
            bgPat[t] = pat;
            cellPal[t] = blkAssign[((ty + o.BlockOffsetY) / 2) * bw + (tx / 2)];
        }
        var (bgTiles, bgMap) = ReduceTiles(bgPat, cellPal, palLabF, o.BgTileLimit, o.ReserveBlank);

        // rebuild background indices after reduction
        var bgIdx2 = new byte[W * H];
        for (int t = 0; t < tw * th; t++)
        {
            int ty = t / tw, tx = t % tw;
            var pat = bgTiles[bgMap[t]];
            for (int j = 0; j < 64; j++)
                bgIdx2[(ty * 8 + j / 8) * W + tx * 8 + (j % 8)] = pat[j];
        }

        var bgImage = new Image(W, H);
        var bgLab = new double[W * H * 3];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                int p = blkAssign[((y + oy) / 16) * bw + (x / 16)];
                var rgb = palRgbF[p][bgIdx2[i]];
                bgImage.Rgb[i * 3] = (byte)rgb[0];
                bgImage.Rgb[i * 3 + 1] = (byte)rgb[1];
                bgImage.Rgb[i * 3 + 2] = (byte)rgb[2];
                var lab = palLabF[p][bgIdx2[i]];
                bgLab[i * 3] = lab[0]; bgLab[i * 3 + 1] = lab[1]; bgLab[i * 3 + 2] = lab[2];
            }

        var final = new Image(W, H);
        Array.Copy(bgImage.Rgb, final.Rgb, final.Rgb.Length);
        var sprImage = new Image(W, H);
        var sprAlpha = new bool[W * H];
        var res = new ConvertResult
        {
            TilesW = tw, TilesH = th, Width = W, Height = H, SpriteHeight = sh,
            Backdrop = backdrop, BgPals = bgPals, BlkAssign = blkAssign,
            BlockW = bw, BlockH = bh, BgPalRgb = palRgbF,
            BgTiles = bgTiles, BgMap = bgMap,
            Target = target, BgImage = bgImage, FinalImage = final,
            SprImage = sprImage, SprAlpha = sprAlpha,
        };

        byte[][] tintPats = null;
        if (tint && !o.NoSprites && o.MaxSprites > 0)
            (chosenUnits, chosenPal, sprPalettes, tintPats) =
                FitTintSprites(targetLab, blkAssign, bgPals, backdrop, W, bw, oy, tw, th, sh, o);

        if (chosenUnits != null)
        {
            // recompute background cost against the final background
            var pxCost = new double[W * H];
            for (int i = 0; i < W * H; i++)
            {
                double d0 = targetLab[i * 3] - bgLab[i * 3];
                double d1 = targetLab[i * 3 + 1] - bgLab[i * 3 + 1];
                double d2 = targetLab[i * 3 + 2] - bgLab[i * 3 + 2];
                pxCost[i] = d0 * d0 + d1 * d1 + d2 * d2;
            }

            var patterns = new List<byte[]>();
            for (int k = 0; k < chosenUnits.Length; k++)
            {
                int u = chosenUnits[k];
                var p = sprPalettes[chosenPal[k]];
                int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
                var pat = tintPats?[k] ?? new byte[npxUnit];
                bool any = tintPats != null;
                for (int j = 0; j < npxUnit && tintPats == null; j++)
                {
                    int px = (y0 + j / 8) * W + x0 + (j % 8);
                    int c = qu[px];
                    int bestK = 0;
                    double bestV = double.MaxValue;
                    for (int s = 0; s < 3; s++)
                        if (D[c][p[s]] < bestV) { bestV = D[c][p[s]]; bestK = s; }
                    if (bestV < pxCost[px]) { pat[j] = (byte)(bestK + 1); any = true; }
                }
                if (!any) continue;

                for (int j = 0; j < npxUnit; j++)
                {
                    if (pat[j] == 0) continue;
                    int px = (y0 + j / 8) * W + x0 + (j % 8);
                    var rgb = NesPalette.UsableRgb[p[pat[j] - 1]];
                    for (int ch = 0; ch < 3; ch++)
                    {
                        final.Rgb[px * 3 + ch] = (byte)rgb[ch];
                        sprImage.Rgb[px * 3 + ch] = (byte)rgb[ch];
                    }
                    sprAlpha[px] = true;
                }
                patterns.Add(pat);
                res.Oam.Add((y0, x0, chosenPal[k]));
            }

            // sprite CHR: in 8x16 mode tiles come in pairs
            var sprTiles = new List<byte[]>();
            var sprMap = new List<int>();
            var seen = new Dictionary<string, int>();
            foreach (var pat in patterns)
            {
                string key = Key(pat);
                if (!seen.TryGetValue(key, out int idx))
                {
                    idx = sprTiles.Count;
                    seen[key] = idx;
                    if (sh == 8) sprTiles.Add(pat);
                    else
                    {
                        sprTiles.Add(pat[..64]);
                        sprTiles.Add(pat[64..]);
                    }
                }
                sprMap.Add(idx);
            }
            res.SprTiles = sprTiles.ToArray();
            res.SprMap = sprMap.ToArray();
            res.SprPalettes = sprPalettes;
        }
        else
        {
            res.SprTiles = Array.Empty<byte[]>();
            res.SprMap = Array.Empty<int>();
        }
        return res;
    }

    static readonly int[] AllColors = Enumerable.Range(0, NU).ToArray();

    /// <summary>4x4 Bayer thresholds in (0, 1).</summary>
    static readonly double[] Bayer4 = new[] { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 }
        .Select(v => (v + 0.5) / 16.0).ToArray();

    /// <summary>
    /// Stretches L between the 1st and 99th percentile to 0..100, so the image uses the
    /// full black-to-white range of a gray or tint ramp; optionally drops chroma.
    /// </summary>
    static void StretchLightness(double[] lab, bool dropChroma)
    {
        int n = lab.Length / 3;
        var ls = new double[n];
        for (int i = 0; i < n; i++) ls[i] = lab[i * 3];
        Array.Sort(ls);
        double lo = ls[(int)(n * 0.01)], hi = ls[(int)(n * 0.99)];
        double scale = hi - lo > 1 ? 100.0 / (hi - lo) : 1.0;
        for (int i = 0; i < n; i++)
        {
            lab[i * 3] = Math.Clamp((lab[i * 3] - lo) * scale, 0, 100);
            if (!dropChroma) continue;
            lab[i * 3 + 1] = 0;
            lab[i * 3 + 2] = 0;
        }
    }

    static string Key(byte[] b)
    {
        var ch = new char[b.Length];
        for (int i = 0; i < b.Length; i++) ch[i] = (char)('0' + b[i]);
        return new string(ch);
    }

    // ==================================================== load and fit
    static Image LoadFitted(string path, int W, int H, string fit)
    {
        var img = Image.Load(path);
        if ((img.Width == W && img.Height == H) || fit == "none")
        {
            if (img.Width == W && img.Height == H) return img;
            var canvas = new Image(W, H);
            for (int y = 0; y < Math.Min(H, img.Height); y++)
                for (int x = 0; x < Math.Min(W, img.Width); x++)
                {
                    var (r, g, b) = img.Get(x, y);
                    int i = (y * W + x) * 3;
                    canvas.Rgb[i] = r; canvas.Rgb[i + 1] = g; canvas.Rgb[i + 2] = b;
                }
            return canvas;
        }

        if (fit == "stretch") return img.Resize(W, H);

        if (fit == "crop")
        {
            double sr = (double)img.Width / img.Height, dr = (double)W / H;
            int cx = 0, cy = 0, cw = img.Width, chh = img.Height;
            if (sr > dr) { cw = (int)(img.Height * dr); cx = (img.Width - cw) / 2; }
            else { chh = (int)(img.Width / dr); cy = (img.Height - chh) / 2; }
            var crop = new Image(cw, chh);
            for (int y = 0; y < chh; y++)
                for (int x = 0; x < cw; x++)
                {
                    var (r, g, b) = img.Get(cx + x, cy + y);
                    int i = (y * cw + x) * 3;
                    crop.Rgb[i] = r; crop.Rgb[i + 1] = g; crop.Rgb[i + 2] = b;
                }
            return crop.Resize(W, H);
        }

        // contain
        double sc = Math.Min((double)W / img.Width, (double)H / img.Height);
        int nw = Math.Max(1, (int)(img.Width * sc)), nh = Math.Max(1, (int)(img.Height * sc));
        var r2 = img.Resize(nw, nh);
        var outImg = new Image(W, H);
        int ox = (W - nw) / 2, oy = (H - nh) / 2;
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                var (rr, gg, bb) = r2.Get(x, y);
                int i = ((oy + y) * W + ox + x) * 3;
                outImg.Rgb[i] = rr; outImg.Rgb[i + 1] = gg; outImg.Rgb[i + 2] = bb;
            }
        return outImg;
    }

    // =========================================================== background
    static double[][] BlockHist(int[] qu, bool[] mask, int W, int bw, int bh, int oy)
    {
        var hist = new double[bw * bh][];
        for (int b = 0; b < bw * bh; b++) hist[b] = new double[NU];
        int H = qu.Length / W;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (!mask[i]) continue;
                hist[((y + oy) / 16) * bw + (x / 16)][qu[i]]++;
            }
        return hist;
    }

    /// <summary>k-medoids over a histogram: ncol colors with a fixed backdrop.</summary>
    static int[] BestColorsFromHist(double[] hist, int fixedC, int ncol = 3, int iters = 10, int[]? cands = null)
    {
        double total = 0;
        foreach (double v in hist) total += v;
        if (total <= 0) return Enumerable.Repeat(fixedC, ncol).ToArray();

        var mincost = new double[NU];
        for (int i = 0; i < NU; i++) mincost[i] = fixedC >= 0 ? D[i][fixedC] : double.MaxValue;

        var taken = new HashSet<int>();
        if (fixedC >= 0) taken.Add(fixedC);
        var chosen = new int[ncol];

        for (int k = 0; k < ncol; k++)
        {
            double best = double.MaxValue;
            int bi = -1;
            foreach (int c in cands ?? AllColors)
            {
                if (taken.Contains(c)) continue;
                double s = 0;
                for (int i = 0; i < NU; i++)
                {
                    if (hist[i] == 0) continue;
                    s += hist[i] * Math.Min(mincost[i], D[i][c]);
                }
                if (s < best) { best = s; bi = c; }
            }
            if (bi < 0) bi = fixedC >= 0 ? fixedC : 0;  // fewer candidates than ncol: repeat a color
            chosen[k] = bi;
            taken.Add(bi);
            for (int i = 0; i < NU; i++) mincost[i] = Math.Min(mincost[i], D[i][bi]);
        }

        for (int iter = 0; iter < iters; iter++)
        {
            int baseOff = fixedC >= 0 ? 1 : 0;
            var all = new int[ncol + baseOff];
            if (baseOff == 1) all[0] = fixedC;
            Array.Copy(chosen, 0, all, baseOff, ncol);

            var lab = new int[NU];
            for (int i = 0; i < NU; i++)
            {
                double best = double.MaxValue;
                for (int k = 0; k < all.Length; k++)
                    if (D[i][all[k]] < best) { best = D[i][all[k]]; lab[i] = k; }
            }

            var busy = new HashSet<int>();
            if (fixedC >= 0) busy.Add(fixedC);
            var next = new int[ncol];
            for (int k = 0; k < ncol; k++)
            {
                var memb = new List<int>();
                for (int i = 0; i < NU; i++)
                    if (lab[i] == k + baseOff && hist[i] > 0) memb.Add(i);
                if (memb.Count == 0) { next[k] = chosen[k]; busy.Add(chosen[k]); continue; }

                var forbidden = new HashSet<int>(busy);
                for (int j = k + 1; j < ncol; j++) forbidden.Add(chosen[j]);

                double best = double.MaxValue;
                int bi = chosen[k];
                foreach (int c in cands ?? AllColors)
                {
                    if (forbidden.Contains(c)) continue;
                    double s = 0;
                    foreach (int m in memb) s += hist[m] * D[m][c];
                    if (s < best) { best = s; bi = c; }
                }
                next[k] = bi;
                busy.Add(bi);
            }
            if (next.SequenceEqual(chosen)) break;
            chosen = next;
        }
        return chosen;
    }

    static double[] PaletteMinCost(int backdrop, int[] cols)
    {
        var mc = new double[NU];
        for (int i = 0; i < NU; i++)
        {
            double m = D[i][backdrop];
            foreach (int c in cols) if (D[i][c] < m) m = D[i][c];
            mc[i] = m;
        }
        return mc;
    }

    static double Dot(double[] a, double[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) if (a[i] != 0) s += a[i] * b[i];
        return s;
    }

    // Master-color fixed palettes -> Usable indices, validated against npal.
    static int[][] ResolveFixedPalettes(int[][]? master, int npal)
    {
        if (master == null) return [];
        if (master.Length > npal)
            throw new ArgumentException($"{master.Length} fixed background palettes exceed the budget of {npal}");
        return master.Select(p =>
        {
            if (p.Length != 3) throw new ArgumentException("a fixed palette needs exactly 3 colors");
            return p.Select(c =>
            {
                int idx = NesPalette.IndexOfMaster(c);
                if (idx < 0) throw new ArgumentException($"color ${c:X2} is not allowed (unsafe on hardware)");
                return idx;
            }).ToArray();
        }).ToArray();
    }

    // Palettes [0, fixedPals.Length) are taken as-is and never refit; blocks
    // can still be assigned to them like any other palette.
    static (int[][] pals, int[] assign, double cost) FitBackground(
        double[][] hist, int backdrop, int npal, int[]? cands = null, int[][]? fixedPals = null, int iters = 12)
    {
        int nblocks = hist.Length;
        var palettes = new List<int[]>();
        int nfixed = fixedPals?.Length ?? 0;

        // seeds: blocks with the highest residual error
        var cur = new double[nblocks];
        var baseCost = new double[NU];
        for (int i = 0; i < NU; i++) baseCost[i] = D[i][backdrop];
        for (int b = 0; b < nblocks; b++) cur[b] = Dot(hist[b], baseCost);

        for (int p = 0; p < nfixed; p++)
        {
            palettes.Add(fixedPals![p]);
            var mc = PaletteMinCost(backdrop, fixedPals[p]);
            for (int b = 0; b < nblocks; b++) cur[b] = Math.Min(cur[b], Dot(hist[b], mc));
        }

        for (int p = nfixed; p < npal; p++)
        {
            int seed = 0;
            for (int b = 1; b < nblocks; b++) if (cur[b] > cur[seed]) seed = b;
            var cols = BestColorsFromHist(hist[seed], backdrop, cands: cands);
            palettes.Add(cols);
            var mc = PaletteMinCost(backdrop, cols);
            for (int b = 0; b < nblocks; b++) cur[b] = Math.Min(cur[b], Dot(hist[b], mc));
        }

        var assign = new int[nblocks];
        double prevTotal = double.NaN;
        double total = 0;

        for (int iter = 0; iter < iters; iter++)
        {
            var mcs = palettes.Select(p => PaletteMinCost(backdrop, p)).ToArray();
            var costs = new double[nblocks][];
            total = 0;
            for (int b = 0; b < nblocks; b++)
            {
                costs[b] = new double[npal];
                double best = double.MaxValue;
                for (int p = 0; p < npal; p++)
                {
                    costs[b][p] = Dot(hist[b], mcs[p]);
                    if (costs[b][p] < best) { best = costs[b][p]; assign[b] = p; }
                }
                total += best;
            }

            for (int p = nfixed; p < npal; p++)
            {
                var sel = new List<int>();
                for (int b = 0; b < nblocks; b++) if (assign[b] == p) sel.Add(b);
                if (sel.Count == 0)
                {
                    int worst = 0;
                    double wv = -1;
                    for (int b = 0; b < nblocks; b++)
                    {
                        double m = costs[b].Min();
                        if (m > wv) { wv = m; worst = b; }
                    }
                    palettes[p] = BestColorsFromHist(hist[worst], backdrop, cands: cands);
                    continue;
                }
                var sum = new double[NU];
                foreach (int b in sel)
                    for (int i = 0; i < NU; i++) sum[i] += hist[b][i];
                palettes[p] = BestColorsFromHist(sum, backdrop, cands: cands);
            }

            if (!double.IsNaN(prevTotal) && Math.Abs(prevTotal - total) < 1e-6) break;
            prevTotal = total;
        }

        var finalMcs = palettes.Select(p => PaletteMinCost(backdrop, p)).ToArray();
        total = 0;
        for (int b = 0; b < nblocks; b++)
        {
            double best = double.MaxValue;
            for (int p = 0; p < npal; p++)
            {
                double c = Dot(hist[b], finalMcs[p]);
                if (c < best) { best = c; assign[b] = p; }
            }
            total += best;
        }
        return (palettes.ToArray(), assign, total);
    }

    static double[][][] PalLab(int[][] pals, int backdrop)
    {
        var r = new double[pals.Length][][];
        for (int p = 0; p < pals.Length; p++)
        {
            r[p] = new double[4][];
            r[p][0] = NesPalette.UsableLab[backdrop];
            for (int k = 0; k < 3; k++) r[p][k + 1] = NesPalette.UsableLab[pals[p][k]];
        }
        return r;
    }

    static double[][][] PalRgb(int[][] pals, int backdrop)
    {
        var r = new double[pals.Length][][];
        for (int p = 0; p < pals.Length; p++)
        {
            r[p] = new double[4][];
            r[p][0] = NesPalette.UsableRgb[backdrop];
            for (int k = 0; k < 3; k++) r[p][k + 1] = NesPalette.UsableRgb[pals[p][k]];
        }
        return r;
    }

    static byte[] RenderBackground(double[] targetLab, int[] blkAssign, double[][][] palLab,
                                   int W, int H, int bw, int oy, string dither, double strength, bool lumaOnly = false)
    {
        // lumaOnly (tint mode): match and diffuse lightness only; the hue comes from the block's ramp
        double cw = lumaOnly ? 0 : 1;
        var idx = new byte[W * H];
        if (dither != "fs")
        {
            // Ordered: shift L by a Bayer threshold scaled to the palette's widest
            // lightness gap, then take the nearest color. The pattern repeats every
            // 4px, so flat areas still produce identical (deduplicated) tiles.
            bool ordered = dither == "ordered";
            var spread = new double[palLab.Length];
            for (int p = 0; p < palLab.Length; p++)
            {
                var ls = palLab[p].Select(c => c[0]).OrderBy(v => v).ToArray();
                for (int k = 1; k < ls.Length; k++) spread[p] = Math.Max(spread[p], ls[k] - ls[k - 1]);
            }

            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    int pi = blkAssign[((y + oy) / 16) * bw + (x / 16)];
                    var pal = palLab[pi];
                    double l = targetLab[i * 3];
                    if (ordered) l += (Bayer4[(y & 3) * 4 + (x & 3)] - 0.5) * spread[pi] * strength;
                    double best = double.MaxValue;
                    int bk = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        double d0 = l - pal[k][0];
                        double d1 = targetLab[i * 3 + 1] - pal[k][1];
                        double d2 = targetLab[i * 3 + 2] - pal[k][2];
                        double d = d0 * d0 + cw * (d1 * d1 + d2 * d2);
                        if (d < best) { best = d; bk = k; }
                    }
                    idx[i] = (byte)bk;
                }
            return idx;
        }

        var work = (double[])targetLab.Clone();
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                var pal = palLab[blkAssign[((y + oy) / 16) * bw + (x / 16)]];
                double best = double.MaxValue;
                int bk = 0;
                for (int k = 0; k < 4; k++)
                {
                    double d0 = work[i * 3] - pal[k][0];
                    double d1 = work[i * 3 + 1] - pal[k][1];
                    double d2 = work[i * 3 + 2] - pal[k][2];
                    double d = d0 * d0 + cw * (d1 * d1 + d2 * d2);
                    if (d < best) { best = d; bk = k; }
                }
                idx[i] = (byte)bk;

                double e0 = (work[i * 3] - pal[bk][0]) * strength;
                double e1 = (work[i * 3 + 1] - pal[bk][1]) * strength * cw;
                double e2 = (work[i * 3 + 2] - pal[bk][2]) * strength * cw;

                void Add(int xx, int yy, double f)
                {
                    if (xx < 0 || xx >= W || yy < 0 || yy >= H) return;
                    int j = (yy * W + xx) * 3;
                    work[j] += e0 * f; work[j + 1] += e1 * f; work[j + 2] += e2 * f;
                }
                Add(x + 1, y, 0.4375);
                Add(x - 1, y + 1, 0.1875);
                Add(x, y + 1, 0.3125);
                Add(x + 1, y + 1, 0.0625);
            }
        return idx;
    }

    // ============================================================== sprites
    static double[][] MakeUnitsD(double[] map, int W, int tw, int sh, int nUnits, int npx)
    {
        var r = new double[nUnits][];
        for (int u = 0; u < nUnits; u++)
        {
            r[u] = new double[npx];
            int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
            for (int j = 0; j < npx; j++) r[u][j] = map[(y0 + j / 8) * W + x0 + (j % 8)];
        }
        return r;
    }

    static int[][] MakeUnitsI(int[] map, int W, int tw, int sh, int nUnits, int npx)
    {
        var r = new int[nUnits][];
        for (int u = 0; u < nUnits; u++)
        {
            r[u] = new int[npx];
            int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
            for (int j = 0; j < npx; j++) r[u][j] = map[(y0 + j / 8) * W + x0 + (j % 8)];
        }
        return r;
    }

    /// <summary>
    /// Sprite units (8x8 or 8x16) grouped by 16x16 metatile (same bw*bh as
    /// the background palettes in FitBackground). A metatile gets either all
    /// of its units with one shared palette (up to 7 colors over the whole
    /// block: 4 background + 3 sprite) or none.
    ///
    /// Units in tile row 0 are excluded: OAM.y is stored minus 1, so a sprite
    /// can't appear on scanline 0, and counting such a unit would overstate
    /// the block's gain.
    /// </summary>
    static List<int>[] BuildBlockUnits(int bw, int bh, int tw, int unitRows, int sh, int offsetTiles)
    {
        var blockUnits = new List<int>[bw * bh];
        for (int i = 0; i < blockUnits.Length; i++) blockUnits[i] = new List<int>();

        int rowsPerUnit = sh / 8;
        for (int uy = 0; uy < unitRows; uy++)
        {
            int tileY0 = uy * rowsPerUnit;
            if (tileY0 == 0) continue;
            int by = (tileY0 + offsetTiles) / 2;
            if (by >= bh) continue;
            for (int ux = 0; ux < tw; ux++)
            {
                int bx = ux / 2;
                blockUnits[by * bw + bx].Add(uy * tw + ux);
            }
        }
        return blockUnits;
    }

    static double UnitCost(int[] u, double[] bg, int[] pal)
    {
        double s = 0;
        for (int j = 0; j < u.Length; j++)
        {
            var row = D[u[j]];
            double m = Math.Min(Math.Min(row[pal[0]], row[pal[1]]), row[pal[2]]);
            s += Math.Min(bg[j], m);
        }
        return s;
    }

    /// <summary>3 sprite palette colors; a pixel may stay transparent.</summary>
    static int[] FitSpritePalette(int[][] cu, double[][] cbg, IList<int> units, int ncol = 3, int iters = 8, int[]? cands = null)
    {
        int n = 0;
        foreach (int t in units) n += cu[t].Length;
        var col = new int[n];
        var bg = new double[n];
        int w = 0;
        foreach (int t in units)
            for (int j = 0; j < cu[t].Length; j++) { col[w] = cu[t][j]; bg[w] = cbg[t][j]; w++; }

        var mincost = (double[])bg.Clone();
        var taken = new HashSet<int>();
        var chosen = new int[ncol];

        for (int k = 0; k < ncol; k++)
        {
            double best = double.MaxValue;
            int bi = (cands ?? AllColors)[0];
            foreach (int c in cands ?? AllColors)
            {
                if (taken.Contains(c)) continue;
                double s = 0;
                for (int i = 0; i < n; i++)
                {
                    double d = D[col[i]][c];
                    s += d < mincost[i] ? d : mincost[i];
                }
                if (s < best) { best = s; bi = c; }
            }
            chosen[k] = bi;
            taken.Add(bi);
            for (int i = 0; i < n; i++) mincost[i] = Math.Min(mincost[i], D[col[i]][bi]);
        }

        for (int iter = 0; iter < iters; iter++)
        {
            var next = new int[ncol];
            var busy = new HashSet<int>();
            var members = new List<int>[ncol];
            for (int k = 0; k < ncol; k++) members[k] = new List<int>();

            for (int i = 0; i < n; i++)
            {
                int bk = 0;
                double bv = double.MaxValue;
                for (int k = 0; k < ncol; k++)
                    if (D[col[i]][chosen[k]] < bv) { bv = D[col[i]][chosen[k]]; bk = k; }
                if (bv < bg[i]) members[bk].Add(i);
            }

            for (int k = 0; k < ncol; k++)
            {
                if (members[k].Count == 0) { next[k] = chosen[k]; busy.Add(chosen[k]); continue; }
                var forbidden = new HashSet<int>(busy);
                for (int j = k + 1; j < ncol; j++) forbidden.Add(chosen[j]);

                // sum of distances from cluster members to each candidate
                var sums = new double[NU];
                foreach (int i in members[k])
                {
                    var row = D[col[i]];
                    for (int c = 0; c < NU; c++) sums[c] += row[c];
                }
                double best = double.MaxValue;
                int bi = chosen[k];
                foreach (int c in cands ?? AllColors)
                {
                    if (forbidden.Contains(c)) continue;
                    if (sums[c] < best) { best = sums[c]; bi = c; }
                }
                next[k] = bi;
                busy.Add(bi);
            }
            if (next.SequenceEqual(chosen)) break;
            chosen = next;
        }
        return chosen;
    }

    static (List<int[]> pals, int[] assign, double[] cost) FitSprites(
        int[][] cu, double[][] cbg, int npal, int[]? cands = null, int iters = 10)
    {
        int T = cu.Length;
        var palettes = new List<int[]>();

        var cur = new double[T];
        for (int t = 0; t < T; t++) { double s = 0; foreach (double v in cbg[t]) s += v; cur[t] = s; }

        for (int p = 0; p < npal; p++)
        {
            int seed = 0;
            for (int t = 1; t < T; t++) if (cur[t] > cur[seed]) seed = t;
            var cols = FitSpritePalette(cu, cbg, new[] { seed }, cands: cands);
            palettes.Add(cols);
            for (int t = 0; t < T; t++) cur[t] = Math.Min(cur[t], UnitCost(cu[t], cbg[t], cols));
        }

        var assign = new int[T];
        for (int iter = 0; iter < iters; iter++)
        {
            var costs = new double[T][];
            bool changed = false;
            for (int t = 0; t < T; t++)
            {
                costs[t] = new double[npal];
                double best = double.MaxValue;
                int bp = 0;
                for (int p = 0; p < npal; p++)
                {
                    costs[t][p] = UnitCost(cu[t], cbg[t], palettes[p]);
                    if (costs[t][p] < best) { best = costs[t][p]; bp = p; }
                }
                if (assign[t] != bp) { assign[t] = bp; changed = true; }
            }

            for (int p = 0; p < npal; p++)
            {
                var sel = new List<int>();
                for (int t = 0; t < T; t++) if (assign[t] == p) sel.Add(t);
                if (sel.Count == 0)
                {
                    int worst = 0;
                    double wv = -1;
                    for (int t = 0; t < T; t++)
                    {
                        double m = costs[t].Min();
                        if (m > wv) { wv = m; worst = t; }
                    }
                    sel.Add(worst);
                }
                palettes[p] = FitSpritePalette(cu, cbg, sel, cands: cands);
            }
            if (!changed) break;
        }

        var cost = new double[T];
        for (int t = 0; t < T; t++)
        {
            double best = double.MaxValue;
            int bp = 0;
            for (int p = 0; p < npal; p++)
            {
                double c = UnitCost(cu[t], cbg[t], palettes[p]);
                if (c < best) { best = c; bp = p; }
            }
            cost[t] = best;
            assign[t] = bp;
        }
        return (palettes, assign, cost);
    }

    // ======================================================= tile reduction
    /// <summary>
    /// Reduces the pattern set to limit tiles via greedy facility location:
    /// each step adds the tile that most reduces total substitution error,
    /// measured in each cell's own palette.
    /// </summary>
    public static (byte[][] tiles, int[] cellTile) ReduceTiles(
        byte[][] patterns, int[] cellPal, double[][][] palLab, int limit, bool reserveBlank)
    {
        int N = patterns.Length;
        var map = new Dictionary<string, int>();
        var uniq = new List<byte[]>();
        var inv = new int[N];
        for (int i = 0; i < N; i++)
        {
            string k = Key(patterns[i]);
            if (!map.TryGetValue(k, out int idx))
            {
                idx = uniq.Count;
                map[k] = idx;
                uniq.Add(patterns[i]);
            }
            inv[i] = idx;
        }

        int J = uniq.Count;
        if (J <= limit && !reserveBlank)
            return (uniq.ToArray(), inv);

        // err[c*J + j] -- error of replacing cell c's pattern with pattern j
        var err = new float[(long)N * J <= int.MaxValue ? N * J : 0];
        if (err.Length == 0) throw new InvalidOperationException("too many tiles");

        int npal = palLab.Length;
        var dp = new double[npal][];
        for (int p = 0; p < npal; p++)
        {
            dp[p] = new double[16];
            for (int u = 0; u < 4; u++)
                for (int v = 0; v < 4; v++)
                    dp[p][u * 4 + v] = NesPalette.LabDist2(palLab[p][u], palLab[p][v]);
        }

        int npx = patterns[0].Length;
        Parallel.For(0, N, c =>
        {
            var a = patterns[c];
            var d = dp[cellPal[c]];
            int off = c * J;
            for (int j = 0; j < J; j++)
            {
                var b = uniq[j];
                double s = 0;
                for (int k = 0; k < npx; k++) s += d[a[k] * 4 + b[k]];
                err[off + j] = (float)s;
            }
        });

        var chosen = new List<int>();
        var chosenSet = new HashSet<int>();
        var best = new float[N];
        Array.Fill(best, float.MaxValue);

        if (reserveBlank)
        {
            int j0 = -1;
            for (int j = 0; j < J; j++)
            {
                bool blank = true;
                foreach (byte v in uniq[j]) if (v != 0) { blank = false; break; }
                if (blank) { j0 = j; break; }
            }
            if (j0 < 0) j0 = 0;
            chosen.Add(j0);
            chosenSet.Add(j0);
            for (int c = 0; c < N; c++) best[c] = Math.Min(best[c], err[c * J + j0]);
        }

        while (chosen.Count < limit && chosen.Count < J)
        {
            var gain = new double[J];
            Parallel.For(0, J, j =>
            {
                if (chosenSet.Contains(j)) { gain[j] = -1; return; }
                double g = 0;
                for (int c = 0; c < N; c++)
                {
                    double diff = best[c] - err[c * J + j];
                    if (diff > 0) g += diff;
                }
                gain[j] = g;
            });

            int pick = 0;
            double bestGain = double.MinValue;
            for (int j = 0; j < J; j++) if (gain[j] > bestGain) { bestGain = gain[j]; pick = j; }

            if (bestGain <= 0 && chosen.Count > 0)
            {
                // no more gain -- fill with any not-yet-chosen tile
                int rest = -1;
                for (int j = 0; j < J; j++) if (!chosenSet.Contains(j)) { rest = j; break; }
                if (rest < 0) break;
                pick = rest;
            }
            chosen.Add(pick);
            chosenSet.Add(pick);
            for (int c = 0; c < N; c++) best[c] = Math.Min(best[c], err[c * J + pick]);
        }

        var tiles = chosen.Select(j => uniq[j]).ToArray();
        var cellTile = new int[N];
        for (int c = 0; c < N; c++)
        {
            double bv = double.MaxValue;
            int bi = 0;
            for (int k = 0; k < chosen.Count; k++)
            {
                float e = err[c * J + chosen[k]];
                if (e < bv) { bv = e; bi = k; }
            }
            cellTile[c] = bi;
        }
        return (tiles, cellTile);
    }
}
