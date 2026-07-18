using YXS_NES_Blazor.Server.Services.Background;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.2：帧节拍纯状态计算器。
/// 不含定时器/线程，纯函数确定性测试。
/// </summary>
public sealed class FrameBudgetPacerTests
{
    private static readonly long Freq = 10_000_000; // 10 MHz = 1 tick / 100 ns
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0); // ~16.67ms

    // === BeginCycle：倍速 + 分数帧累加 ===

    [Fact]
    public void BeginCycle_At1x_ReturnsOneFramePerCycle()
    {
        var pacer = new TestableFrameBudgetPacer();
        Assert.Equal(1, pacer.BeginCycle(1.0));
    }

    [Fact]
    public void BeginCycle_At2x_ReturnsTwoFramesPerCycle()
    {
        var pacer = new TestableFrameBudgetPacer();
        Assert.Equal(2, pacer.BeginCycle(2.0));
    }

    [Fact]
    public void BeginCycle_AtHalfX_ReturnsOneEveryOtherCycle()
    {
        var pacer = new TestableFrameBudgetPacer();

        // 0.5x: 第一周期累加 0.5（不够 1），返回 0
        Assert.Equal(0, pacer.BeginCycle(0.5));
        // 第二周期累加 0.5+0.5=1，返回 1
        Assert.Equal(1, pacer.BeginCycle(0.5));
        // 第三周期又是 0
        Assert.Equal(0, pacer.BeginCycle(0.5));
    }

    [Fact]
    public void BeginCycle_At033x_AccumulatesFractionsCorrectly()
    {
        var pacer = new TestableFrameBudgetPacer();

        // 0.33x: 需要约 3 个周期才累积到 1 帧
        int totalFrames = 0;
        for (int i = 0; i < 9; i++)
            totalFrames += pacer.BeginCycle(0.33);

        // 9 周期 × 0.33 = ~3 帧（允许 ±1 的浮点误差）
        Assert.InRange(totalFrames, 2, 4);
    }

    // === CompleteCycle：帧预算补偿 ===

    [Fact]
    public void CompleteCycle_WithinBudget_NoDebt()
    {
        var pacer = new TestableFrameBudgetPacer();
        pacer.BeginCycle(1.0);

        // 在预算内完成（耗时 < 帧间隔预算）
        long budgetTicks = (long)(Freq * FrameInterval.TotalSeconds);
        int behind = pacer.CompleteCycle(1, budgetTicks / 2, Freq, FrameInterval);

        Assert.Equal(0, behind);
        Assert.Equal(0, pacer.FrameDebt);
    }

    [Fact]
    public void CompleteCycle_ExceedsBudget_AccumulatesDebt()
    {
        var pacer = new TestableFrameBudgetPacer();
        pacer.BeginCycle(1.0);

        // 花费 2 倍预算时间
        long budgetTicks = (long)(Freq * FrameInterval.TotalSeconds);
        int behind = pacer.CompleteCycle(1, budgetTicks * 2, Freq, FrameInterval);

        Assert.True(behind > 0, $"预期 behind > 0，实际 {behind}");
        Assert.True(pacer.FrameDebt > 0, $"预期 FrameDebt > 0，实际 {pacer.FrameDebt}");
    }

    [Fact]
    public void CompleteCycle_DebtReducesOnSubsequentCycles()
    {
        var pacer = new TestableFrameBudgetPacer();
        pacer.BeginCycle(1.0);

        long budgetTicks = (long)(Freq * FrameInterval.TotalSeconds);

        // 第一周期超时 → 累积债务
        pacer.CompleteCycle(1, budgetTicks * 3, Freq, FrameInterval);
        int debtAfterFirst = pacer.FrameDebt;
        Assert.True(debtAfterFirst > 0);

        // 后续周期在预算内 → 债务逐步消减
        for (int i = 0; i < debtAfterFirst + 2; i++)
        {
            pacer.BeginCycle(1.0);
            pacer.CompleteCycle(1, budgetTicks / 2, Freq, FrameInterval);
        }

        Assert.Equal(0, pacer.FrameDebt);
    }

    [Fact]
    public void CompleteCycle_ZeroFramesButDebt_StillReduces()
    {
        var pacer = new TestableFrameBudgetPacer();

        // 先累积债务
        pacer.BeginCycle(1.0);
        long budgetTicks = (long)(Freq * FrameInterval.TotalSeconds);
        pacer.CompleteCycle(1, budgetTicks * 3, Freq, FrameInterval);
        Assert.True(pacer.FrameDebt > 0);

        // 因债务，BeginCycle 返回 0（所有帧被债务抵消）
        int toRun = pacer.BeginCycle(1.0);
        int debtBefore = pacer.FrameDebt;

        // CompleteCycle(0) — 无帧可跑但时间流逝，债务应消减
        pacer.CompleteCycle(toRun, budgetTicks, Freq, FrameInterval);
        Assert.True(pacer.FrameDebt < debtBefore,
            $"债务应消减：{pacer.FrameDebt} < {debtBefore}");
    }

    [Fact]
    public void MaxFrameDebt_IsEnforced()
    {
        var pacer = new TestableFrameBudgetPacer();
        pacer.BeginCycle(1.0);

        long hugeTicks = (long)(Freq * FrameInterval.TotalSeconds * 100);
        pacer.CompleteCycle(1, hugeTicks, Freq, FrameInterval);

        Assert.True(pacer.FrameDebt <= FrameBudgetPacer.MaxFrameDebt,
            $"债务 {pacer.FrameDebt} 应 ≤ {FrameBudgetPacer.MaxFrameDebt}");
    }

    /// <summary>
    /// 暴露 internal <see cref="FrameBudgetPacer"/> 供测试观测。
    /// </summary>
    private sealed class TestableFrameBudgetPacer
    {
        private readonly FrameBudgetPacer _inner = new();

        public int FrameDebt => _inner.FrameDebt;

        public int BeginCycle(double speedMultiplier) => _inner.BeginCycle(speedMultiplier);

        public int CompleteCycle(int framesRun, long elapsedTicks, long timestampFrequency, TimeSpan frameInterval)
            => _inner.CompleteCycle(framesRun, elapsedTicks, timestampFrequency, frameInterval);
    }
}
