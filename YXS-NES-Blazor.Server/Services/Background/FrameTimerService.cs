using System.Diagnostics;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 帧循环定时器服务。
/// 使用 <see cref="PeriodicTimer"/> 驱动 NES 帧模拟循环，
/// 支持倍速模拟（SpeedMultiplier）和基础帧预算补偿（跳帧）。
/// </summary>
/// <remarks>
/// <para><b>定时器间隔：</b>默认 NTSC ~16.67ms（60fps），PAL 20ms（50fps）。
/// <see cref="FrameInterval"/> 属性可在运行时切换，触发 <see cref="PeriodicTimer"/> 重建。</para>
///
/// <para><b>倍速逻辑：</b>通过分数帧累加器精确计算每周期 Tick 次数。
/// 1x 正常 → 1 次/周期（60fps），2x → 2 次/周期（120fps），0.5x → 隔周期 1 次（30fps）。</para>
///
/// <para><b>帧预算补偿：</b>跟踪每次 Tick 执行耗时。若某周期耗时超过预算，
/// 累积"帧债务"，后续周期减少 Tick 次数以补偿，上限 10 帧。模拟器暂停或 ROM 未加载时跳过。</para>
///
/// <para><b>生命周期：</b>实现 <see cref="IHostedService"/>（Singleton），
/// 随 ASP.NET Core 宿主启动/停止。</para>
/// </remarks>
public class FrameTimerService : IDisposable
{
    private readonly ILogger<FrameTimerService> _logger;
    private readonly INESHostService _nesHost;

    /// <summary>NTSC 帧间隔：1000/60 ≈ 16.667ms</summary>
    public static readonly TimeSpan NtscFrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    /// <summary>PAL 帧间隔：1000/50 = 20ms</summary>
    public static readonly TimeSpan PalFrameInterval = TimeSpan.FromMilliseconds(20.0);

    /// <summary>当前帧间隔。运行时修改后将在下一周期生效（触发 PeriodicTimer 重建）。默认 NTSC。</summary>
    public TimeSpan FrameInterval { get; set; } = NtscFrameInterval;

    // 帧预算追踪
    private int _frameDebt;
    private const int MaxFrameDebt = 10;

    /// <summary>分数帧累加器，用于精确实现低于 1.0x 的倍速（如 0.5x→隔周期）</summary>
    private double _fractionalFrames;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _disposed;
    private bool _started;

    public FrameTimerService(ILogger<FrameTimerService> logger, INESHostService nesHost)
    {
        _logger = logger;
        _nesHost = nesHost;
    }

    /// <summary>
    /// 启动帧循环后台任务。
    /// </summary>
    public void Start()
    {
        if (_started)
        {
            _logger.LogInformation("FrameTimerService 已启动（SSR 预渲染/交互式渲染双重初始化），忽略重复调用");
            return;
        }
        _started = true;

        _logger.LogInformation(
            "FrameTimerService 启动，帧间隔 {Interval:F2}ms（~{Fps:F0}fps）",
            FrameInterval.TotalMilliseconds,
            1000.0 / FrameInterval.TotalMilliseconds);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunFrameLoop(_cts.Token));
    }

    /// <summary>
    /// 停止帧循环。
    /// </summary>
    public async Task StopAsync()
    {
        if (_disposed) return;
        _logger.LogInformation("FrameTimerService 正在停止...");

        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }

        if (_loopTask != null)
        {
            try
            {
                await _loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 预期行为：任务因取消而中止
            }
        }

        _logger.LogInformation("FrameTimerService 已停止");
        _started = false;
    }

    // === 帧循环 ===

    /// <summary>
    /// 帧循环主循环。外层循环检测 <see cref="FrameInterval"/> 变更并重建 <see cref="PeriodicTimer"/>，
    /// 内层循环按固定间隔执行帧模拟。
    /// </summary>
    private async Task RunFrameLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var currentInterval = FrameInterval;

            using var timer = new PeriodicTimer(currentInterval);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测帧间隔变更（NTSC ↔ PAL），重建 PeriodicTimer
                    if (currentInterval != FrameInterval)
                    {
                        _logger.LogDebug(
                            "帧间隔变更：{Old:F2}ms → {New:F2}ms",
                            currentInterval.TotalMilliseconds,
                            FrameInterval.TotalMilliseconds);
                        break;
                    }

                    ExecuteFrameTick();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// 执行单次定时周期的帧模拟。
    /// 根据倍速和帧预算决定本周期调用 Tick 的次数。
    /// </summary>
    private void ExecuteFrameTick()
    {
        // ROM 未加载或暂停时跳过
        if (!_nesHost.IsRomLoaded || _nesHost.IsPaused)
            return;

        // 计算本周期应执行的帧数（倍速 + 分数帧累加）
        // 例：0.5x → 每周期累加 0.5 帧，隔周期触发 1 次 Tick（~30fps）
        // 例：1.0x → 每周期 1 次 Tick（~60fps）
        // 例：2.0x → 每周期 2 次 Tick（~120fps）
        double target = _nesHost.SpeedMultiplier + _fractionalFrames;
        int framesToRun = (int)target;
        _fractionalFrames = target - framesToRun;

        // 应用帧债务（上一周期执行超时的补偿）
        framesToRun -= _frameDebt;
        if (framesToRun < 0)
            framesToRun = 0;

        // 测量执行耗时
        long start = Stopwatch.GetTimestamp();

        for (int i = 0; i < framesToRun; i++)
        {
            _nesHost.Tick();
        }

        long elapsed = Stopwatch.GetTimestamp() - start;

        // 帧预算补偿计算
        if (framesToRun > 0)
        {
            // 预算（ticks）= 帧间隔（ticks）× 本周期帧数
            long budgetTicks = (long)(Stopwatch.Frequency * FrameInterval.TotalSeconds * framesToRun);

            if (elapsed > budgetTicks)
            {
                // 超出预算 → 累积帧债务
                int behind = (int)((elapsed - budgetTicks) / (Stopwatch.Frequency * FrameInterval.TotalSeconds));
                _frameDebt = Math.Min(_frameDebt + behind + 1, MaxFrameDebt);
                _logger.LogWarning(
                    "帧预算超时：落后 {Behind} 帧，累计债务 {Debt}/{Max}",
                    behind + 1, _frameDebt, MaxFrameDebt);
            }
            else if (_frameDebt > 0)
            {
                // 在预算内 → 逐步消减债务
                _frameDebt--;
            }
        }
        else if (_frameDebt > 0)
        {
            // 本周期因债务跳过了所有帧，但时间仍然流逝 → 逐步消减债务
            // 避免低倍速（0.5x）下债务永不消减导致死锁
            _frameDebt--;
        }
    }

    // === IDisposable ===

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
