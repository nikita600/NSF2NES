using System.Text;

namespace NSF2NES.Core;

public enum TextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>
/// Song name/artist/copyright lines at the top of the player screen (rows
/// 1/3/5, core/song.s print_song_info). Each line gets its own start column,
/// emitted into song.inc as SONG_NAME_COL/ARTIST_COL/COPYRIGHT_COL.
/// </summary>
public static class SongText
{
    public const int ScreenCols = 32;
    public const int Margin = 1;

    /// <summary>NSF header fields are 32 bytes including the terminating zero.</summary>
    public const int MaxLength = 31;

    /// <summary>Start column: 1-tile screen margin when the text fits, otherwise clamped so it stays on its row.</summary>
    public static int Column(string text, TextAlign align)
    {
        int len = Math.Min(Encoding.ASCII.GetByteCount(text), ScreenCols);
        int col = align switch
        {
            TextAlign.Center => (ScreenCols - len) / 2,
            TextAlign.Right => ScreenCols - Margin - len,
            _ => Margin,
        };
        return Math.Clamp(col, 0, ScreenCols - len);
    }

    internal static void AppendColumns(StringBuilder sb, NsfHeader header, TextAlign align)
    {
        sb.AppendLine($"SONG_NAME_COL     = {Column(header.SongName, align)}");
        sb.AppendLine($"ARTIST_COL        = {Column(header.Artist, align)}");
        sb.AppendLine($"COPYRIGHT_COL     = {Column(header.Copyright, align)}");
    }

    internal static void AppendStrings(StringBuilder sb, NsfHeader header)
    {
        AppendStringLabel(sb, "song_name_str", header.SongName);
        AppendStringLabel(sb, "artist_str", header.Artist);
        AppendStringLabel(sb, "copyright_str", header.Copyright);
    }

    // Emitted as raw byte values (not a ca65 string literal) so arbitrary
    // header bytes - including ones core/main.s's font can't render - never
    // risk breaking the assembler; ascii_to_tile falls back to a blank tile
    // for anything it doesn't recognize at runtime.
    private static void AppendStringLabel(StringBuilder sb, string label, string text)
    {
        sb.AppendLine($"{label}:");
        IEnumerable<byte> bytes = Encoding.ASCII.GetBytes(text).Append((byte)0);
        sb.AppendLine($"    .byte {string.Join(", ", bytes)}");
    }
}
