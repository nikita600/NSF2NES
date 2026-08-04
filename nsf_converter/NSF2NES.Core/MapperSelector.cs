namespace NSF2NES.Core;

/// <summary>
/// Picks the target mapper matching an NSF's expansion audio chip.
/// See README.md "Target mapper selection" - FDS and combined/multi-chip
/// NSFs are not supported yet.
/// </summary>
public static class MapperSelector
{
    public static TargetMapper Select(ExpansionChips chips) => chips switch
    {
        ExpansionChips.None => TargetMapper.Mapper31Nsf,
        ExpansionChips.Vrc6 => TargetMapper.Mapper24Vrc6,
        ExpansionChips.Vrc7 => TargetMapper.Mapper85Vrc7,
        ExpansionChips.Mmc5 => TargetMapper.Mapper5Mmc5,
        ExpansionChips.Namco163 => TargetMapper.Mapper19Namco163,
        ExpansionChips.Sunsoft5B => TargetMapper.Mapper69Sunsoft5B,
        ExpansionChips.Fds =>
            throw new NotSupportedException("FDS audio is not supported yet (see README.md limitations)."),
        _ =>
            throw new NotSupportedException($"Unsupported or combined expansion chip flags: {chips}."),
    };
}
