using NSF2NES.Core;

string[] cliArgs = args;
if (cliArgs.Length > 0 && cliArgs[0] == "convert")
{
    // Kept for back-compat with older invocations/docs - no longer required.
    cliArgs = cliArgs[1..];
}

// Optional --image <picture.png>: a 64x64 PNG shown in the corner of the
// on-screen menu (see NSF2NES.Core/ImageIncGenerator.cs). Pulled out before
// the rest of argument parsing below so it can appear anywhere and doesn't
// interfere with the single/-o/batch/drop forms.
string? imagePath = null;
var remainingArgs = new List<string>(cliArgs);
int imageFlagIndex = remainingArgs.IndexOf("--image");
if (imageFlagIndex >= 0)
{
    if (imageFlagIndex + 1 >= remainingArgs.Count)
    {
        Console.Error.WriteLine("Missing path after --image.");
        return 1;
    }

    imagePath = remainingArgs[imageFlagIndex + 1];
    remainingArgs.RemoveRange(imageFlagIndex, 2);
    cliArgs = remainingArgs.ToArray();
}

int exitCode = Run(cliArgs, imagePath);

// Dropping a file/folder onto the exe launches it attached to a real
// console that closes the instant Main returns, so output/errors flash by
// unseen. Only pause when both streams are an actual interactive console -
// redirected/piped output (scripts, CI) must not block on a keypress.
if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
{
    Console.WriteLine();
    Console.WriteLine("Press any key to continue...");
    try
    {
        Console.ReadKey(intercept: true);
    }
    catch (InvalidOperationException)
    {
        // No console input available (e.g. some non-interactive hosts) -
        // nothing to wait on.
    }
}

return exitCode;

static int Run(string[] cliArgs, string? imagePath)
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

        return ConvertOne(cliArgs[0], cliArgs[2], repoRoot, imagePath) ? 0 : 1;
    }

    // Batch mode: <input folder> <output folder> - every .nsf in the input
    // folder becomes a same-named .nes in the output folder.
    if (cliArgs.Length == 2 && Directory.Exists(cliArgs[0]))
    {
        return RunBatch(cliArgs[0], cliArgs[1], repoRoot, imagePath) ? 0 : 1;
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
        allOk &= ConvertOne(inputPath, outputPath, repoRoot, imagePath);
    }

    return allOk ? 0 : 1;
}

static bool RunBatch(string inputDir, string outputDir, string repoRoot, string? imagePath)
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
        if (!ConvertOne(inputPath, outputPath, repoRoot, imagePath))
        {
            failed++;
        }
    }

    Console.WriteLine($"Converted {files.Length - failed}/{files.Length} file(s).");
    return failed == 0;
}

static bool ConvertOne(string inputPath, string outputPath, string repoRoot, string? imagePath)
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
        header = NsfHeader.Parse(data);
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

    try
    {
        switch (mapper)
        {
            case TargetMapper.Mapper31Nsf:
                Mapper31RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath, imagePath);
                break;
            case TargetMapper.Mapper69Sunsoft5B:
                if (imagePath is not null)
                {
                    Console.Error.WriteLine(
                        "--image is not supported on the Mapper 69 (Sunsoft 5B) target yet; ignoring.");
                }
                Mapper69RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath);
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

static void PrintUsage()
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  nsf2nes <input.nsf> [more.nsf ...]      Convert one or more NSFs next to themselves");
    Console.Error.WriteLine("                                         (drag-and-drop onto the exe works too)");
    Console.Error.WriteLine("  nsf2nes <input.nsf> -o <output.nes>     Convert with an explicit output path");
    Console.Error.WriteLine("  nsf2nes <input folder> <output folder>  Convert every .nsf in a folder");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  --image <picture.png>  Optional 64x64 PNG shown in the corner of the on-screen menu");
}
