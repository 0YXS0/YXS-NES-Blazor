using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Logging;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.RomStorage;

namespace YXS_NES_Blazor.Server.Services.NES;

/// <summary>
/// NES 模拟器主机服务。
/// <see cref="NESRunner"/> 的 Scoped 薄包装——负责输入聚合、CurrentRomId 管理及状态标志跟踪。
/// 核心 NES 操作（构造/Tick/帧转换/存档/Reset）委托给 NESRunner。
/// </summary>
/// <remarks>
/// <para><b>线程安全：</b>NESRunner 内部使用 SemaphoreSlim 保护所有 NES 操作。
/// Tick() 由 <see cref="FrameTimerService"/> 以固定频率调用（单线程），
/// GetSaveState/LoadSaveState 由 SignalR Hub 线程调用，其他控制方法可由任意线程调用。</para>
///
/// <para><b>状态机：</b>Idle → Loaded → Running ⇄ Paused。</para>
/// </remarks>
public class NESHostService : INESHostService, IDisposable
{
    private readonly ILogger<NESHostService> _logger;
    private readonly IRomStorageService _romStorage;
    private readonly IInputPollingService _inputPolling;
    private readonly IConfigurationService _configService;
    private readonly UserService _userService;
    private readonly NESRunner _runner;

    // === 状态标志 ===
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    // double 在 x64 上通常原子对齐，但 C# 规范不保证。
    // 此处最坏情况为读到撕裂的中间值（仅影响倍速显示），风险可接受。
    private double _speedMultiplier = 1.0;

    // === 直接控制器状态（与 InputPollingService 聚合的 OR 合并） ===
    private ControllerState _directState;
    /// <summary>保护 <see cref="_directState"/> 跨线程读写的轻量锁</summary>
    private readonly object _stateLock = new();

    /// <summary>单机实例计数器（用于日志 InstanceTag）</summary>
    private static int s_instanceCounter;

    /// <summary>单机实例标识（用于日志 InstanceTag）</summary>
    private readonly string _instanceTag;

    /// <inheritdoc />
    public string InstanceTag => _instanceTag;

    /// <summary>预附加 LogCategory+InstanceTag 的 Logger（ForContext 不依赖 AsyncLocal）</summary>
    private readonly Serilog.ILogger _log;

    public NESHostService(
        ILogger<NESHostService> logger,
        ILogger<NESRunner> nesRunnerLogger,
        IRomStorageService romStorage,
        ISupporterImpl supporter,
        IInputPollingService inputPolling,
        IConfigurationService configService,
        UserService userService)
    {
        _logger = logger;
        _romStorage = romStorage;
        _inputPolling = inputPolling;
        _configService = configService;
        _userService = userService;
        _runner = new NESRunner(nesRunnerLogger, supporter, _romStorage, _instanceTag);
        _runner.SetUserName(userService.CurrentUserName);
        var num = Interlocked.Increment(ref s_instanceCounter);
        _instanceTag = $"Single {num:D4}";
        _log = Serilog.Log.Logger
            .ForContext("SourceContext", typeof(NESHostService).FullName!)
            .ForContext("LogCategory", "Single")
            .ForContext("InstanceTag", _instanceTag);
        _log.Information("NESHostService 已创建：{InstanceTag}", _instanceTag);
    }

    // === 状态查询 ===

    /// <inheritdoc />
    public bool IsRunning => _isRunning;

    /// <inheritdoc />
    public bool IsRomLoaded => _runner.IsRomLoaded;

    /// <inheritdoc />
    public bool IsPaused => _isPaused;

    /// <inheritdoc />
    public uint FrameCount => _runner.FrameCount;

    /// <inheritdoc />
    public RomHeaderInfo? CurrentRomInfo => _runner.CurrentRomInfo;

    /// <inheritdoc />
    public double SpeedMultiplier => _speedMultiplier;

    /// <summary>
    /// 获取 Web 音频数据缓冲区引用，供 <see cref="AudioLoopService"/> 消费音频采样。
    /// </summary>
    public WebSoundDataBuffer SoundBuffer => _runner.SoundBuffer;

    /// <inheritdoc />
    /// <remarks>由 NESRunner 实例状态提供——不依赖 Singleton SupporterImpl，双 Scope 并行不串扰。</remarks>
    /// <inheritdoc />
    public bool FourPlayer => _runner.FourPlayer;

    /// <inheritdoc />
    /// <remarks>由 NESRunner 实例状态提供——不依赖 Singleton SupporterImpl，双 Scope 并行不串扰。</remarks>
    public string? CurrentRomId => _runner.CurrentRomId;

    // === 事件 ===

    /// <inheritdoc />
    public event Action<byte[]>? OnFrameReady
    {
        add => _runner.OnFrameReady += value;
        remove => _runner.OnFrameReady -= value;
    }

    // === 生命周期 ===

    /// <summary>
    /// 加载 ROM 文件并创建 NES 模拟器实例。
    /// romId 传递给 NESRunner.CreateAsync，由其在全局构造锁内完成 SupporterImpl 桥接，
    /// 使 NES 构造回调可通过 <c>Supporter.S.OpenRom()</c> 找到 ROM 数据。
    /// </summary>
    /// <param name="romId">ROM 存储系统中的唯一标识符</param>
    /// <returns>加载成功返回 true，ROM 不存在或格式错误返回 false</returns>
    public async Task<bool> LoadRomAsync(string romId)
    {

        _log.Information("正在加载 ROM：{RomId}", romId);
        var romBytes = _romStorage.GetRomBytes(romId);
        if (romBytes == null || romBytes.Length == 0)
        {
            _log.Error("ROM 未找到或为空：{RomId}", romId);
            return false;
        }

        if (_runner.IsRomLoaded)
            UnloadRom();

        try
        {
            // ★ 更新 NESRunner 的用户名（用户可能在同 Circuit 内切换）
            _runner.SetUserName(_userService.CurrentUserName);

            var romInfo = _romStorage.ParseRomHeader(romId);

            // 根据 PortProfileAssignment 不同按键方案数量自动判定 fourPlayer
            var cfg = _configService.GetConfig();
            var assignment = cfg.webKeyMap.PortProfileAssignment;
            var distinctProfiles = new HashSet<int>();
            for (int i = 0; i < 4 && i < assignment.Length; i++)
                distinctProfiles.Add(assignment[i]);
            // 3+ 不同方案 = 3P/4P → 启用四人模式（需要四手柄适配器）
            var fourPlayer = distinctProfiles.Count >= 3;
            _log.Debug("不同按键方案数={DistinctCount}，fourPlayer={FourPlayer}", distinctProfiles.Count, fourPlayer);

            var (success, error) = await _runner.CreateAsync(romBytes, fourPlayer, romInfo, romId);
            if (!success)
            {
                _log.Error("NESRunner 创建失败：{Error}", error);
                return false;
            }

            _isRunning = true;
            _isPaused = false;

            _log.Information(
                "ROM 加载成功：{RomId}，Mapper #{Mapper}，PRG={PrgSize}KB，CHR={ChrSize}KB",
                romId, romInfo?.MapperNo, romInfo?.PrgRomSize, romInfo?.ChrRomSize);

            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "NES 实例构造失败：{RomId}", romId);
            return false;
        }
    }

    /// <summary>
    /// 卸载当前 ROM 并释放 NESRunner 引擎。
    /// </summary>
    public void UnloadRom()
    {

        var hadRom = _runner.IsRomLoaded;

        _isRunning = false;
        _isPaused = false;
        _directState = default;

        _runner.DisposeNesOnly();  // 仅释放 NES 核心（内部清空 CurrentRomId），保留 Runner 供后续 CreateAsync 复用

        if (hadRom)
            _log.Information("ROM 已卸载");
    }

    /// <summary>
    /// 暂停帧模拟。暂停期间 Tick() 不执行任何操作。
    /// </summary>
    public void Pause()
    {

        _isPaused = true;
        _isRunning = false;
        _log.Information("NES 已暂停");
    }

    /// <summary>
    /// 恢复帧模拟。
    /// </summary>
    public void Resume()
    {

        if (!_runner.IsRomLoaded)
        {
            _log.Warning("无法恢复运行：未加载 ROM");
            return;
        }

        _isPaused = false;
        _isRunning = true;
        _log.Information("NES 已恢复运行");
    }

    /// <summary>
    /// 硬件复位（完全重新初始化）。
    /// </summary>
    public void Reset()
    {

        _runner.Reset();
        _isRunning = true;
        _isPaused = false;
        _log.Information("NES 硬件复位完成");
    }

    /// <summary>
    /// 软件复位（仅复位 CPU/APU/PAD，保留内存数据）。
    /// </summary>
    public void SoftReset()
    {

        _runner.SoftReset();
        _log.Information("NES 软件复位完成");
    }

    // === 帧模拟 ===

    /// <summary>
    /// 帧模拟执行入口。由 <see cref="FrameTimerService"/> 以固定频率（~16.67ms NTSC / 20ms PAL）调用。
    /// 聚合 InputPollingService 的 SignalR 输入与直接设置的控制器状态后，委托给 NESRunner.Tick。
    /// </summary>
    public void Tick()
    {
        try
        {
            if (!_runner.IsRomLoaded || _isPaused)
                return;

            // 线程安全地读取直接控制器状态
            ControllerState directState;
            lock (_stateLock) { directState = _directState; }

            // 聚合输入：InputPollingService 的 SignalR 连接输入 OR 直接设置的控制器状态
            var aggregated = _inputPolling.GetAggregatedState();
            aggregated.raw0 |= directState.raw0;
            aggregated.raw1 |= directState.raw1;
            aggregated.raw2 |= directState.raw2;
            aggregated.raw3 |= directState.raw3;
            aggregated.valid |= directState.valid;

            // 委托给 NESRunner 执行一帧模拟
            _runner.Tick(aggregated);
        }
        catch (Exception ex)
        {
            // 捕获所有异常防止帧循环任务静默终止
            _log.Error(ex, "Tick 异常：帧模拟失败");
        }
    }

    // === 帧数据 ===

    /// <summary>
    /// 获取当前帧的 RGBA 像素数据快照副本。
    /// </summary>
    /// <returns>256×224 RGBA 字节数组的副本，未加载 ROM 时返回 null</returns>
    public byte[]? GetCurrentFramePixels()
        => _runner.GetFramePixels();

    // === 控制 ===

    /// <summary>
    /// 直接设置控制器状态（不通过 InputPollingService 的连接聚合）。
    /// 在 Tick() 中与 SignalR 连接输入 OR 合并后注入 PAD。
    /// </summary>
    /// <param name="state">4 玩家的按钮标志（raw0-raw3）</param>
    public void SetControllerState(ControllerState state)
    {
        lock (_stateLock) { _directState = state; }
    }

    /// <summary>
    /// 设置模拟速度倍率。1.0 = 正常速度, 2.0 = 2x, 0.5 = 半速。
    /// <see cref="FrameTimerService"/> 每周期以此倍率决定调用 Tick 的次数。
    /// </summary>
    /// <param name="multiplier">速度倍率，范围 0.25-4.0</param>
    public void SetSpeedMultiplier(double multiplier)
    {

        _speedMultiplier = Math.Clamp(multiplier, 0.25, 4.0);
        _log.Debug("速度倍率设为 {Multiplier}x", _speedMultiplier);
    }

    /// <summary>
    /// 设置 PPU 渲染方式。
    /// </summary>
    public void SetRenderMethod(EnumRenderMethod method)
    {
        _runner.SetRenderMethod(method);

        _log.Debug("渲染方式设为 {Method}", method);
    }

    /// <summary>
    /// 切换 NTSC / PAL 制式。
    /// </summary>
    public void SetVideoMode(bool pal)
    {

        _runner.SetVideoMode(pal);
        _log.Information("制式切换为 {Mode}", pal ? "PAL" : "NTSC");
    }

    // === 存档 ===

    /// <summary>
    /// 获取当前 NES 实例的完整状态快照。
    /// </summary>
    /// <returns>状态序列化后的字节数组，NES 未加载时返回 null</returns>
    public byte[]? GetSaveState()
        => _runner.GetState();

    /// <summary>
    /// 从状态快照恢复 NES 实例。
    /// </summary>
    /// <param name="stateData"><see cref="GetSaveState"/> 保存的状态数据</param>
    public void LoadSaveState(byte[] stateData)
    {

        _runner.LoadState(stateData);
        _log.Information("存档已加载（{Bytes} 字节）", stateData.Length);
    }

    /// <summary>
    /// 同步 NESRunner 的用户名到当前 UserService。用户切换后调用，确保 SRAM 保存到正确目录。
    /// </summary>
    public void UpdateUserContext()
    {

        _runner.SetUserName(_userService.CurrentUserName);
        _log.Information("用户上下文已更新：{UserName}", _userService.CurrentUserName);
    }

    // === IDisposable ===

    /// <summary>
    /// 释放 NESRunner 及相关资源。
    /// </summary>
    public void Dispose()
    {
        _isRunning = false;
        _isPaused = false;
        _directState = default;

        _log.Information("NESHostService 已释放：{InstanceTag}", _instanceTag);
        _runner.Dispose();  // 完整释放（包括 _nesLock + temp 文件，内部清空 CurrentRomId）
        GC.SuppressFinalize(this);
    }

    // === 声道控制 ===

    /// <inheritdoc />
    public void SetChannelMute(int channel, bool muted)
        => _runner.SetChannelMute(channel, muted);

    /// <inheritdoc />
    public bool GetChannelMute(int channel)
        => _runner.GetChannelMute(channel);
}
