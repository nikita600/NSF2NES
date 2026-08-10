namespace NSF2NES.Png2Chr;

public sealed class BlockCeilingResult
{
    public int Width, Height;
    public Image Target = null!, BgImage = null!, SprImage = null!, FinalImage = null!;

    /// <summary>
    /// Все различные индексы NesPalette.Usable, реально встретившиеся хоть
    /// в одном блоке (фон или спрайт), отсортированные по возрастанию.
    /// Blocks независимы, так что это не "палитра" в смысле железа - просто
    /// список цветов, которые в сумме понадобились. На реальном железе
    /// единовременно видно не больше 25 (13 фоновых + 12 спрайтовых, минус
    /// пересечения) - если тут заметно больше, это наглядно показывает, что
    /// результат не собираем на PPU.
    /// </summary>
    public int[] UsedColors = [];
}
