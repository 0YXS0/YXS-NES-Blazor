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
/// <para><b>倍速与帧预算：</b>分数帧累加与帧债务计算提取在 <see cref="FrameBudgetPacer"/>，
/// 1x 正常 → 1 次/周期（60fps），2x → 2 次/周期（120fps），0.5x → 隔周期 1 次（30fps）；
/// 超预算累积"帧债务"，后续周期减少 Tick 次数以补偿，上限 10 帧。模拟器暂停或 ROM 未加载时跳过。</para>
///
/// <para><b>时间源：</b>定时与耗时测量统一走 <see cref="TimeProvider"/>（默认 System），测试可注入可控时钟。</para>
///
/// <para><b>生命周期：</b>Scoped，由 Emulator 页面组件管理 Start/StopAsync。</para>
/// </remarks>
public class FrameTimerService : IDisposable
{
    private readonly ILogger<FrameTimerService> _logger;
    private readonly Serilog.ILogger _log;
    private readonly INESHostService _nesHost;
    private readonly TimeProvider _timeProvider;

    /// <summary>NTSC 帧间隔：1000/60 ≈ 16.667ms</summary>
    public static readonly TimeSpan NtscFrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    /// <summary>PAL 帧间隔：1000/50 = 20ms</summary>
    public static readonly TimeSpan PalFrameInterval = TimeSpan.FromMilliseconds(20.0);

    /// <summary>当前帧间隔。运行时修改后将在下一周期生效（触发 PeriodicTimer 重建）。默认 NTSC。</summary>
    public TimeSpan FrameInterval { get; set; } = NtscFrameInterval;

    /// <summary>帧节拍计算器（倍速分数帧 + 帧债务）</summary>
    private readonly FrameBudgetPacer _pacer = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _disposed;
    private bool _started;

    public FrameTimerService(ILogger<FrameTimerService> logger, INESHostService nesHost,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _log = Serilog.Log.Logger
            .ForContext("SourceContext", typeof(FrameTimerService).FullName!)
            .ForContext("LogCategory", "Single")
            .ForContext("InstanceTag", nesHost.InstanceTag);
        _nesHost = nesHost;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 启动帧循环后台任务。
    /// </summary>
    public void Start()
    {

        if (_started)
        {
            _log.Information("FrameTimerService 已启动（SSR 预渲染/交互式渲染双重初始化），忽略重复调用");
            return;
        }
        _started = true;

        _log.Information(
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
        _log.Information("FrameTimerService 正在停止...");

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

        _log.Information("FrameTimerService 已停止");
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

            using var timer = new PeriodicTimer(currentInterval, _timeProvider);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测帧间隔变更（NTSC ↔ PAL），重建 PeriodicTimer
                    if (currentInterval != FrameInterval)
                    {
                        _log.Debug(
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
    /// 由 <see cref="FrameBudgetPacer"/> 根据倍速和帧预算决定本周期调用 Tick 的次数。
    /// </summary>
    private void ExecuteFrameTick()
    {
        // ROM 未加载或暂停时跳过
        if (!_nesHost.IsRomLoaded || _nesHost.IsPaused)
            return;

        // 计算本周期应执行的帧数（倍速 + 分数帧累加 - 帧债务）
        int framesToRun = _pacer.BeginCycle(_nesHost.SpeedMultiplier);

        // 测量执行耗时
        long start = _timeProvider.GetTimestamp();

        for (int i = 0; i < framesToRun; i++)
        {
            _nesHost.Tick();
        }

        long elapsed = _timeProvider.GetTimestamp() - start;

        // 帧预算补偿计算
        int behind = _pacer.CompleteCycle(framesToRun, elapsed, _timeProvider.TimestampFrequency, FrameInterval);
        if (behind > 0)
        {
            _log.Warning(
                "帧预算超时：落后 {Behind} 帧，累计债务 {Debt}/{Max}",
                behind, _pacer.FrameDebt, FrameBudgetPacer.MaxFrameDebt);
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
