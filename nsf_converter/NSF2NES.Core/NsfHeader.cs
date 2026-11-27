using System.Text;

namespace NSF2NES.Core;

/// <summary>
/// Parses the 128-byte NSF / NSF 2.0 header.
/// See https://wiki.nesdev.org/w/index.php/NSF
/// </summary>
/// <remarks>
/// Fields past offset 0x7B (NSF 2.0 metadata, e.g. NSF data length) are not
/// decoded yet — they are not needed for mapper selection or basic playback.
/// </remarks>
public sealed record NsfHeader
{
    public const int HeaderSize = 0x80;

    public required byte Version { get; init; }
    public required byte TotalSongs { get; init; }
    public required byte StartingSong { get; init; }
    public required ushort LoadAddress { get; init; }
    public required ushort InitAddress { get; init; }
    public required ushort PlayAddress { get; init; }
    public required string SongName { get; init; }
    public required string Artist { get; init; }
    public required string Copyright { get; init; }
    public required ushort NtscSpeed { get; init; }

    /// <summary>Init values for the eight $5FF8-$5FFF bankswitch registers.</summary>
    public required byte[] BankswitchInit { get; init; }

    public required ushort PalSpeed { get; init; }

    /// <summary>Bit 0: 0 = NTSC, 1 = PAL. Bit 1: PAL/NTSC dual-compatible.</summary>
    public required byte RegionFlags { get; init; }

    public required ExpansionChips ExpansionChips { get; init; }

    /// <summary>
    /// Per-track titles shown on the player screen; index 0 is track 1.
    /// Not part of the NSF header - supplied by the user. Missing or empty
    /// entries show no title.
    /// </summary>
    public IReadOnlyList<string> TrackTitles { get; init; } = [];

    /// <summary>True if any of the eight bankswitch init values is non-zero.</summary>
    public bool UsesBankswitching => Array.Exists(BankswitchInit, b => b != 0);

    public static NsfHeader Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException(
                $"NSF header must be at least {HeaderSize} bytes, got {data.Length}.");
        }

        if (data[0] != (byte)'N' || data[1] != (byte)'E' || data[2] != (byte)'S' ||
            data[3] != (byte)'M' || data[4] != 0x1A)
        {
            throw new InvalidDataException("Not an NSF file: missing 'NESM'+0x1A magic.");
        }

        return new NsfHeader
        {
            Version = data[5],
            TotalSongs = data[6],
            StartingSong = data[7],
            LoadAddress = ReadU16(data, 0x08),
            InitAddress = ReadU16(data, 0x0A),
            PlayAddress = ReadU16(data, 0x0C),
            SongName = ReadFixedString(data.Slice(0x0E, 32)),
            Artist = ReadFixedString(data.Slice(0x2E, 32)),
            Copyright = ReadFixedString(data.Slice(0x4E, 32)),
            NtscSpeed = ReadU16(data, 0x6E),
            BankswitchInit = data.Slice(0x70, 8).ToArray(),
            PalSpeed = ReadU16(data, 0x78),
            RegionFlags = data[0x7A],
            ExpansionChips = (ExpansionChips)data[0x7B],
        };
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    private static string ReadFixedString(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        ReadOnlySpan<byte> bytes = end >= 0 ? field[..end] : field;
        return Encoding.ASCII.GetString(bytes);
    }
}
