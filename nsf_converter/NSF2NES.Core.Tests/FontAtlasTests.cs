using System.Text.RegularExpressions;
using NSF2NES.Core;
using NSF2NES.Png2Chr;

namespace NSF2NES.Core.Tests;

public class FontAtlasTests
{
    private static readonly string Res = Path.Combine(RepoLayout.FindRoot(AppContext.BaseDirectory), "nes_player", "res");
    private static readonly string Template = Path.Combine(Res, "font_atlas.png");

    [Fact]
    public void Load_TemplateMatchesBuiltInFont()
    {
        byte[] builtIn = [.. File.ReadLines(Path.Combine(Res, "font.s"))
            .Where(line => line.TrimStart().StartsWith(".byte", StringComparison.Ordinal))
            .SelectMany(line => Regex.Matches(line.Split(';')[0], @"\$([0-9A-F]{2})"))
            .Select(m => Convert.ToByte(m.Groups[1].Value, 16))];

        Assert.Equal(builtIn, FontAtlas.Load(Template));
    }

    [Fact]
    public void Load_AcceptsIntegerUpscale()
    {
        Image source = Image.Load(Template);
        var scaled = new Image(source.Width * 4, source.Height * 4);
        for (int y = 0; y < scaled.Height; y++)
        {
            for (int x = 0; x < scaled.Width; x++)
            {
                var (r, g, b) = source.Get(x / 4, y / 4);
                int i = (y * scaled.Width + x) * 3;
                (scaled.Rgb[i], scaled.Rgb[i + 1], scaled.Rgb[i + 2]) = (r, g, b);
            }
        }

        Assert.Equal(FontAtlas.Load(Template), LoadSaved(scaled));
    }

    [Fact]
    public void Load_RejectsWrongSize()
    {
        Assert.Throws<InvalidDataException>(() => LoadSaved(new Image(128, 32)));
    }

    [Fact]
    public void Load_RejectsMissingGrid()
    {
        Assert.Throws<InvalidDataException>(() => LoadSaved(new Image(145, 37)));
    }

    [Fact]
    public void Load_RejectsDrawnSpace()
    {
        Image image = Image.Load(Template);
        int i = (1 * image.Width + 1) * 3; // top-left pixel of the first cell
        image.Rgb[i] = image.Rgb[i + 1] = image.Rgb[i + 2] = 255;

        Assert.Throws<InvalidDataException>(() => LoadSaved(image));
    }

    private static byte[] LoadSaved(Image image)
    {
        string path = Path.GetTempFileName();
        try
        {
            image.Save(path);
            return FontAtlas.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
