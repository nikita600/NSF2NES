namespace NSF2NES.Core;

/// <summary>
/// Expansion audio chip flags from the NSF header (offset 0x7B).
/// See https://wiki.nesdev.org/w/index.php/NSF
/// </summary>
[Flags]
public enum ExpansionChips : byte
{
    None = 0,
    Vrc6 = 1 << 0,
    Vrc7 = 1 << 1,
    Fds = 1 << 2,
    Mmc5 = 1 << 3,
    Namco163 = 1 << 4,
    Sunsoft5B = 1 << 5,
}
