namespace NSF2NES.Core;

/// <summary>
/// How the menu image is converted (see <see cref="ImageIncGenerator.BuildOptions"/>).
/// </summary>
/// <param name="Grayscale">Only the four NES grays: they fit in one background palette, so no detail is lost to per-block palette choice.</param>
/// <param name="Dither">png2chr dither mode: <c>none</c>, <c>fs</c> (Floyd-Steinberg) or <c>ordered</c> (Bayer 4x4).</param>
/// <param name="DitherStrength">0..1; ignored when <paramref name="Dither"/> is <c>none</c>.</param>
/// <param name="TintHues">0 = off; 1-3 = background palettes are lightness ramps of that many hues (png2chr tint mode).</param>
public sealed record ImageSettings(bool Grayscale = false, string Dither = "none", double DitherStrength = 1.0, int TintHues = 0)
{
    public static readonly ImageSettings Color = new();

    /// <summary>Grayscale with ordered dither: the best detail on the covers tested so far.</summary>
    public static readonly ImageSettings Gray = new(Grayscale: true, Dither: "ordered");
}
