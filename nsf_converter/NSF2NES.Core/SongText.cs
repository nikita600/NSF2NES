using System.Text;

namespace NSF2NES.Core;

/// <summary>
/// Text lines of the player screen, all centered: song name/artist/copyright
/// at the top (rows 1/3/5, core/song.s print_song_info; start columns emitted
/// into song.inc as SONG_NAME_COL/ARTIST_COL/COPYRIGHT_COL) and the per-track
/// titles (core/song.s draw_track_title).
/// </summary>
public static class SongText
{
    public const int ScreenCols = 32;

    /// <summary>NSF header fields are 32 bytes including the terminating zero.</summary>
    public const int MaxLength = 31;

    /// <summary>Start column that centers the text on its 32-tile row.</summary>
    public static int Column(string text)
    {
        int len = Math.Min(Encoding.ASCII.GetByteCount(text), ScreenCols);
        return (ScreenCols - len) / 2;
    }

    internal static void AppendColumns(StringBuilder sb, NsfHeader header)
    {
        sb.AppendLine($"SONG_NAME_COL     = {Column(header.SongName)}");
        sb.AppendLine($"ARTIST_COL        = {Column(header.Artist)}");
        sb.AppendLine($"COPYRIGHT_COL     = {Column(header.Copyright)}");
    }

    /// <summary>ROM space the track title table may take: one 4KB bank on Mapper 31.</summary>
    public const int MaxTrackTitlesSize = 0x1000;

    /// <summary>Title of a 1-based track as the ROM stores it: truncated to <see cref="MaxLength"/>, trailing spaces dropped.</summary>
    public static string TrackTitle(NsfHeader header, int track)
    {
        string title = track >= 1 && track <= header.TrackTitles.Count ? header.TrackTitles[track - 1] : "";
        return (title.Length > MaxLength ? title[..MaxLength] : title).TrimEnd();
    }

    public static bool HasTrackTitles(NsfHeader header) =>
        Enumerable.Range(1, header.TotalSongs).Any(t => TrackTitle(header, t).Length > 0);

    /// <summary>Bytes the table from <see cref="AppendTrackTitles"/> takes.</summary>
    public static int TrackTitlesSize(NsfHeader header) =>
        2 * header.TotalSongs + 2 + Enumerable.Range(1, header.TotalSongs)
            .Select(t => TrackTitle(header, t).Length)
            .Where(len => len > 0)
            .Sum(len => len + 2);

    /// <summary>
    /// Emits NSF_TRACK_TITLES and the track_title_lo/hi tables core/song.s's
    /// draw_track_title reads: one pointer per track to its start column
    /// byte followed by the zero-terminated text; untitled tracks share one
    /// empty entry. With no titles at all, NSF_TRACK_TITLES = 0 and the
    /// tables are empty labels in the current segment.
    /// </summary>
    /// <param name="segment">Segment the table goes into when there are titles.</param>
    internal static void AppendTrackTitles(StringBuilder sb, NsfHeader header, string segment)
    {
        if (!HasTrackTitles(header))
        {
            sb.AppendLine("NSF_TRACK_TITLES = 0");
            sb.AppendLine("track_title_lo:");
            sb.AppendLine("track_title_hi:");
            return;
        }

        int size = TrackTitlesSize(header);
        if (size > MaxTrackTitlesSize)
        {
            throw new NotSupportedException(
                $"Track titles take {size} bytes of ROM, more than the {MaxTrackTitlesSize} available - shorten them.");
        }

        string[] labels = [.. Enumerable.Range(1, header.TotalSongs)
            .Select(t => TrackTitle(header, t).Length > 0 ? $"track_title_{t}" : "track_title_none")];

        sb.AppendLine("NSF_TRACK_TITLES = 1");
        sb.AppendLine($".segment \"{segment}\"");
        AppendByteRows(sb, "track_title_lo", labels.Select(l => $"<{l}"));
        AppendByteRows(sb, "track_title_hi", labels.Select(l => $">{l}"));
        for (int t = 1; t <= header.TotalSongs; t++)
        {
            string title = TrackTitle(header, t);
            if (title.Length > 0)
            {
                sb.AppendLine($"track_title_{t}:");
                IEnumerable<byte> bytes = Encoding.ASCII.GetBytes(title).Prepend((byte)Column(title)).Append((byte)0);
                sb.AppendLine($"    .byte {string.Join(", ", bytes)}");
            }
        }
        sb.AppendLine("track_title_none:");
        sb.AppendLine("    .byte 0, 0");
    }

    private static void AppendByteRows(StringBuilder sb, string label, IEnumerable<string> values)
    {
        sb.AppendLine($"{label}:");
        foreach (string[] chunk in values.Chunk(16))
        {
            sb.AppendLine($"    .byte {string.Join(", ", chunk)}");
        }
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
