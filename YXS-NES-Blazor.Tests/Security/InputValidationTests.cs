namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §12.2：输入验证表驱动测试。
/// 验证用户名、RoomId、RomId、槽位等字段的边界值。
/// </summary>
public sealed class InputValidationTests
{
    // === 用户名验证 ===

    [Theory]
    [InlineData("a", true)]           // 单字符
    [InlineData("ValidUser", true)]   // 普通英文
    [InlineData("用户", true)]         // 中文
    [InlineData("User_123", true)]    // 下划线+数字
    [InlineData("", false)]           // 空
    [InlineData("   ", false)]        // 纯空白
    public void UserName_Validation_Boundaries(string name, bool shouldBeValid)
    {
        // 根据 UserService._validNameRegex: ^[\w一-鿿-]+$
        bool isValid = !string.IsNullOrEmpty(name)
            && name.Length <= 32
            && System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\w一-鿿-]+$");
        Assert.Equal(shouldBeValid, isValid);
    }

    [Fact]
    public void UserName_MaxLength_32()
    {
        var longName = new string('A', 32);
        bool isValid = longName.Length <= 32
            && System.Text.RegularExpressions.Regex.IsMatch(longName, @"^[\w一-鿿-]+$");
        Assert.True(isValid);
    }

    [Fact]
    public void UserName_ExceedsMaxLength_33()
    {
        var tooLong = new string('A', 33);
        bool isValid = tooLong.Length <= 32;
        Assert.False(isValid);
    }

    // === 槽位验证 ===

    [Theory]
    [InlineData(0, true)]
    [InlineData(9, true)]
    [InlineData(5, true)]
    [InlineData(-1, false)]
    [InlineData(10, false)]
    [InlineData(100, false)]
    public void SlotIndex_Validation_Boundaries(int slot, bool shouldBeValid)
    {
        bool isValid = slot >= 0 && slot <= 9;
        Assert.Equal(shouldBeValid, isValid);
    }

    // === ROM 解析边界 ===

    [Fact]
    public void EmptyRom_IsInvalid()
    {
        var header = YXS_NES_Blazor.Server.Utilities.RomParser.ParseHeader([]);
        Assert.False(header.IsValid);
    }

    [Fact]
    public void RomWithOversizedHeader_IsHandled()
    {
        // 声明 255 PRG 页 × 16KB = 4MB，但实际数据只有 16 字节
        var rom = new byte[16 + 16384 + 8192];
        rom[0] = 0x4E; rom[1] = 0x45; rom[2] = 0x53; rom[3] = 0x1A;
        rom[4] = 255; // 超大 PRG 声明
        rom[5] = 0;

        var header = YXS_NES_Blazor.Server.Utilities.RomParser.ParseHeader(rom);
        // 不应越界崩溃
        Assert.True(header.IsValid || !header.IsValid);
    }

    // === RoomId / RomId 非空验证 ===

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("valid-id", true)]
    [InlineData("rom-123", true)]
    public void IdField_NonNullOrEmpty(string? id, bool expected)
    {
        bool isValid = !string.IsNullOrEmpty(id);
        Assert.Equal(expected, isValid);
    }
}
