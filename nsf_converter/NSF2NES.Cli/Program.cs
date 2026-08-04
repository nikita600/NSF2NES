using NSF2NES.Core;

if (args.Length < 2 || args[0] != "convert")
{
    Console.Error.WriteLine("Usage: nsf2nes convert <input.nsf> [-o <output.nes>]");
    return 1;
}

string inputPath = args[1];
string outputPath = Path.ChangeExtension(inputPath, ".nes");
for (int i = 2; i < args.Length - 1; i++)
{
    if (args[i] == "-o")
    {
        outputPath = args[i + 1];
    }
}

byte[] data = File.ReadAllBytes(inputPath);

NsfHeader header;
try
{
    header = NsfHeader.Parse(data);
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine($"Failed to parse '{inputPath}': {ex.Message}");
    return 1;
}

TargetMapper mapper;
try
{
    mapper = MapperSelector.Select(header.ExpansionChips);
}
catch (NotSupportedException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

Console.WriteLine($"Song:      {header.SongName}");
Console.WriteLine($"Artist:    {header.Artist}");
Console.WriteLine($"Copyright: {header.Copyright}");
Console.WriteLine($"Songs:     {header.TotalSongs} (starting at {header.StartingSong})");
Console.WriteLine($"Chips:     {header.ExpansionChips}");
Console.WriteLine($"Mapper:    {(int)mapper} ({mapper})");
Console.WriteLine();

if (mapper != TargetMapper.Mapper31Nsf)
{
    Console.Error.WriteLine($"ROM generation for mapper {(int)mapper} ({mapper}) is not implemented yet.");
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

try
{
    Mapper31RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath);
}
catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
{
    Console.Error.WriteLine($"Build failed: {ex.Message}");
    return 1;
}

Console.WriteLine($"Wrote {outputPath}");

return 0;
