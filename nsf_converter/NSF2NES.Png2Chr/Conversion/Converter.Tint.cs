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
    /// whole image uses that one ramp. hues > 1: each block takes the cheapest
    /// of the chosen ramps and the fixed palettes (the text grays in NSF2NES).
    /// Palette order: fixed, chosen ramps, then copies of the last ramp up to npal.
    /// </summary>
    static (int[][] pals, int[] assign) FitTint(double[] targetLab, int W, int bw, int bh,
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
                var row = cost[(y / 16) * bw + (x / 16)];
                for (int r = 0; r < nopt; r++)
                    row[r] += RampCost(targetLab[i], targetLab[i + 1] * ChromaBoost, targetLab[i + 2] * ChromaBoost, optLab[r]);
            }

        // exhaustive search over hue-ramp combinations (indices >= nfixed)
        var fixedMin = new double[nblocks];
        for (int b = 0; b < nblocks; b++)
        {
            fixedMin[b] = double.MaxValue;
            if (hues > 1)
                for (int r = 0; r < nfixed; r++) fixedMin[b] = Math.Min(fixedMin[b], cost[b][r]);
        }

        int hue = hues == 1 ? DominantHue(targetLab) : 0;
        int[] best = null;
        double bestTotal = double.MaxValue;
        var pick = new int[hues];
        void Search(int depth, int from)
        {
            if (depth == hues)
            {
                double total = 0;
                for (int b = 0; b < nblocks && total < bestTotal; b++)
                {
                    double m = fixedMin[b];
                    foreach (int r in pick) if (cost[b][r] < m) m = cost[b][r];
                    total += m;
                }
                if (total < bestTotal) { bestTotal = total; best = (int[])pick.Clone(); }
                return;
            }
            for (int r = from; r < nopt; r++)
            {
                if (hue != 0 && TintRamps[r - nfixed].hue != hue) continue;
                pick[depth] = r;
                Search(depth + 1, r + 1);
            }
        }
        Search(0, nfixed);

        var pals = new int[npal][];
        for (int p = 0; p < npal; p++)
            pals[p] = p < nfixed ? fixedPals[p] : options[best[Math.Min(p - nfixed, hues - 1)]];

        var assign = new int[nblocks];
        for (int b = 0; b < nblocks; b++)
        {
            if (hues == 1) { assign[b] = nfixed; continue; }
            double m = double.MaxValue;
            for (int p = 0; p < nfixed + hues; p++)
            {
                int r = p < nfixed ? p : best[p - nfixed];
                if (cost[b][r] < m) { m = cost[b][r]; assign[b] = p; }
            }
        }
        return (pals, assign);
    }

    // Squared error of the dithered mix: mean-color error plus the mix's own
    // variance t(1-t)*gap^2, so wide gaps between ramp levels (coarse noise) cost more.
    static double RampCost(double l, double a, double b, double[][] ramp)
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
        return d0 * d0 + d1 * d1 + d2 * d2 + DitherNoiseWeight * noise;
    }
}
