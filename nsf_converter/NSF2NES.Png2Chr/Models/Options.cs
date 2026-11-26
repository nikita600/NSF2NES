namespace NSF2NES.Png2Chr;

public sealed class Options
{
    public string Input;
    public string Out = "nes_out";
    public int TilesW = 32;
    public int TilesH = 30;
    public string Fit = "contain";        // contain | stretch | crop | none
    public string Dither = "none";        // none | fs (Floyd-Steinberg) | ordered (Bayer 4x4)
    public double DitherStrength = 0.85;
    public int? Backdrop = null;          // master palette index
    public int BgPalettes = 4;
    public int[][] FixedBgPalettes = null; // master colors (3 each), kept as-is as the first BgPalettes slots
    public int SprPalettes = 4;
    public int MaxSprites = 64;
    public int SpriteHeight = 8;          // 8 | 16
    public int MaxPerScanline = 8;        // 0 = unlimited
    public double MinGain = 1.0;
    public int Iters = 3;
    public int BgTileLimit = 256;
    public bool ReserveBlank = false;
    public bool NoSprites = false;
    public bool PadChr = false;
    public bool Grayscale = false;        // only $0F/$00/$10/$30, luminance auto-levels
    public int TintHues = 0;              // 0 = off; else background palettes are hue ramps (Converter.Tint.cs)
    // Palette-block (2x2 tile) grid starts this many tile rows above the image,
    // so blocks line up with the screen's attribute grid when the image sits on
    // an odd tile row. 0 or 1. Writer's attribute table assumes 0.
    public int BlockOffsetY = 0;
}
