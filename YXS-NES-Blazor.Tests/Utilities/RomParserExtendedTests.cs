using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应《测试与验收策略》v3.0 §12.2：ROM 解析器输入验证。
/// 测试 iNES/FDS/NSF 头部解析、CRC32 算法锁定、区域检测。
/// </summary>
public sealed class RomParserExtendedTests
{
    // === iNES 解析 ===

    [Fact]
    public void ParseHeader_ValidNrom_ReturnsCorrectMapper()
    {
        var rom = new byte[16 + 16384 + 8192];
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A; // "NES\x1A"
        rom[4] = 1; // PRG pages
        rom[5] = 1; // CHR pages
        rom[6] = 0; // Mapper low + mirror
        rom[7] = 0; // Mapper high

        var info = RomParser.ParseHeader(rom);
        Assert.True(info.IsValid);
        Assert.Equal(0, info.MapperNo);
        Assert.True(info.PrgRomSize > 0);
        Assert.True(info.ChrRomSize > 0);
    }

    [Fact]
    public void ParseHeader_Mapper1_ReturnsMapperOne()
    {
        var rom = new byte[16 + 32768 + 8192];
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A;
        rom[4] = 2; // 2 PRG pages
        rom[5] = 1;
        rom[6] = 0x10; // Mapper 1 low nibble

        var info = RomParser.ParseHeader(rom);
        Assert.True(info.IsValid);
        Assert.Equal(1, info.MapperNo);
    }

    [Fact]
    public void ParseHeader_WithTrainer_SetsHasTrainer()
    {
        var rom = new byte[16 + 512 + 16384 + 8192];
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A;
        rom[4] = 1; rom[5] = 1;
        rom[6] = 0x04; // Trainer bit set

        var info = RomParser.ParseHeader(rom);
        Assert.True(info.IsValid);
        Assert.True(info.HasTrainer);
    }

    // === 无效输入 ===

    [Fact]
    public void ParseHeader_EmptyArray_ReturnsInvalid()
    {
        var info = RomParser.ParseHeader([]);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void ParseHeader_Null_ReturnsInvalid()
    {
        var info = RomParser.ParseHeader(null!);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void ParseHeader_TooSmall_ReturnsInvalid()
    {
        var rom = new byte[15]; // 小于最小 16 字节头部
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A;

        var info = RomParser.ParseHeader(rom);
        Assert.False(info.IsValid);
    }

    [Fact]
    public void ParseHeader_BadMagic_ReturnsInvalid()
    {
        var rom = new byte[16 + 16384 + 8192];
        rom[0] = 0x00; rom[1] = 0x00; rom[2] = 0x00; rom[3] = 0x00;

        var info = RomParser.ParseHeader(rom);
        Assert.False(info.IsValid);
    }

    // === CRC32 ===

    [Fact]
    public void ComputeCRC32_KnownInput_ProducesKnownOutput()
    {
        // "123456789" → CRC32 = 0xCBF43926
        var data = System.Text.Encoding.ASCII.GetBytes("123456789");
        var crc = RomParser.ComputeCRC32(data, 0, data.Length);
        Assert.Equal(0xCBF43926u, crc);
    }

    [Fact]
    public void ComputeCRC32_EmptyData_ReturnsZero()
    {
        var crc = RomParser.ComputeCRC32([], 0, 0);
        Assert.Equal(0u, crc);
    }

    [Fact]
    public void ComputeCRC32_OffsetAndLength_ClampedToBounds()
    {
        var data = System.Text.Encoding.ASCII.GetBytes("123456789");
        // 请求超过数组边界，应自动裁剪
        var crc = RomParser.ComputeCRC32(data, 0, 100);
        Assert.Equal(0xCBF43926u, crc); // 同完整输入
    }

    // === DetectRegion ===

    [Theory]
    [InlineData(null, "NTSC")]
    [InlineData("", "NTSC")]
    [InlineData("game.nes", "NTSC")]
    [InlineData("game (E).nes", "PAL")]
    [InlineData("game (Europe).nes", "PAL")]
    [InlineData("game (PAL).nes", "PAL")]
    [InlineData("Super Mario Bros (E) [!].nes", "PAL")]
    public void DetectRegion_ReturnsExpected(string? fileName, string expected)
    {
        Assert.Equal(expected, RomParser.DetectRegion(fileName));
    }

    // === SRAM 标志 ===

    [Fact]
    public void ParseHeader_WithBattery_HasSram()
    {
        var rom = new byte[16 + 16384 + 8192];
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A;
        rom[4] = 1; rom[5] = 1;
        rom[6] = 0x02; // Battery bit

        var info = RomParser.ParseHeader(rom);
        Assert.True(info.IsValid);
        Assert.True(info.HasSRAM);
    }
}
