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
            Console.Error.WriteLine("ошибка: " + ex.Message);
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
                if (i + 1 >= args.Length) throw new ArgumentException($"{name} требует значения");
                return args[++i];
            }

            switch (a)
            {
                case "-o": case "--out": o.Out = Next(a); break;
                case "--tiles-w": o.TilesW = int.Parse(Next(a)); break;
                case "--tiles-h": o.TilesH = int.Parse(Next(a)); break;
                case "--fit": o.Fit = Next(a); break;
                case "--dither": o.Dither = true; break;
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
                    if (a.StartsWith("-")) throw new ArgumentException($"неизвестный ключ {a}");
                    if (o.Input != null) throw new ArgumentException("указано больше одного входного файла");
                    o.Input = a;
                    break;
            }
        }

        if (o.Input == null) { Usage(); return 1; }
        if (o.SpriteHeight is not (8 or 16)) throw new ArgumentException("--sprite-height должен быть 8 или 16");
        if (o.Fit is not ("contain" or "stretch" or "crop" or "none"))
            throw new ArgumentException("--fit: contain | stretch | crop | none");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = Converter.Run(o);
        var stats = Writer.Write(result, o);
        sw.Stop();

        Console.WriteLine($"готово -> {o.Out}");
        Console.WriteLine($"  уникальных цветов : {stats["colors"]}");
        Console.WriteLine($"  backdrop          : {stats["backdrop"]}");
        Console.WriteLine($"  BG тайлов         : {stats["bg_tiles"]}");
        Console.WriteLine($"  спрайтовых тайлов : {stats["spr_tiles"]}");
        Console.WriteLine($"  спрайтов          : {stats["sprites"]} (макс {stats["max_row"]} в ряду)");
        Console.WriteLine($"  PSNR только фон   : {stats["psnr_bg"]} dB");
        Console.WriteLine($"  PSNR фон+спрайты  : {stats["psnr_final"]} dB");
        Console.WriteLine($"  время             : {sw.Elapsed.TotalSeconds:0.0} c");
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
                if (i + 1 >= args.Length) throw new ArgumentException($"{name} требует значения");
                return args[++i];
            }
            switch (args[i])
            {
                case "-o": case "--out": outPath = Next(args[i]); break;
                case "--sprite-height": sh = int.Parse(Next(args[i])); break;
                default:
                    if (args[i].StartsWith("-")) throw new ArgumentException($"неизвестный ключ {args[i]}");
                    dir ??= args[i];
                    break;
            }
        }
        if (dir == null) { Console.Error.WriteLine("укажи каталог с бинарниками"); return 1; }
        Decoder.Run(dir, outPath, sh);
        return 0;
    }

    static int ParseInt(string s) =>
        s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? System.Convert.ToInt32(s[2..], 16)
        : s.StartsWith("$") ? System.Convert.ToInt32(s[1..], 16)
        : int.Parse(s);

    static void Usage()
    {
        Console.WriteLine(@"png2chr -- PNG в двухслойную графику NES (фон + спрайты)

  png2chr <input.png> [-o каталог] [ключи]
  png2chr decode <каталог> [-o check.png]

Ключи:
  -o, --out <dir>          каталог результата (по умолчанию nes_out)
  --tiles-w / --tiles-h    размер экрана в тайлах (32 / 30)
  --fit <режим>            contain | stretch | crop | none
  --dither                 Флойд-Стейнберг на слое фона
  --dither-strength <f>    сила диффузии ошибки (0.85)
  --backdrop <$0F|0x0F>    зафиксировать backdrop
  --bg-palettes <n>        палитр фона (4)
  --spr-palettes <n>       палитр спрайтов (4)
  --sprite-height <8|16>   размер спрайта (8)
  --max-sprites <n>        бюджет OAM (64)
  --max-per-scanline <n>   лимит спрайтов на строку, 0 = снять (8)
  --min-gain <f>           порог выигрыша для траты спрайта (1.0)
  --iters <n>              итераций перекроя фон<->спрайты (3)
  --bg-tile-limit <n>      лимит тайлов pattern table фона (256)
  --reserve-blank          зарезервировать тайл 0 пустым
  --no-sprites             только фон
  --pad-chr                добить CHR нулями до полного банка");
    }
}
