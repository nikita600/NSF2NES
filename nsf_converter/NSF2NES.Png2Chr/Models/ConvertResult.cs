namespace NSF2NES.Png2Chr;

public sealed class ConvertResult
{
    public int TilesW, TilesH, Width, Height, SpriteHeight;
    public int Backdrop;                  // индекс в Usable
    public int[][] BgPals;                // [npal][3] индексы в Usable
    public int[] BlkAssign;               // [bh*bw]
    public int BlockW, BlockH;
    public double[][][] BgPalRgb;         // [npal][4][3]
    public byte[][] BgTiles;              // [n][64]
    public int[] BgMap;                   // [tw*th]
    public byte[][] SprTiles;
    public int[] SprMap;                  // индекс тайла для каждого спрайта
    public List<(int y, int x, int pal)> Oam = new();
    public List<int[]> SprPalettes = new();
    public Image Target, BgImage, FinalImage, SprImage;
    public bool[] SprAlpha;
}
