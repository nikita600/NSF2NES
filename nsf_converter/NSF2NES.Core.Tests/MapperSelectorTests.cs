using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class MapperSelectorTests
{
    [Theory]
    [InlineData(ExpansionChips.None, TargetMapper.Mapper31Nsf)]
    [InlineData(ExpansionChips.Vrc6, TargetMapper.Mapper24Vrc6)]
    [InlineData(ExpansionChips.Vrc7, TargetMapper.Mapper85Vrc7)]
    [InlineData(ExpansionChips.Mmc5, TargetMapper.Mapper5Mmc5)]
    [InlineData(ExpansionChips.Namco163, TargetMapper.Mapper19Namco163)]
    [InlineData(ExpansionChips.Sunsoft5B, TargetMapper.Mapper69Sunsoft5B)]
    public void Select_MapsChipToMapper(ExpansionChips chips, TargetMapper expected)
    {
        Assert.Equal(expected, MapperSelector.Select(chips));
    }

    [Fact]
    public void Select_ThrowsForFds()
    {
        Assert.Throws<NotSupportedException>(() => MapperSelector.Select(ExpansionChips.Fds));
    }

    [Fact]
    public void Select_ThrowsForCombinedChips()
    {
        Assert.Throws<NotSupportedException>(
            () => MapperSelector.Select(ExpansionChips.Vrc6 | ExpansionChips.Vrc7));
    }
}
