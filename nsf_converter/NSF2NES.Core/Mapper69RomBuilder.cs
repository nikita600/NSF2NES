namespace NSF2NES.Core;

/// <summary>
/// Builds a Mapper 69 (Sunsoft 5B / FME-7) .nes ROM for a given NSF by
/// generating mapper69_song.inc and invoking ca65/ld65 - see README.md "How
/// it works" and Mapper31RomBuilder.cs (the Mapper 31 equivalent this
/// parallels). No --image support yet (see mappers/mapper69_main.s).
/// </summary>
public static class Mapper69RomBuilder
{
    public static void Build(
        string repoRoot, NsfHeader header, string nsfAbsolutePath, string outputPath, TextAlign textAlign = TextAlign.Left)
    {
        string nesPlayerDir = Path.Combine(repoRoot, "nes_player");
        long nsfDataLength = new FileInfo(nsfAbsolutePath).Length - NsfHeader.HeaderSize;

        string songInc = Mapper69SongIncGenerator.Generate(header, nsfAbsolutePath, nsfDataLength, textAlign);
        File.WriteAllText(Path.Combine(nesPlayerDir, "mappers", "mapper69_song.inc"), songInc);

        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        string cfg = Mapper69CfgGenerator.Generate(pad, nsfDataLength);
        File.WriteAllText(Path.Combine(nesPlayerDir, "mappers", "mapper69.cfg"), cfg);

        // core/ppu.s unconditionally .include's "../res/image.inc" for
        // IMAGE_TILE_COUNT (see mapper69_main.s's own header comment) - this
        // target has no --image support, so this is always the "no image"
        // placeholder. res/image.s itself is not needed: nothing on this
        // target references its symbols (upload_image, the only caller, is
        // never assembled into a call here).
        ImageIncGenerator.Sources image = ImageIncGenerator.Generate(null);
        File.WriteAllText(Path.Combine(nesPlayerDir, "res", "image.inc"), image.Inc);

        string ca65 = RepoLayout.ResolveCc65Tool(repoRoot, "ca65");
        string ld65 = RepoLayout.ResolveCc65Tool(repoRoot, "ld65");

        string objDir = Path.Combine(nesPlayerDir, "obj");
        Directory.CreateDirectory(objDir);

        string[] coreSources = ["apu", "ppu", "decimal", "input", "song"];
        foreach (string name in coreSources)
        {
            ProcessRunner.Run(ca65, [$"core/{name}.s", "-o", $"obj/{name}.o"], nesPlayerDir);
        }
        ProcessRunner.Run(ca65, ["mappers/mapper69_main.s", "-o", "obj/mapper69_main.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, ["mappers/mapper69_s5b.s", "-o", "obj/mapper69_s5b.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, ["res/font.s", "-o", "obj/font.o"], nesPlayerDir);

        string[] objFiles = [
            .. coreSources.Select(name => $"obj/{name}.o"), "obj/mapper69_main.o", "obj/mapper69_s5b.o", "obj/font.o"
        ];
        ProcessRunner.Run(
            ld65,
            ["-C", "mappers/mapper69.cfg", "-o", "nes_player.nes", .. objFiles],
            nesPlayerDir);

        File.Copy(Path.Combine(nesPlayerDir, "nes_player.nes"), outputPath, overwrite: true);
    }
}
