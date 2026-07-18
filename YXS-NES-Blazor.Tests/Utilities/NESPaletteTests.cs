using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应《测试与验收策略》v3.0 §15：NES 调色板数据完整性。
/// 验证 64 色索引查表 RGBA 转换、边界遮蔽、已知颜色值锁定。
/// </summary>
public sealed class NESPaletteTests
{
    [Fact]
    public void Palette_Has64Colors()
    {
        Assert.Equal(64 * 4, NESPalette.Palette.Length); // 64 色 × 4 字节 RGBA
    }

    [Fact]
    public void GetColor_Index0_IsGray()
    {
        // Palette 数据: 0x66,0x66,0x66,0xFF → GetColor 返回 LE uint RGBA
        var color = NESPalette.GetColor(0);
        Assert.Equal(0x66u, color & 0xFF);          // R (低字节)
        Assert.Equal(0x66u, (color >> 8) & 0xFF);   // G
        Assert.Equal(0x66u, (color >> 16) & 0xFF);  // B
        Assert.Equal(0xFFu, (color >> 24) & 0xFF);  // A
    }

    [Fact]
    public void GetColor_OutOfRange_WrapsWithMask()
    {
        // 越界索引被 & 0x3F 遮蔽，与索引 0 相同
        var color0 = NESPalette.GetColor(0);
        var color64 = NESPalette.GetColor(64);
        var color128 = NESPalette.GetColor(128);

        Assert.Equal(color0, color64);
        Assert.Equal(color0, color128);
    }

    [Fact]
    public void GetColor_All64Indices_ReturnUniqueValues()
    {
        var colors = new HashSet<uint>();
        for (byte i = 0; i < 64; i++)
            colors.Add(NESPalette.GetColor(i));

        // 至少 50 个不同颜色（有一些重复是 NES 硬件特性）
        Assert.True(colors.Count >= 50, $"仅发现 {colors.Count} 种不同颜色");
    }

    [Fact]
    public void GetRgb_ReturnsValidComponents()
    {
        var (r, g, b) = NESPalette.GetRgb(0x21);
        Assert.True(r >= 0 && r <= 255);
        Assert.True(g >= 0 && g <= 255);
        Assert.True(b >= 0 && b <= 255);
    }

    [Fact]
    public void WriteRgba_FillsCorrectBuffer()
    {
        var buffer = new byte[4];
        NESPalette.WriteRgba(0x21, buffer, 0);

        // 应写入有效的 RGBA 字节
        Assert.NotEqual(0, buffer[0]); // 非全零
    }

    [Fact]
    public void GetColor_KnownWhite_IsBright()
    {
        var white = NESPalette.GetColor(0x20);
        // 0x20 = NES 白色/亮灰
        var r = (int)(white & 0xFF);
        var g = (int)((white >> 8) & 0xFF);
        var b = (int)((white >> 16) & 0xFF);

        Assert.InRange(r, 0xF0, 0xFF);
        Assert.InRange(g, 0xF0, 0xFF);
        Assert.InRange(b, 0xF0, 0xFF);
    }
}
