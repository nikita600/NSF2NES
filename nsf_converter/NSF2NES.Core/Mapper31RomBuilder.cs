namespace NSF2NES.Core;

/// <summary>
/// Builds a Mapper 31 .nes ROM for a given NSF by generating nes_player's
/// song.inc and invoking ca65/ld65 - see README.md "How it works".
/// </summary>
public static class Mapper31RomBuilder
{
    public static void Build(string repoRoot, NsfHeader header, string nsfAbsolutePath, string outputPath)
    {
        string nesPlayerDir = Path.Combine(repoRoot, "nes_player");
        long nsfDataLength = new FileInfo(nsfAbsolutePath).Length - NsfHeader.HeaderSize;

        string songInc = SongIncGenerator.Generate(header, nsfAbsolutePath, nsfDataLength);
        File.WriteAllText(Path.Combine(nesPlayerDir, "core", "song.inc"), songInc);

        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        string cfg = Mapper31CfgGenerator.Generate(pad, nsfDataLength);
        File.WriteAllText(Path.Combine(nesPlayerDir, "mappers", "mapper31.cfg"), cfg);

        string ca65 = RepoLayout.ResolveCc65Tool(repoRoot, "ca65");
        string ld65 = RepoLayout.ResolveCc65Tool(repoRoot, "ld65");

        string objDir = Path.Combine(nesPlayerDir, "obj");
        Directory.CreateDirectory(objDir);

        string[] coreSources = ["main", "apu", "ppu", "decimal", "input", "song"];
        foreach (string name in coreSources)
        {
            ProcessRunner.Run(ca65, [$"core/{name}.s", "-o", $"obj/{name}.o"], nesPlayerDir);
        }
        ProcessRunner.Run(ca65, ["mappers/mapper31.s", "-o", "obj/mapper31.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, ["res/font.s", "-o", "obj/font.o"], nesPlayerDir);

        string[] objFiles = [.. coreSources.Select(name => $"obj/{name}.o"), "obj/mapper31.o", "obj/font.o"];
        ProcessRunner.Run(
            ld65,
            ["-C", "mappers/mapper31.cfg", "-o", "nes_player.nes", .. objFiles],
            nesPlayerDir);

        File.Copy(Path.Combine(nesPlayerDir, "nes_player.nes"), outputPath, overwrite: true);
    }
}
