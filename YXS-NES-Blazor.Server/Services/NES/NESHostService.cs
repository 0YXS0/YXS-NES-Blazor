using System.Reflection;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Utilities;
using NesCore = VirtualNes.Core.NES;

namespace YXS_NES_Blazor.Server.Services.NES;

/// <summary>
/// NES 模拟器主机服务。
/// 封装 <see cref="VirtualNes.Core.NES"/> 实例的完整生命周期管理，包括 ROM 加载/卸载、
/// 帧模拟执行、PPU 帧缓冲转换（调色板索引→RGBA）、状态存档读写及控制器状态注入。
/// </summary>
/// <remarks>
/// <para><b>线程安全：</b>所有对 <see cref="_nes"/> 的读写操作通过 <see cref="_nesLock"/> 保护。
/// Tick() 由 <see cref="FrameTimerService"/> 以固定频率调用（单线程），
/// GetSaveState/LoadSaveState 由 SignalR Hub 线程调用，其他控制方法可由任意线程调用。</para>
///
/// <para><b>状态机：</b>Idle → Loaded → Running ⇄ Paused。</para>
/// </remarks>
public class NESHostService : INESHostService, IDisposable
{
    private readonly ILogger<NESHostService> _logger;
    private readonly IRomStorageService _romStorage;
    private readonly SupporterImpl _supporter;
    private readonly WebSoundDataBuffer _soundBuffer;
    private readonly IInputPollingService _inputPolling;

    // === NES 核心 ===
    private NesCore? _nes;
    private byte[] _frameBuffer = [];
    private readonly object _nesLock = new();

    // === 状态标志 ===
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    private volatile bool _isRomLoaded;
    // double 在 x64 上通常原子对齐，但 C# 规范不保证。
    // 此处最坏情况为读到撕裂的中间值（仅影响倍速显示），风险可接受。
    private double _speedMultiplier = 1.0;
    private uint _frameCount;
    private RomHeaderInfo? _currentRomInfo;

    // === Temp ROM 文件 ===
    private string? _tempRomPath;

    // === 直接控制器状态（与 InputPollingService 聚合的 OR 合并） ===
    private ControllerState _directState;
    /// <summary>保护 <see cref="_directState"/> 跨线程读写的轻量锁</summary>
    private readonly object _stateLock = new();

    /// <summary>
    /// 用于通过反射调用 <c>NES.SetVideoMode(bool)</c>（internal 方法）的 MethodInfo 缓存。
    /// </summary>
    private static readonly MethodInfo? s_setVideoModeMethod =
        typeof(NesCore).GetMethod("SetVideoMode", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// 用于通过反射访问 <c>APU.m_bMute</c>（protected 字段）的 FieldInfo 缓存。
    /// </summary>
    private static readonly FieldInfo? s_apuMuteField =
        typeof(VirtualNes.Core.APU).GetField("m_bMute", BindingFlags.Instance | BindingFlags.NonPublic);

    public NESHostService(
        ILogger<NESHostService> logger,
        IRomStorageService romStorage,
        SupporterImpl supporter,
        WebSoundDataBuffer soundBuffer,
        IInputPollingService inputPolling)
    {
        _logger = logger;
        _romStorage = romStorage;
        _supporter = supporter;
        _soundBuffer = soundBuffer;
        _inputPolling = inputPolling;
    }

    // === 状态查询 ===

    /// <inheritdoc />
    public bool IsRunning => _isRunning;

    /// <inheritdoc />
    public bool IsRomLoaded => _isRomLoaded;

    /// <inheritdoc />
    public bool IsPaused => _isPaused;

    /// <inheritdoc />
    public uint FrameCount => _frameCount;

    /// <inheritdoc />
    public RomHeaderInfo? CurrentRomInfo => _currentRomInfo;

    /// <inheritdoc />
    public double SpeedMultiplier => _speedMultiplier;

    /// <summary>
    /// 获取 Web 音频数据缓冲区引用，供 <see cref="AudioLoopService"/> 消费音频采样。
    /// </summary>
    public WebSoundDataBuffer SoundBuffer => _soundBuffer;

    // === 事件 ===

    /// <inheritdoc />
    public event Action<byte[]>? OnFrameReady;

    // === 生命周期 ===

    /// <summary>
    /// 加载 ROM 文件并创建 NES 模拟器实例。
    /// </summary>
    /// <param name="romId">ROM 存储系统中的唯一标识符</param>
    /// <returns>加载成功返回 true，ROM 不存在或格式错误返回 false</returns>
    /// <remarks>
    /// <para>加载流程：
    /// 1. 从 <see cref="IRomStorageService"/> 获取 ROM 字节数据
    /// 2. 若已有 NES 实例则先卸载
    /// 3. 将 ROM 写入临时文件（NES 构造函数要求文件路径）
    /// 4. 设置 <see cref="SupporterImpl.CurrentRomId"/>，使 <c>Supporter.S.OpenRom()</c> 可从内存缓存返回 ROM 数据
    /// 5. 构造 <see cref="NES"/> 实例（同步调用，内部触发所有 Supporter 回调）
    /// 6. 分配 RGBA 帧缓冲（272×240×4 字节）
    /// 7. 解析 ROM 头信息
    /// </para>
    /// </remarks>
    public async Task<bool> LoadRomAsync(string romId)
    {
        // 1. 从 RomStorageService 获取 ROM 字节数据
        var romBytes = _romStorage.GetRomBytes(romId);
        if (romBytes == null || romBytes.Length == 0)
        {
            _logger.LogError("ROM 未找到或为空：{RomId}", romId);
            return false;
        }

        // 2. 若已有 NES 实例则先卸载
        if (_isRomLoaded)
            UnloadRom();

        try
        {
            // 3. 将 ROM 写入临时文件
            var tempDir = Path.GetTempPath();
            _tempRomPath = Path.Combine(tempDir, $"nes_{romId}.nes");
            await File.WriteAllBytesAsync(_tempRomPath, romBytes).ConfigureAwait(false);

            // 4. 设置 SupporterImpl 的当前 ROM ID（OpenRom 回调使用）
            _supporter.CurrentRomId = romId;

            // 5. 构造 NES 实例（同步调用）
            NesCore? newNes = null;
            await Task.Run(() =>
            {
                lock (_nesLock)
                {
                    newNes = new NesCore(_tempRomPath);
                    _frameCount = 0;
                }
            }).ConfigureAwait(false);

            if (newNes == null)
                return false;

            lock (_nesLock)
            {
                _nes = newNes;
            }

            // 6. 分配 RGBA 帧缓冲（256×224 可见区域）
            _frameBuffer = new byte[VisibleWidth * VisibleHeight * 4];

            // 7. 解析 ROM 头信息
            _currentRomInfo = _romStorage.ParseRomHeader(romId);

            _isRomLoaded = true;
            _isPaused = false;
            _isRunning = true;

            _logger.LogInformation(
                "ROM 加载成功：{RomId}，Mapper #{Mapper}，PRG={PrgSize}KB，CHR={ChrSize}KB",
                romId, _currentRomInfo?.MapperNo, _currentRomInfo?.PrgRomSize, _currentRomInfo?.ChrRomSize);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NES 实例构造失败：{RomId}", romId);
            _supporter.CurrentRomId = null;
            CleanupTempFile();
            return false;
        }
    }

    /// <summary>
    /// 卸载当前 ROM 并释放 NES 实例。
    /// </summary>
    public void UnloadRom()
    {
        lock (_nesLock)
        {
            _isRunning = false;
            _isPaused = false;

            if (_nes != null)
            {
                _nes.Dispose();
                _nes = null;
            }
        }

        _isRomLoaded = false;
        _frameCount = 0;
        _currentRomInfo = null;
        _frameBuffer = [];
        _directState = default;
        _supporter.CurrentRomId = null;

        CleanupTempFile();

        _logger.LogInformation("ROM 已卸载");
    }

    /// <summary>
    /// 暂停帧模拟。暂停期间 Tick() 不执行任何操作。
    /// </summary>
    public void Pause()
    {
        _isPaused = true;
        _isRunning = false;
        _logger.LogDebug("NES 已暂停");
    }

    /// <summary>
    /// 恢复帧模拟。
    /// </summary>
    public void Resume()
    {
        if (!_isRomLoaded)
        {
            _logger.LogWarning("无法恢复运行：未加载 ROM");
            return;
        }

        _isPaused = false;
        _isRunning = true;
        _logger.LogDebug("NES 已恢复运行");
    }

    /// <summary>
    /// 硬件复位（完全重新初始化）。
    /// 触发 NES 的完整 <see cref="NES.Reset"/> 流程：
    /// 保存 SRAM → 复位 Mapper/CPU/PPU/APU/PAD → 重新加载 ROM 配置。
    /// </summary>
    public void Reset()
    {
        lock (_nesLock)
        {
            if (_nes == null) return;
            _nes.Reset();
        }

        // 复位时清空音频缓冲区，避免残留数据导致噪音
        _soundBuffer.ResetBuffer();
        _logger.LogInformation("NES 硬件复位完成");
    }

    /// <summary>
    /// 软件复位（仅复位 CPU/APU/PAD，保留内存数据）。
    /// </summary>
    public void SoftReset()
    {
        lock (_nesLock)
        {
            if (_nes == null) return;
            _nes.SoftReset();
        }

        _soundBuffer.ResetBuffer();
        _logger.LogInformation("NES 软件复位完成");
    }

    // === 帧模拟 ===

    /// <summary>
    /// 帧模拟执行入口。由 <see cref="FrameTimerService"/> 以固定频率（~16.67ms NTSC / 20ms PAL）调用。
    /// </summary>
    /// <remarks>
    /// <para><b>执行流程：</b>
    /// 1. 检查状态（ROM 已加载、未暂停、NES 实例存在）
    /// 2. 在锁内注入聚合控制器状态 → 执行 <c>EmulateFrame(true)</c>
    /// 3. 在锁外转换 PPU 帧缓冲（调色板索引→RGBA）
    /// 4. 帧计数器 +1
    /// 5. 触发 <see cref="OnFrameReady"/> 事件
    /// </para>
    /// <para><b>线程安全：</b>步骤 2 持有 <c>_nesLock</c>，步骤 3-5 在锁外执行以避免阻塞其他操作。</para>
    /// </remarks>
    public void Tick()
    {
        try
        {
            // 本地快照 _nes（避免 TOCTOU：UnloadRom 可能在 guard 和 lock 之间设置 _nes = null）
            var nes = _nes;
            if (!_isRomLoaded || _isPaused || nes == null)
                return;

            // 0. 线程安全地读取直接控制器状态
            ControllerState directState;
            lock (_stateLock) { directState = _directState; }

            lock (_nesLock)
            {
                // 双重检查：lock 内 _nes 可能已被 UnloadRom 置空
                if (_nes == null)
                    return;

                // 1. 聚合输入：InputPollingService 的 SignalR 连接输入 OR 直接设置的控制器状态
                var aggregated = _inputPolling.GetAggregatedState();
                aggregated.raw0 |= directState.raw0;
                aggregated.raw1 |= directState.raw1;
                aggregated.raw2 |= directState.raw2;
                aggregated.raw3 |= directState.raw3;
                aggregated.valid |= directState.valid;

                // 2. 注入 PAD 并执行一帧模拟
                _nes.pad.Sync(aggregated);
                _nes.EmulateFrame(true);

                // 3. 音频处理：将本帧音频采样写入 WebSoundDataBuffer
                //    dwSize = 采样率 / 帧率 × (位深/8) × 声道数
                int sampleRate = _supporter.Config.sound.nRate;     // 默认 48000
                int nBits = _supporter.Config.sound.nBits;           // 默认 8
                int frameRate = _nes.nescfg.FrameRate;               // NTSC=60, PAL=50
                uint dwSize = (uint)(sampleRate / frameRate * (nBits / 8));
                _nes.apu.Process(_soundBuffer, dwSize);

                // 4. 帧计数递增（锁内，避免数据竞争）
                _frameCount++;
            }

            // 5. PPU 帧缓冲转换（使用本地快照，避免 ConvertFrameBuffer 访问 _nes 字段的 TOCTOU）
            ConvertFrameBuffer(nes);

            // 6. 触发帧就绪事件
            var frameCopy = GetCurrentFramePixels();
            if (frameCopy != null)
                OnFrameReady?.Invoke(frameCopy);
        }
        catch (Exception ex)
        {
            // 捕获所有异常防止帧循环任务静默终止
            _logger.LogError(ex, "Tick 异常：帧模拟失败");
        }
    }

    // === 帧缓冲转换 ===

    /// <summary>
    /// NES 可见区域尺寸（裁剪掉过扫描区域，256×224 为 NES 标准可见分辨率）。
    /// </summary>
    public const int VisibleWidth = 256;
    public const int VisibleHeight = 224;
    /// <summary>PPU 缓冲区中可见区域左上角偏移（跳过 8px 过扫描边框）。</summary>
    private const int CropLeft = 8;
    private const int CropTop = 8;

    /// <summary>
    /// 将 PPU 输出的 6 位调色板索引（0-63）转换为 RGBA 像素数据。
    /// 从 272×240 PPU 帧缓冲裁剪到 256×224 NES 可见区域（去除过扫描边框），
    /// 消除水平滚动时过扫描区域因 loopy_shift 变化造成的边缘抖动。
    /// </summary>
    /// <param name="nes">NES 实例快照（由调用方在锁内获取，避免 TOCTOU）</param>
    private unsafe void ConvertFrameBuffer(NesCore nes)
    {
        if (nes == null) return;

        var screenPtr = nes.ppu.GetScreenPtr();
        if ((nint)screenPtr == 0) return;

        int srcStride = PPU.SCREEN_WIDTH;  // 272
        int dstStride = VisibleWidth;       // 256

        fixed (byte* pBuffer = _frameBuffer)
        {
            var pDest = (uint*)pBuffer;
            for (int y = 0; y < VisibleHeight; y++)
            {
                int srcRow = (y + CropTop) * srcStride + CropLeft;
                int dstRow = y * dstStride;
                for (int x = 0; x < VisibleWidth; x++)
                {
                    uint paletteIndex = screenPtr[srcRow + x] & 0x3F;
                    pDest[dstRow + x] = NESPalette.GetColor(paletteIndex);
                }
            }
        }
    }

    // === 帧数据 ===

    /// <summary>
    /// 获取当前帧的 RGBA 像素数据快照副本。
    /// </summary>
    /// <returns>256×224 RGBA 字节数组的副本，未加载 ROM 时返回 null</returns>
    public byte[]? GetCurrentFramePixels()
    {
        if (_frameBuffer.Length == 0)
            return null;

        var copy = new byte[_frameBuffer.Length];
        Array.Copy(_frameBuffer, copy, _frameBuffer.Length);
        return copy;
    }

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
        _logger.LogDebug("速度倍率设为 {Multiplier}x", _speedMultiplier);
    }

    /// <summary>
    /// 设置 PPU 渲染方式。
    /// </summary>
    /// <param name="method">
    /// 渲染方式：POST_ALL_RENDER / PRE_ALL_RENDER / POST_RENDER / PRE_RENDER / TILE_RENDER
    /// </param>
    public void SetRenderMethod(EnumRenderMethod method)
    {
        lock (_nesLock)
        {
            if (_nes == null) return;
            _nes.SetRenderMethod(method);
        }

        _logger.LogDebug("渲染方式设为 {Method}", method);
    }

    /// <summary>
    /// 切换 NTSC / PAL 制式。
    /// </summary>
    /// <param name="pal">true = PAL（50Hz），false = NTSC（60Hz）</param>
    /// <remarks>
    /// <c>NES.SetVideoMode(bool)</c> 为 internal 方法，此处通过反射调用。
    /// 若反射失败（如未来版本的 Core 移除了该方法），则仅记录警告。
    /// </remarks>
    public void SetVideoMode(bool pal)
    {
        if (s_setVideoModeMethod == null)
        {
            _logger.LogWarning("SetVideoMode 不可用：NES 核心中未找到该方法");
            return;
        }

        lock (_nesLock)
        {
            if (_nes == null) return;
            s_setVideoModeMethod.Invoke(_nes, [pal]);
        }

        _logger.LogInformation("制式切换为 {Mode}", pal ? "PAL" : "NTSC");
    }

    // === 存档 ===

    /// <summary>
    /// 获取当前 NES 实例的完整状态快照。
    /// </summary>
    /// <returns>状态序列化后的字节数组，NES 未加载时返回 null</returns>
    public byte[]? GetSaveState()
    {
        lock (_nesLock)
        {
            if (_nes == null) return null;
            return _nes.GetState().ToBytes();
        }
    }

    /// <summary>
    /// 从状态快照恢复 NES 实例。
    /// </summary>
    /// <param name="stateData"><see cref="GetSaveState"/> 保存的状态数据</param>
    public void LoadSaveState(byte[] stateData)
    {
        lock (_nesLock)
        {
            if (_nes == null)
            {
                _logger.LogWarning("无法加载存档：NES 实例未初始化");
                return;
            }

            var state = new State();
            state.FromByte(stateData);
            _nes.LoadState(state);
        }

        // 加载状态后清空音频缓冲区（旧音频数据与新状态不匹配）
        _soundBuffer.ResetBuffer();
        _logger.LogDebug("存档已加载（{Bytes} 字节）", stateData.Length);
    }

    // === IDisposable ===

    /// <summary>
    /// 释放 NES 实例及相关资源。
    /// </summary>
    public void Dispose()
    {
        UnloadRom();
        GC.SuppressFinalize(this);
    }

    // === 声道控制 ===

    /// <inheritdoc />
    public void SetChannelMute(int channel, bool muted)
    {
        lock (_nesLock)
        {
            if (_nes?.apu == null) return;
            var muteArray = (bool[]?)s_apuMuteField?.GetValue(_nes.apu);
            if (muteArray != null && channel < muteArray.Length)
                muteArray[channel] = muted;
        }
    }

    /// <inheritdoc />
    public bool GetChannelMute(int channel)
    {
        lock (_nesLock)
        {
            if (_nes?.apu == null) return false;
            var muteArray = (bool[]?)s_apuMuteField?.GetValue(_nes.apu);
            if (muteArray != null && channel < muteArray.Length)
                return muteArray[channel];
            return false;
        }
    }

    // === 私有辅助方法 ===

    /// <summary>
    /// 清理临时 ROM 文件。
    /// </summary>
    private void CleanupTempFile()
    {
        if (_tempRomPath != null && File.Exists(_tempRomPath))
        {
            try
            {
                File.Delete(_tempRomPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清理临时 ROM 文件失败：{Path}", _tempRomPath);
            }
            finally
            {
                _tempRomPath = null;
            }
        }
    }
}
