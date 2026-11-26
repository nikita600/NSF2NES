using System.Globalization;

namespace NSF2NES.Png2Chr;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Usage();
            return 0;
        }

        try
        {
            if (args[0] == "decode")
                return Decode(args.Skip(1).ToArray());

            var rest = args[0] == "convert" ? args.Skip(1).ToArray() : args;
            return Convert(rest);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    static int Convert(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next(string name)
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"{name} requires a value");
                return args[++i];
            }

            switch (a)
            {
                case "-o": case "--out": o.Out = Next(a); break;
                case "--tiles-w": o.TilesW = int.Parse(Next(a)); break;
                case "--tiles-h": o.TilesH = int.Parse(Next(a)); break;
                case "--fit": o.Fit = Next(a); break;
                case "--dither": o.Dither = Next(a); break;
                case "--grayscale": o.Grayscale = true; break;
                case "--tint": o.TintHues = int.Parse(Next(a)); break;
                case "--dither-strength": o.DitherStrength = double.Parse(Next(a), CultureInfo.InvariantCulture); break;
                case "--backdrop": o.Backdrop = ParseInt(Next(a)); break;
                case "--bg-palettes": o.BgPalettes = int.Parse(Next(a)); break;
                case "--spr-palettes": o.SprPalettes = int.Parse(Next(a)); break;
                case "--max-sprites": o.MaxSprites = int.Parse(Next(a)); break;
                case "--sprite-height": o.SpriteHeight = int.Parse(Next(a)); break;
                case "--max-per-scanline": o.MaxPerScanline = int.Parse(Next(a)); break;
                case "--min-gain": o.MinGain = double.Parse(Next(a), CultureInfo.InvariantCulture); break;
                case "--iters": o.Iters = int.Parse(Next(a)); break;
                case "--bg-tile-limit": o.BgTileLimit = int.Parse(Next(a)); break;
                case "--reserve-blank": o.ReserveBlank = true; break;
                case "--no-sprites": o.NoSprites = true; break;
                case "--pad-chr": o.PadChr = true; break;
                default:
                    if (a.StartsWith("-")) throw new ArgumentException($"unknown option {a}");
                    if (o.Input != null) throw new ArgumentException("more than one input file given");
                    o.Input = a;
                    break;
            }
        }

        if (o.Input == null) { Usage(); return 1; }
        if (o.SpriteHeight is not (8 or 16)) throw new ArgumentException("--sprite-height must be 8 or 16");
        if (o.Fit is not ("contain" or "stretch" or "crop" or "none"))
            throw new ArgumentException("--fit: contain | stretch | crop | none");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = Converter.Run(o);
        var stats = Writer.Write(result, o);
        sw.Stop();

        Console.WriteLine($"done -> {o.Out}");
        Console.WriteLine($"  unique colors     : {stats["colors"]}");
        Console.WriteLine($"  backdrop          : {stats["backdrop"]}");
        Console.WriteLine($"  BG tiles          : {stats["bg_tiles"]}");
        Console.WriteLine($"  sprite tiles      : {stats["spr_tiles"]}");
        Console.WriteLine($"  sprites           : {stats["sprites"]} (max {stats["max_row"]} per row)");
        Console.WriteLine($"  PSNR bg only      : {stats["psnr_bg"]} dB");
        Console.WriteLine($"  PSNR bg+sprites   : {stats["psnr_final"]} dB");
        Console.WriteLine($"  time              : {sw.Elapsed.TotalSeconds:0.0} s");
        return 0;
    }

    static int Decode(string[] args)
    {
        string dir = null, outPath = null;
        int? sh = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Next(string name)
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"{name} requires a value");
                return args[++i];
            }
            switch (args[i])
            {
                case "-o": case "--out": outPath = Next(args[i]); break;
                case "--sprite-height": sh = int.Parse(Next(args[i])); break;
                default:
                    if (args[i].StartsWith("-")) throw new ArgumentException($"unknown option {args[i]}");
                    dir ??= args[i];
                    break;
            }
        }
        if (dir == null) { Console.Error.WriteLine("specify the output directory to decode"); return 1; }
        Decoder.Run(dir, outPath, sh);
        return 0;
    }

    static int ParseInt(string s) =>
        s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? System.Convert.ToInt32(s[2..], 16)
        : s.StartsWith("$") ? System.Convert.ToInt32(s[1..], 16)
        : int.Parse(s);

    static void Usage()
    {
        Console.WriteLine(@"png2chr -- PNG to two-layer NES graphics (background + sprites)

  png2chr <input.png> [-o dir] [options]
  png2chr decode <dir> [-o check.png]

Options:
  -o, --out <dir>          output directory (default nes_out)
  --tiles-w / --tiles-h    screen size in tiles (32 / 30)
  --fit <mode>             contain | stretch | crop | none
  --dither <mode>          none | fs (Floyd-Steinberg) | ordered (Bayer 4x4)
  --dither-strength <f>    dither strength (0.85)
  --grayscale              only the four NES grays, auto-levels
  --tint <n>               background palettes are lightness ramps of n auto-picked hues
  --backdrop <$0F|0x0F>    force the backdrop color
  --bg-palettes <n>        background palettes (4)
  --spr-palettes <n>       sprite palettes (4)
  --sprite-height <8|16>   sprite height (8)
  --max-sprites <n>        OAM budget (64)
  --max-per-scanline <n>   sprites per scanline, 0 = unlimited (8)
  --min-gain <f>           minimum gain to spend a sprite (1.0)
  --iters <n>              background<->sprite refit iterations (3)
  --bg-tile-limit <n>      background pattern table tile limit (256)
  --reserve-blank          reserve tile 0 as blank
  --no-sprites             background only
  --pad-chr                pad CHR with zeros to a full bank");
    }
}
