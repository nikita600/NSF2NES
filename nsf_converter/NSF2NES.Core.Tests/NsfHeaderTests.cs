using System.Text;
using NSF2NES.Core;

namespace NSF2NES.Core.Tests;

public class NsfHeaderTests
{
    [Fact]
    public void Parse_ReadsBasicFields()
    {
        byte[] data = BuildMinimalHeader();

        NsfHeader header = NsfHeader.Parse(data);

        Assert.Equal(1, header.Version);
        Assert.Equal(3, header.TotalSongs);
        Assert.Equal(1, header.StartingSong);
        Assert.Equal(0x8000, header.LoadAddress);
        Assert.Equal(0x8003, header.InitAddress);
        Assert.Equal(0x8006, header.PlayAddress);
        Assert.Equal("Test Song", header.SongName);
        Assert.Equal(ExpansionChips.None, header.ExpansionChips);
        Assert.False(header.UsesBankswitching);
    }

    [Fact]
    public void Parse_DetectsBankswitching()
    {
        byte[] data = BuildMinimalHeader();
        data[0x71] = 0x01; // second bankswitch register non-zero

        NsfHeader header = NsfHeader.Parse(data);

        Assert.True(header.UsesBankswitching);
    }

    [Fact]
    public void Parse_ThrowsOnBadMagic()
    {
        byte[] data = BuildMinimalHeader();
        data[0] = (byte)'X';

        Assert.Throws<InvalidDataException>(() => NsfHeader.Parse(data));
    }

    [Fact]
    public void Parse_ThrowsOnTruncatedHeader()
    {
        byte[] data = BuildMinimalHeader()[..0x40];

        Assert.Throws<InvalidDataException>(() => NsfHeader.Parse(data));
    }

    private static byte[] BuildMinimalHeader()
    {
        var data = new byte[NsfHeader.HeaderSize];
        Encoding.ASCII.GetBytes("NESM").CopyTo(data, 0);
        data[4] = 0x1A;
        data[5] = 1; // version
        data[6] = 3; // total songs
        data[7] = 1; // starting song
        WriteU16(data, 0x08, 0x8000); // load address
        WriteU16(data, 0x0A, 0x8003); // init address
        WriteU16(data, 0x0C, 0x8006); // play address
        Encoding.ASCII.GetBytes("Test Song").CopyTo(data, 0x0E);
        return data;
    }

    private static void WriteU16(byte[] data, int offset, ushort value)
    {
        data[offset] = (byte)(value & 0xFF);
        data[offset + 1] = (byte)(value >> 8);
    }
}
