using VirtualNes.Core;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 输入转换器测试：KeyboardEvent.code / Gamepad API → NES 按钮映射。
/// 这两个类此前覆盖率为 0，且是前端输入链路的纯函数边界，适合用表驱动测试锁定映射契约。
/// </summary>
public sealed class ConverterTests
{
    // === KeyMappingConverter ===

    [Theory]
    [InlineData("ArrowUp", EnumButtonType.UP)]
    [InlineData("KeyW", EnumButtonType.UP)]
    [InlineData("ArrowDown", EnumButtonType.DOWN)]
    [InlineData("KeyS", EnumButtonType.DOWN)]
    [InlineData("ArrowLeft", EnumButtonType.LEFT)]
    [InlineData("KeyA", EnumButtonType.LEFT)]
    [InlineData("ArrowRight", EnumButtonType.RIGHT)]
    [InlineData("KeyD", EnumButtonType.RIGHT)]
    [InlineData("KeyJ", EnumButtonType.A)]
    [InlineData("KeyZ", EnumButtonType.A)]
    [InlineData("KeyK", EnumButtonType.B)]
    [InlineData("KeyX", EnumButtonType.B)]
    [InlineData("Space", EnumButtonType.START)]
    [InlineData("Enter", EnumButtonType.START)]
    [InlineData("KeyF", EnumButtonType.START)]
    [InlineData("ShiftLeft", EnumButtonType.SELECT)]
    [InlineData("ShiftRight", EnumButtonType.SELECT)]
    [InlineData("KeyG", EnumButtonType.SELECT)]
    public void FromKeyboardCode_MapsKnownCodes(string code, EnumButtonType expected)
        => Assert.Equal(expected, KeyMappingConverter.FromKeyboardCode(code));

    [Theory]
    [InlineData("KeyQ")]
    [InlineData("Escape")]
    [InlineData("")]
    public void FromKeyboardCode_UnknownCode_ReturnsNone(string code)
        => Assert.Equal(EnumButtonType.NONE, KeyMappingConverter.FromKeyboardCode(code));

    [Theory]
    [InlineData(EnumButtonType.UP)]
    [InlineData(EnumButtonType.DOWN)]
    [InlineData(EnumButtonType.LEFT)]
    [InlineData(EnumButtonType.RIGHT)]
    [InlineData(EnumButtonType.A)]
    [InlineData(EnumButtonType.B)]
    [InlineData(EnumButtonType.START)]
    [InlineData(EnumButtonType.SELECT)]
    public void GetKeyLabel_CommonButtons_AreNotEmpty(EnumButtonType button)
        => Assert.False(string.IsNullOrWhiteSpace(KeyMappingConverter.GetKeyLabel(button)));

    [Fact]
    public void GetKeyLabel_UnmappedButton_ReturnsEmpty()
        => Assert.Equal("", KeyMappingConverter.GetKeyLabel(EnumButtonType.NONE));

    // === GamepadStateConverter ===

    [Theory]
    [InlineData(0, EnumButtonType.A)]
    [InlineData(1, EnumButtonType.B)]
    [InlineData(8, EnumButtonType.SELECT)]
    [InlineData(9, EnumButtonType.START)]
    [InlineData(12, EnumButtonType.UP)]
    [InlineData(13, EnumButtonType.DOWN)]
    [InlineData(14, EnumButtonType.LEFT)]
    [InlineData(15, EnumButtonType.RIGHT)]
    public void FromButtonIndex_MapsStandardLayout(int index, EnumButtonType expected)
        => Assert.Equal(expected, GamepadStateConverter.FromButtonIndex(index));

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(16)]
    public void FromButtonIndex_Unmapped_ReturnsNone(int index)
        => Assert.Equal(EnumButtonType.NONE, GamepadStateConverter.FromButtonIndex(index));

    [Theory]
    [InlineData(0, -1.0, EnumButtonType.LEFT)]
    [InlineData(0, 1.0, EnumButtonType.RIGHT)]
    [InlineData(1, -1.0, EnumButtonType.UP)]
    [InlineData(1, 1.0, EnumButtonType.DOWN)]
    public void FromAxis_OutsideDeadZone_MapsDirection(int axis, double value, EnumButtonType expected)
        => Assert.Equal(expected, GamepadStateConverter.FromAxis(axis, value));

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(0, 0.29)]
    [InlineData(0, -0.29)]
    [InlineData(1, 0.1)]
    public void FromAxis_InsideDeadZone_ReturnsNone(int axis, double value)
        => Assert.Equal(EnumButtonType.NONE, GamepadStateConverter.FromAxis(axis, value));

    [Theory]
    [InlineData(0, 0.3, EnumButtonType.RIGHT)]
    [InlineData(1, -0.3, EnumButtonType.UP)]
    public void FromAxis_AtDeadZoneBoundary_IsTreatedAsInput(int axis, double value, EnumButtonType expected)
        => Assert.Equal(expected, GamepadStateConverter.FromAxis(axis, value));

    [Fact]
    public void FromAxis_UnknownAxis_ReturnsNone()
        => Assert.Equal(EnumButtonType.NONE, GamepadStateConverter.FromAxis(2, 1.0));
}
