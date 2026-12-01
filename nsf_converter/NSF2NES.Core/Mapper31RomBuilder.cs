using NSF2NES.Core.ApuCapture;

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
    /// Null uses <paramref name="defaultCover"/>.
    /// </param>
    /// <param name="imageSettings">How the image is converted; null = color, no dither. Ignored for the default cover.</param>
    /// <param name="defaultCover">Artwork used when <paramref name="imagePath"/> is null.</param>
    /// <param name="ramOptions">Player RAM placement overrides; null = automatic.</param>
    /// <param name="font">Font CHR from <see cref="FontAtlas.Load"/>; null = built-in.</param>
    /// <returns>The APU capture plan and RAM layout used for this ROM, for build logs.</returns>
    public static (ApuCapturePlan Capture, PlayerRamLayout Ram) Build(
        string repoRoot, NsfHeader header, string nsfAbsolutePath, string outputPath, string? imagePath = null,
        ImageSettings? imageSettings = null, DefaultCover defaultCover = DefaultCover.Nes,
        PlayerRamOptions? ramOptions = null, byte[]? font = null)
    {
        string nesPlayerDir = Path.Combine(repoRoot, "nes_player");
        long nsfDataLength = new FileInfo(nsfAbsolutePath).Length - NsfHeader.HeaderSize;
        if (imagePath is null)
        {
            imagePath = ImageIncGenerator.DefaultCoverPath(repoRoot, defaultCover);
            imageSettings = ImageSettings.Color;
        }
        const bool hasImage = true;

        byte[] data = File.ReadAllBytes(nsfAbsolutePath)[NsfHeader.HeaderSize..];
        (ApuCapturePlan capture, PlayerRamLayout ram) = Plan(header, data, ramOptions ?? PlayerRamOptions.Auto);
        // ca65 can't open absolute paths with non-ASCII characters, so song.inc
        // only uses paths relative to nes_player/.
        const string dataPath = "core/nsf_data.bin";
        const string nsfCopy = "core/input.nsf";
        File.WriteAllBytes(Path.Combine(nesPlayerDir, dataPath), capture.Data);
        File.Copy(nsfAbsolutePath, Path.Combine(nesPlayerDir, nsfCopy), overwrite: true);

        string songInc = SongIncGenerator.Generate(
            header, nsfCopy, nsfDataLength, hasImage, (capture, dataPath), ram);
        File.WriteAllText(Path.Combine(nesPlayerDir, "core", "song.inc"), songInc);

        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        string cfg = Mapper31CfgGenerator.Generate(
            pad, nsfDataLength, hasImage, capture, SongText.HasTrackTitles(header), ram);
        File.WriteAllText(Path.Combine(nesPlayerDir, "mappers", "mapper31.cfg"), cfg);

        ImageIncGenerator.Sources image = ImageIncGenerator.Generate(imagePath, imageSettings);
        File.WriteAllText(Path.Combine(nesPlayerDir, "res", "image.inc"), image.Inc);
        File.WriteAllText(Path.Combine(nesPlayerDir, "res", "image.s"), image.Data);

        string ca65 = RepoLayout.ResolveCc65Tool(repoRoot, "ca65");
        string ld65 = RepoLayout.ResolveCc65Tool(repoRoot, "ld65");

        string objDir = Path.Combine(nesPlayerDir, "obj");
        Directory.CreateDirectory(objDir);

        string[] coreSources = ["main", "apu", "ppu", "decimal", "input", "song", "scope"];
        foreach (string name in coreSources)
        {
            ProcessRunner.Run(ca65, [$"core/{name}.s", "-o", $"obj/{name}.o"], nesPlayerDir);
        }
        ProcessRunner.Run(ca65, ["mappers/mapper31.s", "-o", "obj/mapper31.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, [FontAtlas.PrepareSource(nesPlayerDir, font), "-o", "obj/font.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, ["res/image.s", "-o", "obj/image.o"], nesPlayerDir);
        ProcessRunner.Run(ca65, ["res/scope_chr.s", "-o", "obj/scope_chr.o"], nesPlayerDir);

        string[] objFiles = [
            .. coreSources.Select(name => $"obj/{name}.o"), "obj/mapper31.o", "obj/font.o", "obj/image.o", "obj/scope_chr.o"
        ];
        ProcessRunner.Run(
            ld65,
            ["-C", "mappers/mapper31.cfg", "-o", "nes_player.nes", .. objFiles],
            nesPlayerDir);

        File.Copy(Path.Combine(nesPlayerDir, "nes_player.nes"), outputPath, overwrite: true);
        return (capture, ram);
    }

    /// <summary>
    /// Traces the NSF, places the player RAM block (shadow + RAMCODE/BSS +
    /// APU shims) where the song doesn't use RAM, and patches the APU stores
    /// to the shims. Without room for the shims, the block shrinks to the
    /// fixed part and capture is off. The patched data is re-traced and
    /// dropped for the untouched NSF if the APU would hear anything different.
    /// </summary>
    /// <param name="data">The NSF file's bytes past its 128-byte header.</param>
    public static (ApuCapturePlan Capture, PlayerRamLayout Ram) Plan(
        NsfHeader header, byte[] data, PlayerRamOptions options,
        int framesPerSong = ApuWritePatcher.DefaultFramesPerSong, int verifyFrames = 60 * 60)
    {
        var tracer = new NsfTracer(header, data);
        tracer.TraceAllSongs(framesPerSong);
        ApuPatchSites sites = ApuWritePatcher.FindSites(tracer);

        const int fixedSize = Mapper31CfgGenerator.FixedRamSize;
        PlayerRamLayout? ram = sites.ShimKeys.Count > 0
            ? PlayerRamAllocator.TryAllocate(tracer, fixedSize + sites.ShimRamSize, options)
            : null;
        if (ram is null)
        {
            ram = PlayerRamAllocator.Allocate(tracer, fixedSize, options);
            IReadOnlyList<string> notes = sites.ShimKeys.Count > 0
                ? [.. sites.Notes, $"no room for {sites.ShimRamSize} bytes of APU shims next to the player RAM."]
                : sites.Notes;
            return (ApuWritePatcher.Disabled(data, notes, sites.Unpatched), ram);
        }

        ApuCapturePlan plan = ApuWritePatcher.Plan(
            header, data, sites, shadowAddress: ram.RamBase, shimStart: (ushort)(ram.RamBase + fixedSize));
        if (ApuWritePatcher.Verify(header, data, plan, verifyFrames) is { } mismatch)
        {
            plan = ApuWritePatcher.Disabled(data, [$"patched code failed verification ({mismatch})"]);
        }

        if (tracer.RebanksSlot7)
        {
            ram = ram with { Notes = [.. ram.Notes, "Warning: the song rebanks $F000-$FFFF ($5FFF), which is not supported."] };
        }

        return (plan, ram);
    }
}
