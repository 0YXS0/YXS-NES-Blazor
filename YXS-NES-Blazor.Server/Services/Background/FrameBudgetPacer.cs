namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 帧节拍纯状态计算器——从 <see cref="FrameTimerService"/> 提取的倍速分数帧累加与帧预算债务逻辑。
/// 不含定时器/线程，供帧循环每周期调用，也便于确定性单元测试。
/// </summary>
internal sealed class FrameBudgetPacer
{
    /// <summary>帧债务上限（超时补偿最多欠 10 帧，防止死亡螺旋）</summary>
    internal const int MaxFrameDebt = 10;

    /// <summary>分数帧累加器，用于精确实现低于 1.0x 的倍速（如 0.5x→隔周期）</summary>
    private double _fractionalFrames;

    /// <summary>当前累计帧债务（上周期执行超时的补偿量）</summary>
    internal int FrameDebt { get; private set; }

    /// <summary>
    /// 计算本周期应执行的帧数（倍速 + 分数帧累加，再扣除帧债务）。
    /// 例：0.5x → 每周期累加 0.5 帧，隔周期触发 1 次；1.0x → 每周期 1 次；2.0x → 每周期 2 次。
    /// </summary>
    internal int BeginCycle(double speedMultiplier)
    {
        double target = speedMultiplier + _fractionalFrames;
        int framesToRun = (int)target;
        _fractionalFrames = target - framesToRun;

        framesToRun -= FrameDebt;
        return framesToRun < 0 ? 0 : framesToRun;
    }

    /// <summary>
    /// 报告本周期执行结果，更新帧债务。
    /// 超出预算 → 累积债务（上限 <see cref="MaxFrameDebt"/>）；
    /// 在预算内或本周期无帧可跑但时间流逝 → 逐步消减债务（避免低倍速下债务永不消减）。
    /// </summary>
    /// <param name="framesRun">本周期实际执行的帧数</param>
    /// <param name="elapsedTicks">本周期执行耗时（时间戳 tick）</param>
    /// <param name="timestampFrequency">时间戳频率（tick/秒）</param>
    /// <param name="frameInterval">单帧预算间隔</param>
    /// <returns>本周期新增的落后帧数（0 表示按预算完成）</returns>
    internal int CompleteCycle(int framesRun, long elapsedTicks, long timestampFrequency, TimeSpan frameInterval)
    {
        if (framesRun > 0)
        {
            // 预算（ticks）= 帧间隔（ticks）× 本周期帧数
            long budgetTicks = (long)(timestampFrequency * frameInterval.TotalSeconds * framesRun);

            if (elapsedTicks > budgetTicks)
            {
                // 超出预算 → 累积帧债务
                int behind = (int)((elapsedTicks - budgetTicks) / (timestampFrequency * frameInterval.TotalSeconds));
                FrameDebt = Math.Min(FrameDebt + behind + 1, MaxFrameDebt);
                return behind + 1;
            }

            if (FrameDebt > 0)
            {
                // 在预算内 → 逐步消减债务
                FrameDebt--;
            }
        }
        else if (FrameDebt > 0)
        {
            // 本周期因债务跳过了所有帧，但时间仍然流逝 → 逐步消减债务
            // 避免低倍速（0.5x）下债务永不消减导致死锁
            FrameDebt--;
        }

        return 0;
    }
}
