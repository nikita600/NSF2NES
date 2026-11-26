namespace NSF2NES.Png2Chr;

public sealed class BlockCeilingResult
{
    public int Width, Height;
    public Image Target = null!, BgImage = null!, SprImage = null!, FinalImage = null!;

    /// <summary>
    /// All distinct NesPalette.Usable indices used by any block (background
    /// or sprite), sorted ascending. Blocks are independent, so this is not a
    /// hardware palette, just the total set of colors needed. Real hardware
    /// shows at most 25 at once (13 background + 12 sprite); a much larger
    /// count shows the result can't be built on the PPU.
    /// </summary>
    public int[] UsedColors = [];
}
