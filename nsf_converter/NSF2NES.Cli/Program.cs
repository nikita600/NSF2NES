using NSF2NES.Core;

if (args.Length < 2 || args[0] != "convert")
{
    Console.Error.WriteLine("Usage: nsf2nes convert <input.nsf>");
    return 1;
}

string inputPath = args[1];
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
Console.WriteLine("TODO: generate ca65 source from nes_player/ and invoke cc65 to produce the .nes ROM.");

return 0;
