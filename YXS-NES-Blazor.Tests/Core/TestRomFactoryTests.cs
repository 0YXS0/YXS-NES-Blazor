using VirtualNes.Core;
using YXS_NES_Blazor.Server.Utilities;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Core;

/// <summary>
/// 对应《测试与验收策略》v3.0 §7（Core 输入层前置）与阶段 002 契约第 1 条：
/// 测试 ROM 生成器自检——输出确定、iNES 头合法（Core 与 Server 双视角）、SHA-256 黄金值锁定。
/// 不依赖 Core 静态状态，可并行。
/// </summary>
public sealed class TestRomFactoryTests
{
    [Fact]
    public void BuildNrom_DefaultParameters_IsDeterministic_AndMatchesGoldenSha256()
    {
        var first = TestRomFactory.BuildNrom();
        var second = TestRomFactory.BuildNrom();

        Assert.Equal(first, second);
        Assert.Equal(TestRomFactory.DefaultRomSha256, TestRomFactory.Sha256Hex(first));
    }

    [Fact]
    public void BuildNrom_HasExpectedLayout_HeaderPlusPrgPlusChr()
    {
        var rom = TestRomFactory.BuildNrom();

        Assert.Equal(TestRomFactory.TotalSize, rom.Length);
        Assert.Equal(16 + 16 * 1024 + 8 * 1024, rom.Length);
    }

    [Fact]
    public void BuildNrom_CoreNesHeader_IsValidMapper0Nrom()
    {
        var rom = TestRomFactory.BuildNrom();

        var header = NESHEADER.Read(rom);
        Assert.True(header.CheckValid());
        Assert.Equal(EnumRomType.NES, header.GetRomType());
        Assert.Equal(1, header.PRG_PAGE_SIZE);
        Assert.Equal(1, header.CHR_PAGE_SIZE);
        // Mapper = control1 高 4 位 | control2 高 4 位 << 4 → 0
        Assert.Equal(0, (header.control1 >> 4) | (header.control2 & 0xF0));
    }

    [Fact]
    public void BuildNrom_ServerRomParser_ReportsMapper0SizesAndBattery()
    {
        var withBattery = RomParser.ParseHeader(TestRomFactory.BuildNrom(batteryBacked: true));
        var withoutBattery = RomParser.ParseHeader(TestRomFactory.BuildNrom(batteryBacked: false));

        Assert.True(withBattery.IsValid);
        Assert.Equal(0, withBattery.MapperNo);
        Assert.Equal(16, withBattery.PrgRomSize);
        Assert.Equal(8, withBattery.ChrRomSize);
        Assert.True(withBattery.HasSRAM);
        Assert.False(withBattery.HasTrainer);

        Assert.True(withoutBattery.IsValid);
        Assert.False(withoutBattery.HasSRAM);
    }

    [Fact]
    public void BuildNrom_Parameters_OnlyChangeDeclaredBytes()
    {
        var baseline = TestRomFactory.BuildNrom();
        var otherBg = TestRomFactory.BuildNrom(backgroundColor: 0x16);
        var otherMarker = TestRomFactory.BuildNrom(sramMarker: 0x99);
        var noBattery = TestRomFactory.BuildNrom(batteryBacked: false);

        // 背景色/标记字节参数化：只影响 PRG 程序中对应的立即数
        Assert.Single(Diff(baseline, otherBg));
        Assert.Single(Diff(baseline, otherMarker));

        // 电池位仅影响头字节 6 的 bit1
        var batteryDiff = Assert.Single(Diff(baseline, noBattery));
        Assert.Equal(6, batteryDiff);
        Assert.Equal(0x02, baseline[6] & 0x02);
        Assert.Equal(0x00, noBattery[6] & 0x02);
    }

    [Fact]
    public void BuildNrom_InterruptVectors_PointIntoPrgProgram()
    {
        var rom = TestRomFactory.BuildNrom();
        const int prg = TestRomFactory.HeaderSize;

        // Reset → $C000（程序首字节 SEI = 0x78）
        Assert.Equal(0x00, rom[prg + 0x3FFC]);
        Assert.Equal(0xC0, rom[prg + 0x3FFD]);
        Assert.Equal(0x78, rom[prg + 0x0000]);

        // NMI 与 IRQ → $C031（RTI = 0x40）
        Assert.Equal(0x31, rom[prg + 0x3FFA]);
        Assert.Equal(0xC0, rom[prg + 0x3FFB]);
        Assert.Equal(0x31, rom[prg + 0x3FFE]);
        Assert.Equal(0xC0, rom[prg + 0x3FFF]);
        Assert.Equal(0x40, rom[prg + 0x0031]);
    }

    /// <summary>返回两个等长数组所有差异字节的索引</summary>
    private static List<int> Diff(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        var diffs = new List<int>();
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) diffs.Add(i);
        }
        return diffs;
    }
}
