namespace NSF2NES.Core;

/// <summary>
/// Builds a Mapper 31 .nes ROM for a given NSF by generating nes_player's
/// song.inc and invoking ca65/ld65 - see README.md "How it works".
/// </summary>
public static class Mapper31RomBuilder
{
    /// <param name="imagePath">
    /// Optional 128x128 PNG shown centered on the on-screen menu (NSF2NES.Cli
    /// --image) - converted via NSF2NES.Png2Chr/ImageIncGenerator.cs, stored in
    /// its own reserved ROM bank (see Mapper31CfgGenerator.Generate hasImage).
    /// Null skips the image entirely (upload_image, core/ppu.s, becomes a
    /// no-op, and no bank is reserved for it).
    /// </param>
    /// <param name="imageSettings">How the image is converted; null = color, no dither.</param>
    /// <param name="textAlign">Alignment of the song name/artist/copyright lines (see <see cref="SongText"/>).</param>
    public static void Build(
        string repoRoot, NsfHeader header, string nsfAbsolutePath, string outputPath, string? imagePath = null,
        ImageSettings? imageSettings = null, TextAlign textAlign = TextAlign.Left)
    {
        string nesPlayerDir = Path.Combine(repoRoot, "nes_player");
        long nsfDataLength = new FileInfo(nsfAbsolutePath).Length - NsfHeader.HeaderSize;
        bool hasImage = imagePath is not null;

        string songInc = SongIncGenerator.Generate(header, nsfAbsolutePath, nsfDataLength, hasImage, textAlign);
        File.WriteAllText(Path.Combine(nesPlayerDir, "core", "song.inc"), songInc);

        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        string cfg = Mapper31CfgGenerator.Generate(pad, nsfDataLength, hasImage);
        File.WriteAllText(Path.Combine(nesPlayerDir, "mappers", "mapper31.cfg"), cfg);

        ImageIncGenerator.Sources image = ImageIncGenerator.Generate(imagePath, imageSettings);
        File.WriteAllText(Path.Combine(nesPlayerDir, "res", "image.inc"), image.Inc);
        File.WriteAllText(Path.Combine(nesPlayerDir, "res", "image.s"), image.Data);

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
        ProcessRunner.Run(ca65, ["res/image.s", "-o", "obj/image.o"], nesPlayerDir);

        string[] objFiles = [
            .. coreSources.Select(name => $"obj/{name}.o"), "obj/mapper31.o", "obj/font.o", "obj/image.o"
        ];
        ProcessRunner.Run(
            ld65,
            ["-C", "mappers/mapper31.cfg", "-o", "nes_player.nes", .. objFiles],
            nesPlayerDir);

        File.Copy(Path.Combine(nesPlayerDir, "nes_player.nes"), outputPath, overwrite: true);
    }
}
