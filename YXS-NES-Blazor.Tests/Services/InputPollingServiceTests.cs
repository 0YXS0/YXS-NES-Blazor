using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.Background;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.1：输入轮询服务。
/// 测试多连接输入设置、多玩家聚合、连接移除、边界条件。
/// </summary>
public sealed class InputPollingServiceTests
{
    private readonly InputPollingService _svc = new(NullLogger<InputPollingService>.Instance);

    // === SetInput + GetAggregatedState ===

    [Fact]
    public void SetInput_ThenGetAggregatedState_ReturnsCorrectButtons()
    {
        _svc.SetInput("conn-1", playerIndex: 0, buttonFlags: (uint)EnumButtonType.A);

        var state = _svc.GetAggregatedState();
        Assert.True(state.valid);
        Assert.True(state.HasButton(0, EnumButtonType.A));
    }

    [Fact]
    public void SetInput_AllFourPlayers_AllAggregated()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        _svc.SetInput("conn-1", 1, (uint)EnumButtonType.B);
        _svc.SetInput("conn-1", 2, (uint)(EnumButtonType.SELECT));
        _svc.SetInput("conn-1", 3, (uint)(EnumButtonType.START));

        var state = _svc.GetAggregatedState();
        Assert.True(state.valid);
        Assert.True(state.HasButton(0, EnumButtonType.A));
        Assert.True(state.HasButton(1, EnumButtonType.B));
        Assert.True(state.HasButton(2, EnumButtonType.SELECT));
        Assert.True(state.HasButton(3, EnumButtonType.START));
    }

    [Fact]
    public void SetInput_MultipleConnections_OrMerges()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        _svc.SetInput("conn-2", 0, (uint)EnumButtonType.B);

        var state = _svc.GetAggregatedState();
        Assert.True(state.HasButton(0, EnumButtonType.A));
        Assert.True(state.HasButton(0, EnumButtonType.B));
    }

    // === 无效 playerIndex ===

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(100)]
    public void SetInput_InvalidPlayerIndex_SilentlyIgnored(int badIndex)
    {
        _svc.SetInput("conn-1", badIndex, (uint)EnumButtonType.A);

        var state = _svc.GetAggregatedState();
        Assert.False(state.valid); // 无有效输入
    }

    // === RemoveConnection ===

    [Fact]
    public void RemoveConnection_ClearsInput()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        _svc.RemoveConnection("conn-1");

        var state = _svc.GetAggregatedState();
        Assert.False(state.valid);
    }

    [Fact]
    public void RemoveConnection_OnlyRemovesTarget()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        _svc.SetInput("conn-2", 0, (uint)EnumButtonType.B);
        _svc.RemoveConnection("conn-1");

        var state = _svc.GetAggregatedState();
        Assert.True(state.valid);
        Assert.False(state.HasButton(0, EnumButtonType.A)); // conn-1 移除
        Assert.True(state.HasButton(0, EnumButtonType.B));  // conn-2 保留
    }

    // === TryGetConnectionInput ===

    [Fact]
    public void TryGetConnectionInput_Existing_ReturnsTrue()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        Assert.True(_svc.TryGetConnectionInput("conn-1", out var state));
        Assert.True(state.HasButton(0, EnumButtonType.A));
    }

    [Fact]
    public void TryGetConnectionInput_NonExistent_ReturnsFalse()
    {
        Assert.False(_svc.TryGetConnectionInput("ghost", out _));
    }

    // === ConnectionCount ===

    [Fact]
    public void ConnectionCount_ReflectsActiveConnections()
    {
        Assert.Equal(0, _svc.ConnectionCount);
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        Assert.Equal(1, _svc.ConnectionCount);
        _svc.SetInput("conn-2", 0, (uint)EnumButtonType.B);
        Assert.Equal(2, _svc.ConnectionCount);
        _svc.RemoveConnection("conn-1");
        Assert.Equal(1, _svc.ConnectionCount);
    }

    // === 空状态 ===

    [Fact]
    public void GetAggregatedState_Empty_ReturnsInvalid()
    {
        var state = _svc.GetAggregatedState();
        Assert.False(state.valid);
    }

    // === 同一连接更新覆盖（非 OR）===

    [Fact]
    public void SetInput_SameConnection_Twice_ReplacesNotOrMerges()
    {
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.A);
        _svc.SetInput("conn-1", 0, (uint)EnumButtonType.B); // 替换，非 OR

        var state = _svc.GetAggregatedState();
        Assert.False(state.HasButton(0, EnumButtonType.A)); // 应已被替换
        Assert.True(state.HasButton(0, EnumButtonType.B));
    }
}
