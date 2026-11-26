namespace NSF2NES.Png2Chr;

// Tint mode: every free background palette is a lightness ramp of one NES hue
// (backdrop + 3 of $0h/$1h/$2h/$3h/$30). Lightness is dithered at full
// resolution like grayscale; only the hue is chosen per 16x16 block, which the
// eye notices far less than lightness steps (cf. chroma subsampling).
public static partial class Converter
{
    /// <summary>Candidate ramps (Usable indices): for each hue $x1-$xC, every 3-color subset of $0h/$1h/$2h/$3h/$30.</summary>
    static readonly (int[] cols, int hue)[] TintRamps = BuildTintRamps();

    // Tuned by eye on real covers. Target chroma is boosted when scoring ramps because
    // NES hues are far more saturated than typical art; without it the gray palette wins
    // most blocks. Dither noise is partly blurred by the eye, hence weight < 1.
    const double ChromaBoost = 2.0;
    const double DitherNoiseWeight = 0.5;
    // Seam penalty per 16px block edge, relative to per-pixel color error; higher = larger,
    // calmer hue regions at the cost of hue accuracy. Above ~4 blocks drift to in-between
    // hues (cheaper seams), e.g. magenta between red and blue.
    const double SeamWeight = 2.0;
    // Tint sprites (FitTintSprites): penalty for a sprite edge cutting through an object
    // that continues outside it (above ~4 large regions get dropped entirely), and the
    // width of the dithered fade at such an edge.
    const double SpriteLeakWeight = 2.0;
    const double SpriteFeatherPx = 4;
    // Lightness error weight for sprite costs: with ChromaBoost alone, a saturated ramp
    // whose top is far too dark (flat fill) beats a lighter, less saturated one.
    const double SpriteLightWeight = 3;

    static (int[], int)[] BuildTintRamps()
    {
        var list = new List<(int[], int)>();
        for (int h = 1; h <= 0x0C; h++)
        {
            int[] levels = [0x00 + h, 0x10 + h, 0x20 + h, 0x30 + h, 0x30];
            for (int i = 0; i < levels.Length; i++)
                for (int j = i + 1; j < levels.Length; j++)
                    for (int k = j + 1; k < levels.Length; k++)
                        list.Add((new[] { levels[i], levels[j], levels[k] }.Select(NesPalette.IndexOfMaster).ToArray(), h));
        }
        return list.ToArray();
    }

    /// <summary>
    /// NES hue column ($x1-$xC) with the most chroma in the image: each pixel votes for the
    /// column nearest its Lab hue angle, weighted by its chroma. A vector mean would land
    /// between two strong hues (blue + red -> violet), a histogram peak doesn't.
    /// </summary>
    static int DominantHue(double[] lab)
    {
        var angle = new double[13];
        for (int h = 1; h <= 0x0C; h++)
        {
            var c = NesPalette.UsableLab[NesPalette.IndexOfMaster(0x10 + h)];
            angle[h] = Math.Atan2(c[2], c[1]);
        }
        var votes = new double[13];
        for (int i = 0; i < lab.Length; i += 3)
        {
            double a = lab[i + 1], b = lab[i + 2];
            double chroma = Math.Sqrt(a * a + b * b);
            if (chroma < 1e-6) continue;
            double t = Math.Atan2(b, a);
            int best = 1;
            double bd = double.MaxValue;
            for (int h = 1; h <= 0x0C; h++)
            {
                double d = Math.Abs(Math.IEEERemainder(t - angle[h], 2 * Math.PI));
                if (d < bd) { bd = d; best = h; }
            }
            votes[best] += chroma;
        }
        int peak = 1;
        for (int h = 2; h <= 0x0C; h++) if (votes[h] > votes[peak]) peak = h;
        return peak;
    }

    /// <summary>
    /// Picks <paramref name="hues"/> ramps by exhaustive search. A pixel's cost under a ramp
    /// is its Lab distance to the ramp color interpolated at the pixel's lightness - what
    /// lightness dithering between the two neighboring ramp entries will show.
    /// hues = 1: the hue is <see cref="DominantHue"/>, only its levels are searched, and the
    /// whole image uses that one ramp. hues > 1: blocks choose among the chosen ramps and the
    /// fixed palettes (the text grays in NSF2NES), with a penalty for hue seams between
    /// neighbors (<see cref="AssignWithSeams"/>).
    /// Palette order: fixed, chosen ramps, then copies of the last ramp up to npal.
    /// </summary>
    static (int[][] pals, int[] assign) FitTint(double[] targetLab, int W, int bw, int bh, int oy,
                                                 int backdrop, int hues, int npal, int[][] fixedPals)
    {
        int nfixed = fixedPals.Length;
        if (hues < 1 || nfixed + hues > npal)
            throw new ArgumentException($"tint needs 1..{npal - nfixed} hues, got {hues}");

        var options = fixedPals.Concat(TintRamps.Select(r => r.cols)).ToArray();
        int nopt = options.Length;
        int nblocks = bw * bh;
        int H = targetLab.Length / 3 / W;

        // per-option colors sorted by lightness, backdrop included
        var optLab = options.Select(p => p.Append(backdrop)
            .Select(c => NesPalette.UsableLab[c]).OrderBy(c => c[0]).ToArray()).ToArray();

        var cost = new double[nblocks][];
        for (int b = 0; b < nblocks; b++) cost[b] = new double[nopt];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 3;
                var row = cost[((y + oy) / 16) * bw + (x / 16)];
                for (int r = 0; r < nopt; r++)
                    row[r] += RampCost(targetLab[i], targetLab[i + 1] * ChromaBoost, targetLab[i + 2] * ChromaBoost, optLab[r]);
            }

        if (hues == 1)
        {
            int hue = DominantHue(targetLab);
            int bestR = -1;
            double bestC = double.MaxValue;
            for (int r = nfixed; r < nopt; r++)
            {
                if (TintRamps[r - nfixed].hue != hue) continue;
                double c = 0;
                for (int b = 0; b < nblocks; b++) c += cost[b][r];
                if (c < bestC) { bestC = c; bestR = r; }
            }
            var pals1 = new int[npal][];
            for (int p = 0; p < npal; p++) pals1[p] = p < nfixed ? fixedPals[p] : options[bestR];
            return (pals1, Enumerable.Repeat(nfixed, nblocks).ToArray());
        }

        // Exhaustive search over ramp combinations with independent per-block choice.
        // Seams are left out on purpose: they would favor washed-out ramps (low mean
        // chroma = cheap seams); they only steer the block assignment below.
        var fixedMin = new double[nblocks];
        for (int b = 0; b < nblocks; b++)
        {
            fixedMin[b] = double.MaxValue;
            for (int r = 0; r < nfixed; r++) fixedMin[b] = Math.Min(fixedMin[b], cost[b][r]);
        }

        int[] bestPick = null;
        double bound = double.MaxValue;
        var pick = new int[hues];
        void Search(int depth, int from)
        {
            if (depth == hues)
            {
                double total = 0;
                for (int b = 0; b < nblocks && total < bound; b++)
                {
                    double m = fixedMin[b];
                    foreach (int r in pick) if (cost[b][r] < m) m = cost[b][r];
                    total += m;
                }
                if (total < bound) { bound = total; bestPick = (int[])pick.Clone(); }
                return;
            }
            for (int r = from; r < nopt; r++) { pick[depth] = r; Search(depth + 1, r + 1); }
        }
        Search(0, nfixed);

        // seam cost per pair of options: squared chroma distance of their mean colors
        // (lightness is dithered continuously across blocks, only the hue jumps)
        var meanAb = options.Select(p => new[]
        {
            p.Average(c => NesPalette.UsableLab[c][1]),
            p.Average(c => NesPalette.UsableLab[c][2]),
        }).ToArray();
        double Seam(int r, int q)
        {
            double da = meanAb[r][0] - meanAb[q][0], db = meanAb[r][1] - meanAb[q][1];
            return SeamWeight * 16 * (da * da + db * db);
        }

        int[] slotOpt = Enumerable.Range(0, nfixed).Concat(bestPick).ToArray();
        int[] assign = AssignWithSeams(cost, slotOpt, bw, bh, Seam);

        var pals = new int[npal][];
        for (int p = 0; p < npal; p++)
            pals[p] = p < nfixed ? fixedPals[p] : options[bestPick[Math.Min(p - nfixed, hues - 1)]];
        return (pals, assign);
    }

    /// <summary>
    /// Block -> palette slot assignment minimizing block cost plus <paramref name="seam"/> on
    /// every 4-neighbor edge whose slots differ (Potts-like model), by iterated conditional
    /// modes from the independent per-block optimum. A local optimum, good enough on 8x8 blocks.
    /// </summary>
    static int[] AssignWithSeams(double[][] cost, int[] slotOpt, int bw, int bh, Func<int, int, double> seam)
    {
        int n = bw * bh, ns = slotOpt.Length;
        var assign = new int[n];
        for (int b = 0; b < n; b++)
            for (int s = 1; s < ns; s++)
                if (cost[b][slotOpt[s]] < cost[b][slotOpt[assign[b]]]) assign[b] = s;

        var seamTab = new double[ns, ns];
        for (int s = 0; s < ns; s++)
            for (int t = 0; t < ns; t++)
                seamTab[s, t] = s == t ? 0 : seam(slotOpt[s], slotOpt[t]);

        var nb = new int[4];
        int Neighbors(int b)
        {
            int k = 0, x = b % bw, y = b / bw;
            if (x > 0) nb[k++] = b - 1;
            if (x < bw - 1) nb[k++] = b + 1;
            if (y > 0) nb[k++] = b - bw;
            if (y < bh - 1) nb[k++] = b + bw;
            return k;
        }

        for (int sweep = 0; sweep < 20; sweep++)
        {
            bool changed = false;
            for (int b = 0; b < n; b++)
            {
                int k = Neighbors(b);
                int bestS = assign[b];
                double bestV = double.MaxValue;
                for (int s = 0; s < ns; s++)
                {
                    double v = cost[b][slotOpt[s]];
                    for (int j = 0; j < k; j++) v += seamTab[s, assign[nb[j]]];
                    if (v < bestV) { bestV = v; bestS = s; }
                }
                if (bestS != assign[b]) { assign[b] = bestS; changed = true; }
            }
            if (!changed) break;
        }
        return assign;
    }

    /// <summary>
    /// Tint-mode sprite layer: color accents that follow object contours, not the 16x16 grid.
    /// Sprite palettes are hue ramps too. A sprite pixel is opaque only where the target is
    /// modeled better by the sprite's ramp than by its block's background ramp (same
    /// <see cref="RampCost"/> model, so the decision is by hue, not by dither noise); opaque
    /// pixels dither lightness within the ramp like the background. Allocation is per unit
    /// (one 8x8 or 8x16 sprite), greedy by gain, within the OAM and per-scanline budgets.
    /// Returns units, their palette, the palettes, and each unit's pattern (0 = transparent).
    /// </summary>
    static (int[] units, int[] pal, List<int[]> pals, byte[][] pats) FitTintSprites(
        double[] targetLab, int[] blkAssign, int[][] bgPals, int backdrop,
        int W, int bw, int oy, int tw, int th, int sh, Options o)
    {
        int H = th * 8, unitRows = th / (sh / 8), nUnits = unitRows * tw, npx = 8 * sh;
        int nr = TintRamps.Length;

        var bgLab = bgPals.Select(p => p.Append(backdrop)
            .Select(c => NesPalette.UsableLab[c]).OrderBy(c => c[0]).ToArray()).ToArray();
        var sprLab = TintRamps.Select(r => r.cols
            .Select(c => NesPalette.UsableLab[c]).OrderBy(c => c[0]).ToArray()).ToArray();

        // per pixel: background cost; per unit and ramp: gain = sum of positive
        // (background - sprite) cost over the unit's pixels
        var bgCost = new double[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                bgCost[i] = SprCost(targetLab[i * 3], targetLab[i * 3 + 1] * ChromaBoost,
                    targetLab[i * 3 + 2] * ChromaBoost, bgLab[blkAssign[((y + oy) / 16) * bw + (x / 16)]]);
            }

        var gain = new double[nUnits][];
        for (int u = 0; u < nUnits; u++)
        {
            gain[u] = new double[nr];
            int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
            if (y0 == 0) continue; // OAM y is stored minus 1: no sprite on scanline 0
            for (int j = 0; j < npx; j++)
            {
                int i = (y0 + j / 8) * W + x0 + (j % 8);
                double l = targetLab[i * 3], a = targetLab[i * 3 + 1] * ChromaBoost, b = targetLab[i * 3 + 2] * ChromaBoost;
                for (int r = 0; r < nr; r++)
                {
                    double g = bgCost[i] - SprCost(l, a, b, sprLab[r]);
                    if (g > 0) gain[u][r] += g;
                }
            }
        }

        // Sprite palettes: greedily add the ramp that most raises the value of the
        // best MaxSprites units (each unit taking its best ramp in the set).
        var chosen = new List<int>();
        double Value(List<int> set)
        {
            var best = new double[nUnits];
            for (int u = 0; u < nUnits; u++)
                foreach (int r in set) best[u] = Math.Max(best[u], gain[u][r]);
            return best.OrderByDescending(v => v).Take(o.MaxSprites).Sum();
        }
        double cur = 0;
        while (chosen.Count < o.SprPalettes)
        {
            int bestR = -1;
            double bestV = cur;
            for (int r = 0; r < nr; r++)
            {
                if (chosen.Contains(r)) continue;
                chosen.Add(r);
                double v = Value(chosen);
                chosen.RemoveAt(chosen.Count - 1);
                if (v > bestV) { bestV = v; bestR = r; }
            }
            if (bestR < 0) break;
            chosen.Add(bestR);
            cur = bestV;
        }
        if (chosen.Count == 0) return (null, null, null, null);

        // units: greedy by score = own gain - leaks to unpicked neighbors + leaks of picked
        // neighbors this unit closes. A leak is a sprite edge cutting through an object
        // that continues outside it: a straight 8px seam (the 8x8 squares otherwise left
        // around large color regions). Its weight is the gain the outside pixels would
        // get from the same ramp, so faint continuations barely count.
        var unitPal = new int[nUnits];
        var unitGain = new double[nUnits];
        for (int u = 0; u < nUnits; u++)
            for (int k = 0; k < chosen.Count; k++)
                if (gain[u][chosen[k]] > unitGain[u]) { unitGain[u] = gain[u][chosen[k]]; unitPal[u] = k; }

        double Gain(int r, int i)
        {
            double g = bgCost[i] - SprCost(targetLab[i * 3], targetLab[i * 3 + 1] * ChromaBoost,
                targetLab[i * 3 + 2] * ChromaBoost, sprLab[r]);
            return g > 0 ? g : 0;
        }

        // leak[u][s] toward neighbor[u][s] (left, right, up, down; -1 = image edge)
        var neighbor = new int[nUnits][];
        var leak = new double[nUnits][];
        for (int u = 0; u < nUnits; u++)
        {
            int ux = u % tw, uy = u / tw, x0 = ux * 8, y0 = uy * sh;
            neighbor[u] = [ux > 0 ? u - 1 : -1, ux < tw - 1 ? u + 1 : -1, uy > 0 ? u - tw : -1, uy < unitRows - 1 ? u + tw : -1];
            leak[u] = new double[4];
            int r = chosen[unitPal[u]];
            for (int s = 0; s < 4; s++)
            {
                if (neighbor[u][s] < 0) continue;
                int len = s < 2 ? sh : 8;
                for (int t = 0; t < len; t++)
                {
                    (int px, int py, int qx, int qy) = s switch
                    {
                        0 => (x0, y0 + t, x0 - 1, y0 + t),
                        1 => (x0 + 7, y0 + t, x0 + 8, y0 + t),
                        2 => (x0 + t, y0, x0 + t, y0 - 1),
                        _ => (x0 + t, y0 + sh - 1, x0 + t, y0 + sh),
                    };
                    if (Gain(r, py * W + px) > 0) leak[u][s] += Gain(r, qy * W + qx);
                }
            }
        }

        var rowUsed = new int[th];
        var picked = new bool[nUnits];
        var units = new List<int>();
        while (units.Count < o.MaxSprites)
        {
            int best = -1;
            double bestScore = o.MinGain;
            for (int u = 0; u < nUnits; u++)
            {
                if (picked[u] || unitGain[u] <= o.MinGain) continue;
                int r0 = (u / tw) * (sh / 8);
                bool ok = true;
                for (int r = r0; r < r0 + sh / 8; r++)
                    if (o.MaxPerScanline > 0 && rowUsed[r] >= o.MaxPerScanline) ok = false;
                if (!ok) continue;
                double score = unitGain[u];
                for (int s = 0; s < 4; s++)
                {
                    int v = neighbor[u][s];
                    if (v < 0) continue;
                    if (picked[v]) score += SpriteLeakWeight * leak[v][s ^ 1];
                    else score -= SpriteLeakWeight * leak[u][s];
                }
                if (score > bestScore) { bestScore = score; best = u; }
            }
            if (best < 0) break;
            picked[best] = true;
            int rb = (best / tw) * (sh / 8);
            for (int r = rb; r < rb + sh / 8; r++) rowUsed[r]++;
            units.Add(best);
        }
        if (units.Count == 0) return (null, null, null, null);

        // Patterns: opaque where the sprite ramp wins, color by Bayer-dithered lightness.
        // Where the object continues past an edge into an unpicked unit, opacity fades over
        // the last SpriteFeatherPx pixels (Bayer threshold), so the cut is a dithered
        // transition instead of a straight line. Checked per row/column at that edge.
        // Pixels lighter than the ramp's top fade the same way toward the (lighter)
        // background below, so highlights mix top color + background instead of going flat.
        var pats = new byte[units.Count][];
        for (int k = 0; k < units.Count; k++)
        {
            int u = units[k];
            int r = chosen[unitPal[u]];
            double[][] lab = TintRamps[r].cols.Select(c => NesPalette.UsableLab[c]).ToArray();
            double topL = lab.Max(c => c[0]);
            double spread = Math.Max(1, (topL - lab.Min(c => c[0])) / 2);
            int y0 = (u / tw) * sh, x0 = (u % tw) * 8;
            var pat = new byte[npx];
            for (int j = 0; j < npx; j++)
            {
                int x = x0 + (j % 8), y = y0 + j / 8, i = y * W + x;
                double l = targetLab[i * 3], a = targetLab[i * 3 + 1] * ChromaBoost, b = targetLab[i * 3 + 2] * ChromaBoost;
                if (SprCost(l, a, b, sprLab[r]) >= bgCost[i]) continue;
                double alpha = 1;
                void Fade(int side, int dist, int qx, int qy)
                {
                    int v = neighbor[u][side];
                    if (v >= 0 && !picked[v] && Gain(r, qy * W + qx) > 0)
                        alpha = Math.Min(alpha, (dist + 0.5) / SpriteFeatherPx);
                }
                Fade(0, x - x0, x0 - 1, y);
                Fade(1, x0 + 7 - x, x0 + 8, y);
                Fade(2, y - y0, x, y0 - 1);
                Fade(3, y0 + sh - 1 - y, x, y0 + sh);
                double bgTopL = bgLab[blkAssign[((y + oy) / 16) * bw + (x / 16)]][^1][0];
                if (l > topL && bgTopL > topL)
                    alpha = Math.Min(alpha, 1 - Math.Min(1, (l - topL) / (bgTopL - topL)));
                if (Bayer4[(y & 3) * 4 + (x & 3)] >= alpha) continue;
                double ld = l + (Bayer4[(y & 3) * 4 + (x & 3)] - 0.5) * spread * o.DitherStrength;
                int bk = 0;
                for (int s = 1; s < 3; s++)
                    if (Math.Abs(ld - lab[s][0]) < Math.Abs(ld - lab[bk][0])) bk = s;
                pat[j] = (byte)(bk + 1);
            }
            pats[k] = pat;
        }

        return (units.ToArray(), units.Select(u => unitPal[u]).ToArray(),
                chosen.Select(r => TintRamps[r].cols).ToList(), pats);
    }

    // Squared error of the dithered mix: mean-color error plus the mix's own
    // variance t(1-t)*gap^2, so wide gaps between ramp levels (coarse noise) cost more.
    static double RampCost(double l, double a, double b, double[][] ramp, double lightWeight = 1)
    {
        double[] c = ramp[^1];
        double cl = c[0], ca = c[1], cb = c[2], noise = 0;
        if (l <= ramp[0][0]) { cl = ramp[0][0]; ca = ramp[0][1]; cb = ramp[0][2]; }
        else
            for (int k = 1; k < ramp.Length; k++)
            {
                if (l > ramp[k][0]) continue;
                double[] lo = ramp[k - 1], hi = ramp[k];
                double span = hi[0] - lo[0];
                double t = span > 1e-9 ? (l - lo[0]) / span : 1;
                cl = l;
                ca = lo[1] + (hi[1] - lo[1]) * t;
                cb = lo[2] + (hi[2] - lo[2]) * t;
                noise = t * (1 - t) * NesPalette.LabDist2(lo, hi);
                break;
            }
        double d0 = l - cl, d1 = a - ca, d2 = b - cb;
        return lightWeight * d0 * d0 + d1 * d1 + d2 * d2 + DitherNoiseWeight * noise;
    }

    static double SprCost(double l, double a, double b, double[][] ramp) =>
        RampCost(l, a, b, ramp, SpriteLightWeight);
}
