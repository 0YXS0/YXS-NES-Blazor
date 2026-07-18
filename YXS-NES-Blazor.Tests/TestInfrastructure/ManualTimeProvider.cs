namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 手写可控 <see cref="TimeProvider"/>（不引入第三方时间包）。
/// <see cref="Advance"/> 显式推进虚拟时钟并同步触发到期定时器回调，
/// 供 PeriodicTimer 驱动的后台循环做确定性测试；GetTimestamp 与墙钟同源。
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private long _utcTicks = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
    private readonly List<ManualTimer> _timers = [];
    private readonly List<TimeSpan> _createdPeriods = [];
    private readonly List<(int Threshold, TaskCompletionSource Tcs)> _timerCountWaiters = [];

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return new DateTimeOffset(_utcTicks, TimeSpan.Zero);
    }

    public override long GetTimestamp()
    {
        lock (_gate) return _utcTicks;
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <summary>历史上创建过的所有定时器 period 快照（含已释放的），用于断言循环重建行为</summary>
    public TimeSpan[] CreatedTimerPeriods
    {
        get { lock (_gate) return _createdPeriods.ToArray(); }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            timer.ScheduleLocked(_utcTicks, dueTime, period);
            _timers.Add(timer);
            _createdPeriods.Add(period);

            for (int i = _timerCountWaiters.Count - 1; i >= 0; i--)
            {
                if (_createdPeriods.Count >= _timerCountWaiters[i].Threshold)
                {
                    _timerCountWaiters[i].Tcs.TrySetResult();
                    _timerCountWaiters.RemoveAt(i);
                }
            }
        }
        return timer;
    }

    /// <summary>
    /// 等待累计创建的定时器数量达到 <paramref name="count"/>。
    /// 用于同步"后台循环已进入 PeriodicTimer 等待"这一事实；超时仅作为死锁失败上限。
    /// </summary>
    public Task WaitForTimerCountAsync(int count, TimeSpan timeout)
    {
        TaskCompletionSource tcs;
        lock (_gate)
        {
            if (_createdPeriods.Count >= count)
                return Task.CompletedTask;
            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _timerCountWaiters.Add((count, tcs));
        }
        return tcs.Task.WaitAsync(timeout);
    }

    /// <summary>
    /// 推进虚拟时钟 <paramref name="delta"/>，按到期顺序同步触发所有落入区间的定时器回调
    /// （周期定时器在区间内可触发多次）。回调在调用线程、锁外执行。
    /// </summary>
    public void Advance(TimeSpan delta)
    {
        long target;
        lock (_gate) target = _utcTicks + delta.Ticks;

        while (true)
        {
            ManualTimer? due = null;
            lock (_gate)
            {
                foreach (var t in _timers)
                {
                    if (t.DueTicks <= target && (due == null || t.DueTicks < due.DueTicks))
                        due = t;
                }

                if (due == null)
                {
                    _utcTicks = target;
                    return;
                }

                _utcTicks = due.DueTicks;
                due.AdvanceScheduleLocked();
            }

            due.InvokeCallback(); // 锁外执行，允许回调重入 TimeProvider
        }
    }

    private void Remove(ManualTimer timer)
    {
        lock (_gate) _timers.Remove(timer);
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        /// <summary>下次触发的绝对虚拟时间（UtcTicks）；long.MaxValue = 停用</summary>
        internal long DueTicks = long.MaxValue;
        private long _periodTicks;

        internal ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        internal void ScheduleLocked(long nowTicks, TimeSpan dueTime, TimeSpan period)
        {
            DueTicks = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : nowTicks + dueTime.Ticks;
            _periodTicks = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero ? 0 : period.Ticks;
        }

        internal void AdvanceScheduleLocked()
        {
            DueTicks = _periodTicks > 0 ? DueTicks + _periodTicks : long.MaxValue;
        }

        internal void InvokeCallback() => _callback(_state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                ScheduleLocked(_owner._utcTicks, dueTime, period);
            }
            return true;
        }

        public void Dispose() => _owner.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
