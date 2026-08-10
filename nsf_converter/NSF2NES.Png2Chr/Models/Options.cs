namespace NSF2NES.Png2Chr;

public sealed class Options
{
    public string Input;
    public string Out = "nes_out";
    public int TilesW = 32;
    public int TilesH = 30;
    public string Fit = "contain";        // contain | stretch | crop | none
    public bool Dither = false;
    public double DitherStrength = 0.85;
    public int? Backdrop = null;          // индекс мастер-палитры
    public int BgPalettes = 4;
    public int SprPalettes = 4;
    public int MaxSprites = 64;
    public int SpriteHeight = 8;          // 8 | 16
    public int MaxPerScanline = 8;        // 0 = без лимита
    public double MinGain = 1.0;
    public int Iters = 3;
    public int BgTileLimit = 256;
    public bool ReserveBlank = false;
    public bool NoSprites = false;
    public bool PadChr = false;
}
