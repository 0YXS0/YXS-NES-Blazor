using VirtualNes.Core;

namespace YXS_NES_Blazor.Tests.Core;

/// <summary>
/// 对应 v3.0 §7：ControllerState 值语义与按钮位图。纯值类型测试，可并行。
/// </summary>
public sealed class ControllerStateTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void HasButton_ReadsCorrespondingPlayerRawField(int player)
    {
        var state = new ControllerState();
        uint flags = (uint)(EnumButtonType.A | EnumButtonType.START);
        switch (player)
        {
            case 0: state.raw0 = flags; break;
            case 1: state.raw1 = flags; break;
            case 2: state.raw2 = flags; break;
            case 3: state.raw3 = flags; break;
        }

        Assert.True(state.HasButton(player, EnumButtonType.A));
        Assert.True(state.HasButton(player, EnumButtonType.START));
        Assert.False(state.HasButton(player, EnumButtonType.B));

        // 其他玩家不受影响
        for (int other = 0; other < 4; other++)
        {
            if (other == player) continue;
            Assert.False(state.HasButton(other, EnumButtonType.A));
        }
    }

    [Fact]
    public void HasButton_OutOfRangePlayer_ReturnsFalse()
    {
        var state = new ControllerState { raw0 = (uint)EnumButtonType.A };

        Assert.False(state.HasButton(-1, EnumButtonType.A));
        Assert.False(state.HasButton(4, EnumButtonType.A));
    }

    [Fact]
    public void HasButton_CombinedFlags_RequiresAllBits()
    {
        var state = new ControllerState { raw0 = (uint)EnumButtonType.A };
        var combo = EnumButtonType.A | EnumButtonType.B;

        // HasButton 语义：要求组合中的所有位都按下
        Assert.False(state.HasButton(0, combo));

        state.raw0 = (uint)combo;
        Assert.True(state.HasButton(0, combo));
    }

    [Fact]
    public void Constructor_FromButtonArray_MapsFourPlayersAndSetsValid()
    {
        var state = new ControllerState(
        [
            EnumButtonType.A,
            EnumButtonType.B,
            EnumButtonType.SELECT,
            EnumButtonType.START,
        ]);

        Assert.True(state.valid);
        Assert.Equal((uint)EnumButtonType.A, state.raw0);
        Assert.Equal((uint)EnumButtonType.B, state.raw1);
        Assert.Equal((uint)EnumButtonType.SELECT, state.raw2);
        Assert.Equal((uint)EnumButtonType.START, state.raw3);
    }

    [Fact]
    public void EqualityOperator_IgnoresValid_ButEqualsIncludesIt()
    {
        var pressed = new ControllerState { raw0 = 1, valid = true };
        var samePressedInvalid = new ControllerState { raw0 = 1, valid = false };

        // 锁定现状语义：== 只比较 raw0-raw3；Equals 额外比较 valid
        Assert.True(pressed == samePressedInvalid);
        Assert.False(pressed.Equals(samePressedInvalid));

        var different = new ControllerState { raw0 = 2, valid = true };
        Assert.True(pressed != different);
        Assert.False(pressed.Equals(different));
    }
}
