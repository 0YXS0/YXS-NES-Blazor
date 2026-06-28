using Microsoft.Extensions.Hosting;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 自动存档后台服务。
/// 以可配置的固定间隔（默认 3 分钟）自动将当前 NES 状态保存到指定的即时存档槽位。
/// </summary>
/// <remarks>
/// <para><b>存档间隔：</b>默认 180 秒（3 分钟），可通过 <see cref="AutoSaveInterval"/> 属性运行时调整。
/// 间隔变更后下一周期生效（触发 <see cref="PeriodicTimer"/> 重建）。</para>
///
/// <para><b>存档槽位：</b>默认使用槽位 9（最后一个槽位），避免与手动存档的常用槽位（0-8）冲突。
/// 可通过 <see cref="AutoSaveSlot"/> 属性变更。</para>
///
/// <para><b>触发条件：</b>ROM 已加载、模拟器未暂停且帧计数相比上次存档有增长时执行自动存档。
/// 跟踪帧计数可避免在模拟器空闲时重复写入相同状态。</para>
///
/// <para><b>生命周期：</b>实现 <see cref="IHostedService"/>（Singleton），
/// 与宿主应用同生命周期。</para>
/// </remarks>
public class AutoSaveService : IHostedService, IDisposable
{
    private readonly ILogger<AutoSaveService> _logger;
    private readonly INESHostService _nesHost;
    private readonly ISaveStateService _saveStateService;
    private readonly SupporterImpl _supporter;

    /// <summary>默认自动存档间隔（秒）</summary>
    public const int DefaultIntervalSeconds = 180;

    /// <summary>最小自动存档间隔（秒），防止过于频繁的磁盘写入</summary>
    public const int MinIntervalSeconds = 30;

    /// <summary>默认自动存档槽位（0-9，最后一个槽位避免与手动存档冲突）</summary>
    public const int DefaultAutoSaveSlot = 9;

    private int _intervalSeconds = DefaultIntervalSeconds;
    private int _autoSaveSlot = DefaultAutoSaveSlot;
    private uint _lastSavedFrameCount;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    /// <summary>
    /// 自动存档间隔（秒）。运行时修改后将在下一周期生效（触发 PeriodicTimer 重建）。
    /// 最小值为 <see cref="MinIntervalSeconds"/> 秒。
    /// </summary>
    public int AutoSaveInterval
    {
        get => _intervalSeconds;
        set => _intervalSeconds = Math.Max(value, MinIntervalSeconds);
    }

    /// <summary>
    /// 自动存档使用的槽位索引（0-9）。
    /// </summary>
    public int AutoSaveSlot
    {
        get => _autoSaveSlot;
        set => _autoSaveSlot = Math.Clamp(value, 0, 9);
    }

    public AutoSaveService(
        ILogger<AutoSaveService> logger,
        INESHostService nesHost,
        ISaveStateService saveStateService,
        SupporterImpl supporter)
    {
        _logger = logger;
        _nesHost = nesHost;
        _saveStateService = saveStateService;
        _supporter = supporter;
    }

    // === IHostedService ===

    /// <summary>
    /// 启动自动存档后台任务。
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "AutoSaveService 启动，间隔 {Interval}s，目标槽位 Slot#{Slot}",
            _intervalSeconds, _autoSaveSlot);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAutoSaveLoop(_cts.Token), cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止自动存档循环。
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("AutoSaveService 正在停止...");

        _cts?.Cancel();

        if (_loopTask != null)
        {
            try
            {
                await _loopTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 预期行为：任务因取消而中止
            }
        }

        _logger.LogInformation("AutoSaveService 已停止");
    }

    // === 自动存档循环 ===

    /// <summary>
    /// 自动存档主循环。外层检测 <see cref="AutoSaveInterval"/> 变更并重建 <see cref="PeriodicTimer"/>，
    /// 内层按固定间隔执行自动存档。
    /// </summary>
    private async Task RunAutoSaveLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var currentInterval = TimeSpan.FromSeconds(_intervalSeconds);

            using var timer = new PeriodicTimer(currentInterval);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测间隔变更，重建 PeriodicTimer
                    var newInterval = TimeSpan.FromSeconds(_intervalSeconds);
                    if (Math.Abs(currentInterval.TotalSeconds - newInterval.TotalSeconds) > 0.5)
                    {
                        _logger.LogDebug(
                            "自动存档间隔变更：{Old}s → {New}s",
                            currentInterval.TotalSeconds, newInterval.TotalSeconds);
                        break;
                    }

                    PerformAutoSave();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// 执行一次自动存档。检查运行条件后调用 <see cref="ISaveStateService.SaveToSlot"/>。
    /// </summary>
    private void PerformAutoSave()
    {
        // ROM 未加载或已暂停时跳过
        if (!_nesHost.IsRomLoaded || _nesHost.IsPaused)
            return;

        // 帧计数无变化时跳过（模拟器空闲，无需重复写入）
        var currentFrame = _nesHost.FrameCount;
        if (currentFrame <= _lastSavedFrameCount)
            return;

        try
        {
            // 获取当前 ROM ID
            var romId = _supporter.CurrentRomId;
            if (string.IsNullOrEmpty(romId))
            {
                _logger.LogDebug("跳过自动存档：无法获取 ROM ID");
                return;
            }

            // 获取当前状态的序列化快照
            var stateData = _nesHost.GetSaveState();
            if (stateData == null || stateData.Length == 0)
            {
                _logger.LogWarning("跳过自动存档：状态数据为空");
                return;
            }

            // 写入自动存档槽位
            _saveStateService.SaveToSlot(romId, _autoSaveSlot, stateData);
            _lastSavedFrameCount = currentFrame;

            _logger.LogDebug(
                "自动存档完成 Slot#{Slot}：RomId={RomId}，Frame={Frame}，Size={Size}KB",
                _autoSaveSlot, romId, currentFrame, stateData.Length / 1024);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "自动存档失败");
        }
    }

    // === IDisposable ===

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
