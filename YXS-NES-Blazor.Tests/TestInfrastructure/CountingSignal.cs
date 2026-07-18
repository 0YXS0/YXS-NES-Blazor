namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 计数信号：Fake 服务在可观察副作用处 <see cref="Pulse"/>，
/// 测试通过 <see cref="WaitUntilAsync"/> 等待计数达到阈值——
/// 以事件驱动替代 Sleep，把"某事已/未发生"转化为顺序化的确定断言。
/// </summary>
internal sealed class CountingSignal
{
    private readonly object _gate = new();
    private long _count;
    private readonly List<(long Threshold, TaskCompletionSource Tcs)> _waiters = [];

    /// <summary>当前累计计数</summary>
    public long Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>递增计数并唤醒达到阈值的等待者</summary>
    public void Pulse()
    {
        lock (_gate)
        {
            _count++;
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_count >= _waiters[i].Threshold)
                {
                    _waiters[i].Tcs.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>
    /// 等待累计计数达到 <paramref name="threshold"/>。超时仅作为死锁失败上限。
    /// </summary>
    public Task WaitUntilAsync(long threshold, TimeSpan timeout)
    {
        TaskCompletionSource tcs;
        lock (_gate)
        {
            if (_count >= threshold)
                return Task.CompletedTask;
            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((threshold, tcs));
        }
        return tcs.Task.WaitAsync(timeout);
    }
}

/// <summary>并发/异步测试的统一失败上限（不是等待调度的手段）</summary>
internal static class TestTimeouts
{
    /// <summary>死锁/挂起判定上限</summary>
    public static readonly TimeSpan Hang = TimeSpan.FromSeconds(10);
}
