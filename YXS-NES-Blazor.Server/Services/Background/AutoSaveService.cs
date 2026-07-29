using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 自动存档服务（每电路独立实例）。
/// </summary>
public class AutoSaveService : IDisposable
{
    private readonly ILogger<AutoSaveService> _logger;
    private readonly Serilog.ILogger _log;
    private readonly INESHostService _nesHost;
    private readonly ISaveStateService _saveStateService;
    private readonly UserService _userService;
    private readonly TimeProvider _timeProvider;

    /// <summary>默认自动存档间隔（秒）</summary>
    public const int DefaultIntervalSeconds = 180;

    /// <summary>最小自动存档间隔（秒），防止过于频繁的磁盘写入</summary>
    public const int MinIntervalSeconds = 30;

    /// <summary>默认自动存档槽位（0-9，最后一个槽位避免与手动存档冲突）</summary>
    public const int DefaultAutoSaveSlot = 9;

    private int _intervalSeconds = DefaultIntervalSeconds;
    private int _autoSaveSlot = DefaultAutoSaveSlot;
    private uint _lastSavedFrameCount;
    private string? _lastRomId;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private volatile bool _started;
    private bool _disposed;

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
        UserService userService,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _log = Serilog.Log.Logger
            .ForContext("SourceContext", typeof(AutoSaveService).FullName!)
            .ForContext("LogCategory", "Single")
            .ForContext("InstanceTag", nesHost.InstanceTag);
        _nesHost = nesHost;
        _saveStateService = saveStateService;
        _userService = userService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 启动自动存档后台任务。不可重复调用（SSR 预渲染 + 交互式渲染各触发一次，由 _started 守卫忽略第二次）。
    /// </summary>
    public void Start()
    {

        if (_started)
        {
            _log.Information("AutoSaveService 已启动（预渲染/交互式渲染双重初始化），忽略重复调用");
            return;
        }
        _started = true;

        _log.Information(
            "AutoSaveService 启动，间隔 {Interval}s，目标槽位 Slot#{Slot}",
            _intervalSeconds, _autoSaveSlot);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAutoSaveLoop(_cts.Token));
    }

    /// <summary>
    /// 停止自动存档循环。
    /// </summary>
    public async Task StopAsync()
    {

        if (_disposed) return;
        _log.Information("AutoSaveService 正在停止...");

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

        _log.Information("AutoSaveService 已停止");
        _started = false;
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

            using var timer = new PeriodicTimer(currentInterval, _timeProvider);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测间隔变更，重建 PeriodicTimer
                    var newInterval = TimeSpan.FromSeconds(_intervalSeconds);
                    if (Math.Abs(currentInterval.TotalSeconds - newInterval.TotalSeconds) > 0.5)
                    {
                        _log.Debug(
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

        // ROM 切换自检测：发现切换时重置帧计数基准
        var currentRomId = _nesHost.CurrentRomId;
        if (currentRomId != _lastRomId)
        {
            _lastSavedFrameCount = 0;
            _lastRomId = currentRomId;
        }

        // 帧计数无变化时跳过（模拟器空闲，无需重复写入）
        var currentFrame = _nesHost.FrameCount;
        if (currentFrame <= _lastSavedFrameCount)
            return;

        try
        {
            // 获取当前 ROM ID（Scoped，线程安全）
            var romId = _nesHost.CurrentRomId;
            if (string.IsNullOrEmpty(romId))
            {
                _log.Debug("跳过自动存档：无法获取 ROM ID");
                return;
            }

            // 获取当前状态的序列化快照
            var stateData = _nesHost.GetSaveState();
            if (stateData == null || stateData.Length == 0)
            {
                _log.Warning("跳过自动存档：状态数据为空");
                return;
            }

            // 写入自动存档槽位（带用户名隔离）
            var userName = _userService.CurrentUserName;
            _saveStateService.SaveToSlot(userName, romId, _autoSaveSlot, stateData, frameCount: currentFrame);
            _lastSavedFrameCount = currentFrame;

            _log.Debug(
                "自动存档完成 Slot#{Slot}：RomId={RomId}，Frame={Frame}，Size={Size}KB",
                _autoSaveSlot, romId, currentFrame, stateData.Length / 1024);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "自动存档失败");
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
