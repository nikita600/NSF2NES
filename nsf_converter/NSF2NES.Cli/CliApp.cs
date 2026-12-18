using NSF2NES.Core;

namespace NSF2NES.Cli;

/// <summary>Command-line mode of the app, see NSF2NES.Gui/Program.cs.</summary>
public static class CliApp
{
    public static int Run(string[] args)
    {
        if (args is ["--help" or "-h" or "/?"])
        {
            PrintUsage();
            return 0;
        }

        if (args is ["--version" or "-v"])
        {
            Console.WriteLine($"NSF2NES {AppVersion.Current}");
            return 0;
        }

        string[] cliArgs = args;
        if (cliArgs.Length > 0 && cliArgs[0] == "convert")
        {
            // Kept for back-compat with older invocations/docs - no longer required.
            cliArgs = cliArgs[1..];
        }

        // Option flags (--image, --cover, --image-gray, --image-tint, --image-dither, --image-dither-strength,
        // see NSF2NES.Core/ImageIncGenerator.cs; --font, see NSF2NES.Core/FontAtlas.cs; --track-titles; --ram-base, --zp-base, see NSF2NES.Core/PlayerRam.cs). Pulled out before the rest of argument
        // parsing below so they can appear anywhere and don't interfere with the
        // single/-o/batch/drop forms.
        var remainingArgs = new List<string>(cliArgs);
        string? imagePath, coverArg, ditherArg, strengthArg, tintArg, titlesArg, ramBaseArg, zpBaseArg, fontArg;
        try
        {
            imagePath = TakeFlagValue(remainingArgs, "--image");
            titlesArg = TakeFlagValue(remainingArgs, "--track-titles");
            fontArg = TakeFlagValue(remainingArgs, "--font");
            coverArg = TakeFlagValue(remainingArgs, "--cover");
            ditherArg = TakeFlagValue(remainingArgs, "--image-dither");
            strengthArg = TakeFlagValue(remainingArgs, "--image-dither-strength");
            tintArg = TakeFlagValue(remainingArgs, "--image-tint");
            ramBaseArg = TakeFlagValue(remainingArgs, "--ram-base");
            zpBaseArg = TakeFlagValue(remainingArgs, "--zp-base");
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        DefaultCover cover = DefaultCover.Nes;
        if (coverArg is not null && (!Enum.TryParse(coverArg, ignoreCase: true, out cover) || !Enum.IsDefined(cover)))
        {
            Console.Error.WriteLine($"Unknown --cover '{coverArg}' (expected nes, famicom or dendy).");
            return 1;
        }

        bool imageGray = remainingArgs.Remove("--image-gray");
        int tintHues = 0;
        if (tintArg is not null && (!int.TryParse(tintArg, out tintHues) || tintHues is < 1 or > 3))
        {
            Console.Error.WriteLine($"--image-tint must be 1, 2 or 3, got '{tintArg}'.");
            return 1;
        }
        if (imageGray && tintHues > 0)
        {
            Console.Error.WriteLine("--image-gray and --image-tint are mutually exclusive.");
            return 1;
        }
        // Gray and tint default to ordered dither (a 4-level ramp needs it for mid-tones), color to none.
        string dither = ditherArg ?? (imageGray || tintHues > 0 ? "ordered" : "none");
        if (dither is not ("none" or "fs" or "ordered"))
        {
            Console.Error.WriteLine($"Unknown --image-dither mode '{dither}' (expected none, fs or ordered).");
            return 1;
        }

        double ditherStrength = 1.0;
        if (strengthArg is not null
            && (!double.TryParse(strengthArg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ditherStrength)
                || ditherStrength <= 0 || ditherStrength > 1))
        {
            Console.Error.WriteLine($"--image-dither-strength must be a number in (0, 1], got '{strengthArg}'.");
            return 1;
        }

        if (!PlayerRamOptions.TryParseAddress(ramBaseArg, 0x07FF, out int? ramBase))
        {
            Console.Error.WriteLine($"--ram-base must be a hex address up to $07FF, got '{ramBaseArg}'.");
            return 1;
        }
        if (!PlayerRamOptions.TryParseAddress(zpBaseArg, 0xFF, out int? zpBase))
        {
            Console.Error.WriteLine($"--zp-base must be a hex address up to $FF, got '{zpBaseArg}'.");
            return 1;
        }
        var ramOptions = new PlayerRamOptions((ushort?)ramBase, (byte?)zpBase);

        var imageSettings = new ImageSettings(imageGray, dither, ditherStrength, tintHues);
        cliArgs = remainingArgs.ToArray();

        // One title per line, line N = track N; blank lines leave a track untitled.
        string[] trackTitles = [];
        if (titlesArg is not null)
        {
            try
            {
                trackTitles = File.ReadAllLines(titlesArg);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Failed to read --track-titles '{titlesArg}': {ex.Message}");
                return 1;
            }
        }

        byte[]? font = null;
        if (fontArg is not null)
        {
            try
            {
                font = FontAtlas.Load(fontArg);
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        var options = new BuildOptions(imagePath, imageSettings, cover, trackTitles, ramOptions, font);
        return Convert(cliArgs, options);
    }

    private static int Convert(string[] cliArgs, BuildOptions options)
    {
        if (cliArgs.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        string repoRoot;
        try
        {
            repoRoot = RepoLayout.FindRoot(AppContext.BaseDirectory);
        }
        catch (DirectoryNotFoundException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        // Single file, explicit output: <input.nsf> -o <output.nes>.
        if (cliArgs.Length >= 2 && cliArgs[1] == "-o")
        {
            if (cliArgs.Length < 3)
            {
                Console.Error.WriteLine("Missing output path after -o.");
                return 1;
            }

            return ConvertOne(cliArgs[0], cliArgs[2], repoRoot, options) ? 0 : 1;
        }

        // Batch mode: <input folder> <output folder> - every .nsf in the input
        // folder becomes a same-named .nes in the output folder.
        if (cliArgs.Length == 2 && Directory.Exists(cliArgs[0]))
        {
            return RunBatch(cliArgs[0], cliArgs[1], repoRoot, options) ? 0 : 1;
        }

        // One or more dropped/passed .nsf files: convert each next to itself.
        bool allOk = true;
        foreach (string inputPath in cliArgs)
        {
            if (!File.Exists(inputPath))
            {
                Console.Error.WriteLine(
                    $"'{inputPath}' is not a file. For batch conversion, pass an input folder and an output folder.");
                allOk = false;
                continue;
            }

            string outputPath = Path.ChangeExtension(inputPath, ".nes");
            allOk &= ConvertOne(inputPath, outputPath, repoRoot, options);
        }

        return allOk ? 0 : 1;
    }

    private static bool RunBatch(string inputDir, string outputDir, string repoRoot, BuildOptions options)
    {
        string[] files = Directory.GetFiles(inputDir, "*.nsf", SearchOption.TopDirectoryOnly);
        if (files.Length == 0)
        {
            Console.Error.WriteLine($"No .nsf files found in '{inputDir}'.");
            return false;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(outputDir);

        int failed = 0;
        foreach (string inputPath in files)
        {
            string outputPath = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(inputPath) + ".nes");
            if (!ConvertOne(inputPath, outputPath, repoRoot, options))
            {
                failed++;
            }
        }

        Console.WriteLine($"Converted {files.Length - failed}/{files.Length} file(s).");
        return failed == 0;
    }

    private static bool ConvertOne(string inputPath, string outputPath, string repoRoot, BuildOptions options)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(inputPath);
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Failed to read '{inputPath}': {ex.Message}");
            return false;
        }

        NsfHeader header;
        try
        {
            header = NsfHeader.Parse(data) with { TrackTitles = options.TrackTitles };
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"Failed to parse '{inputPath}': {ex.Message}");
            return false;
        }

        TargetMapper mapper;
        try
        {
            mapper = MapperSelector.Select(header.ExpansionChips);
        }
        catch (NotSupportedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return false;
        }

        Console.WriteLine($"Song:      {header.SongName}");
        Console.WriteLine($"Artist:    {header.Artist}");
        Console.WriteLine($"Copyright: {header.Copyright}");
        Console.WriteLine($"Songs:     {header.TotalSongs} (starting at {header.StartingSong})");
        Console.WriteLine($"Chips:     {header.ExpansionChips}");
        Console.WriteLine($"Mapper:    {(int)mapper} ({mapper})");
        if (options.TrackTitles.Count > header.TotalSongs)
        {
            Console.Error.WriteLine(
                $"--track-titles has {options.TrackTitles.Count} lines but the NSF has {header.TotalSongs} tracks; extra lines are ignored.");
        }

        try
        {
            switch (mapper)
            {
                case TargetMapper.Mapper31Nsf:
                    var (capture, ram) = Mapper31RomBuilder.Build(
                        repoRoot, header, Path.GetFullPath(inputPath), outputPath, options.ImagePath, options.ImageSettings,
                        defaultCover: options.Cover, ramOptions: options.Ram,
                        font: options.Font);
                    Console.WriteLine(ram.Summary);
                    Console.WriteLine(capture.Summary);
                    break;
                case TargetMapper.Mapper69Sunsoft5B:
                    if (options.ImagePath is not null)
                    {
                        Console.Error.WriteLine(
                            "--image is not supported on the Mapper 69 (Sunsoft 5B) target yet; ignoring.");
                    }
                    Console.WriteLine(Mapper69RomBuilder.Build(
                        repoRoot, header, Path.GetFullPath(inputPath), outputPath, options.Ram, options.Font).Summary);
                    break;
                default:
                    Console.Error.WriteLine(
                        $"ROM generation for mapper {(int)mapper} ({mapper}) is not implemented yet.");
                    return false;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Build failed: {ex.Message}");
            return false;
        }

        Console.WriteLine($"Wrote {outputPath}");
        Console.WriteLine();
        return true;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine($"NSF2NES {AppVersion.Current}");
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  nsf2nes                                 Open the window");
        Console.Error.WriteLine("  nsf2nes <input.nsf> [more.nsf ...]      Convert one or more NSFs next to themselves");
        Console.Error.WriteLine("                                         (drag-and-drop onto the exe works too)");
        Console.Error.WriteLine("  nsf2nes <input.nsf> -o <output.nes>     Convert with an explicit output path");
        Console.Error.WriteLine("  nsf2nes <input folder> <output folder>  Convert every .nsf in a folder");
        Console.Error.WriteLine();
        Console.Error.WriteLine("  --image <picture.png>  Optional 128x128 PNG shown on the on-screen menu");
        Console.Error.WriteLine("  --cover <style>        Artwork without --image: nes | famicom | dendy (default nes)");
        Console.Error.WriteLine("  --image-gray           Convert the image in grayscale (keeps more detail)");
        Console.Error.WriteLine("  --image-tint <1-3>     Like --image-gray, but in ramps of 1-3 hues picked from the image");
        Console.Error.WriteLine("  --image-dither <mode>  none | fs (Floyd-Steinberg) | ordered (default: ordered with");
        Console.Error.WriteLine("                         --image-gray/--image-tint, none otherwise)");
        Console.Error.WriteLine("  --image-dither-strength <f>  Dither strength in (0, 1] (default 1.0)");
        Console.Error.WriteLine("  --font <atlas.png>     Player font from a PNG atlas (template: nes_player/res/font_atlas.png)");
        Console.Error.WriteLine("  --track-titles <file>  Text file with one track title per line (line N = track N)");
        Console.Error.WriteLine("  --ram-base <hex>       Player RAM block address, $0100-$07FF (default: picked from a trace)");
        Console.Error.WriteLine("  --zp-base <hex>        Player zero-page pointers address, $00-$FC (default: picked from a trace)");
    }

    // Removes "<flag> <value>" from args and returns the value, or null if the flag is absent.
    private static string? TakeFlagValue(List<string> args, string flag)
    {
        int i = args.IndexOf(flag);
        if (i < 0)
        {
            return null;
        }

        if (i + 1 >= args.Count)
        {
            throw new ArgumentException($"Missing value after {flag}.");
        }

        string value = args[i + 1];
        args.RemoveRange(i, 2);
        return value;
    }

    private record BuildOptions(
        string? ImagePath, ImageSettings ImageSettings, DefaultCover Cover, IReadOnlyList<string> TrackTitles, PlayerRamOptions Ram,
        byte[]? Font);
}
