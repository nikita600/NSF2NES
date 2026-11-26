namespace NSF2NES.Png2Chr;

public static class NesPalette
{
    /// <summary>2C02 master palette, 64 entries (close to FCEUX/Nestopia).</summary>
    public static readonly int[][] Master =
    {
        new[]{0x54,0x54,0x54}, new[]{0x00,0x1E,0x74}, new[]{0x08,0x10,0x90}, new[]{0x30,0x00,0x88},
        new[]{0x44,0x00,0x64}, new[]{0x5C,0x00,0x30}, new[]{0x54,0x04,0x00}, new[]{0x3C,0x18,0x00},
        new[]{0x20,0x2A,0x00}, new[]{0x08,0x3A,0x00}, new[]{0x00,0x40,0x00}, new[]{0x00,0x3C,0x00},
        new[]{0x00,0x32,0x3C}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00},
        new[]{0x98,0x96,0x98}, new[]{0x08,0x4C,0xC4}, new[]{0x30,0x32,0xEC}, new[]{0x5C,0x1E,0xE4},
        new[]{0x88,0x14,0xB0}, new[]{0xA0,0x14,0x64}, new[]{0x98,0x22,0x20}, new[]{0x78,0x3C,0x00},
        new[]{0x54,0x5A,0x00}, new[]{0x28,0x72,0x00}, new[]{0x08,0x7C,0x00}, new[]{0x00,0x76,0x28},
        new[]{0x00,0x66,0x78}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00},
        new[]{0xEC,0xEE,0xEC}, new[]{0x4C,0x9A,0xEC}, new[]{0x78,0x7C,0xEC}, new[]{0xB0,0x62,0xEC},
        new[]{0xE4,0x54,0xEC}, new[]{0xEC,0x58,0xB4}, new[]{0xEC,0x6A,0x64}, new[]{0xD4,0x88,0x20},
        new[]{0xA0,0xAA,0x00}, new[]{0x74,0xC4,0x00}, new[]{0x4C,0xD0,0x20}, new[]{0x38,0xCC,0x6C},
        new[]{0x38,0xB4,0xCC}, new[]{0x3C,0x3C,0x3C}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00},
        new[]{0xEC,0xEE,0xEC}, new[]{0xA8,0xCC,0xEC}, new[]{0xBC,0xBC,0xEC}, new[]{0xD4,0xB2,0xEC},
        new[]{0xEC,0xAE,0xEC}, new[]{0xEC,0xAE,0xD4}, new[]{0xEC,0xB4,0xB0}, new[]{0xE4,0xC4,0x90},
        new[]{0xCC,0xD2,0x78}, new[]{0xB4,0xDE,0x78}, new[]{0xA8,0xE2,0x90}, new[]{0x98,0xE2,0xB4},
        new[]{0xA0,0xD6,0xE4}, new[]{0xA0,0xA2,0xA0}, new[]{0x00,0x00,0x00}, new[]{0x00,0x00,0x00},
    };

    /// <summary>
    /// Safe indices: $x0..$xC in all four rows plus $0F.
    /// $0D is "blacker than black" and breaks the signal; $xD/$xE/$xF are plain black on hardware.
    /// </summary>
    public static readonly int[] Usable = BuildUsable();

    /// <summary>
    /// Usable indices of the four neutral grays ($0F, $00, $10, $30). With a $0F backdrop
    /// the other three fit in one background palette, so a grayscale image has no
    /// per-block palette limits at all.
    /// </summary>
    public static readonly int[] Grays = { IndexOfMaster(0x0F), IndexOfMaster(0x00), IndexOfMaster(0x10), IndexOfMaster(0x30) };

    public static readonly double[][] UsableRgb;
    public static readonly double[][] UsableLab;
    /// <summary>dE76^2 between allowed colors.</summary>
    public static readonly double[][] Dist;

    static NesPalette()
    {
        int n = Usable.Length;
        UsableRgb = new double[n][];
        UsableLab = new double[n][];
        for (int i = 0; i < n; i++)
        {
            var c = Master[Usable[i]];
            UsableRgb[i] = new double[] { c[0], c[1], c[2] };
            UsableLab[i] = SrgbToLab(c[0], c[1], c[2]);
        }
        Dist = new double[n][];
        for (int i = 0; i < n; i++)
        {
            Dist[i] = new double[n];
            for (int j = 0; j < n; j++)
                Dist[i][j] = LabDist2(UsableLab[i], UsableLab[j]);
        }
    }

    static int[] BuildUsable()
    {
        var list = new List<int>();
        for (int i = 0; i < 64; i++)
            if ((i & 0x0F) <= 0x0C) list.Add(i);
        list.Add(0x0F);
        list.Sort();
        return list.ToArray();
    }

    public static int IndexOfMaster(int masterIndex) => Array.IndexOf(Usable, masterIndex);

    public static double[] SrgbToLab(double r, double g, double b)
    {
        double R = Lin(r / 255.0), G = Lin(g / 255.0), B = Lin(b / 255.0);
        double x = 0.4124564 * R + 0.3575761 * G + 0.1804375 * B;
        double y = 0.2126729 * R + 0.7151522 * G + 0.0721750 * B;
        double z = 0.0193339 * R + 0.1191920 * G + 0.9503041 * B;
        double fx = F(x / 0.95047), fy = F(y), fz = F(z / 1.08883);
        return new[] { 116.0 * fy - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz) };
    }

    static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    static double F(double t)
    {
        const double eps = 216.0 / 24389.0, kap = 24389.0 / 27.0;
        return t > eps ? Math.Cbrt(t) : (kap * t + 16.0) / 116.0;
    }

    public static double LabDist2(double[] a, double[] b)
    {
        double d0 = a[0] - b[0], d1 = a[1] - b[1], d2 = a[2] - b[2];
        return d0 * d0 + d1 * d1 + d2 * d2;
    }
}
