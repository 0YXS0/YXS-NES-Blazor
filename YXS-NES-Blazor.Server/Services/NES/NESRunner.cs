using System.Reflection;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Utilities;
using NesCore = VirtualNes.Core.NES;

namespace YXS_NES_Blazor.Server.Services.NES;

/// <summary>
/// 统一 NES 引擎类。不绑定 DI 生命周期，可被单机 Scoped 服务或联机 Room 直接使用。
/// 输入由调用方聚合后通过 <see cref="Tick"/> 注入；帧通过可选事件 <see cref="OnFrameReady"/> 输出。
/// 内部使用 <see cref="SemaphoreSlim"/> 保护 NES 操作，支持超时等待。
/// </summary>
public class NESRunner : IDisposable
{
    private readonly ILogger<NESRunner>? _logger;
    private readonly ISupporterImpl? _supporter;

    /// <summary>当前用户名（用于 NesUserContext 传播，SRAM 保存到正确用户目录）</summary>
    private string _userName = "Default";

    // === NES 核心 ===
    private NesCore? _nes;
    private byte[] _frameBuffer = [];
    private readonly WebSoundDataBuffer _soundBuffer;
    private readonly SemaphoreSlim _nesLock = new(1, 1);
    private bool _fourPlayer;
    private volatile bool _disposed;

    /// <summary>全局构造锁（静态），保护 NES 构造期间的全局状态（CurrentRomId、bFourPlayer）</summary>
    private static readonly SemaphoreSlim _createLock = new(1, 1);

    // === 反射缓存 ===
    private static readonly MethodInfo? s_setVideoModeMethod =
        typeof(NesCore).GetMethod("SetVideoMode", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? s_apuMuteField =
        typeof(VirtualNes.Core.APU).GetField("m_bMute", BindingFlags.Instance | BindingFlags.NonPublic);

    // === 常量 ===
    public const int VisibleWidth = 256;
    public const int VisibleHeight = 224;
    private const int CropLeft = 8;
    private const int CropTop = 8;

    // === ROM 临时文件 ===
    private string? _tempRomPath;

    /// <summary>设置当前用户名（用于 NesUserContext 传播）</summary>
    public void SetUserName(string userName) => _userName = userName;

    /// <summary>
    /// 创建 NESRunner 实例。不依赖 DI，可手动实例化。
    /// </summary>
    /// <param name="logger">可选日志器（手动 new 时可传 null）</param>
    /// <param name="supporter">可选 ISupporterImpl，用于读取音频配置和设置 bFourPlayer</param>
    public NESRunner(ILogger<NESRunner>? logger = null, ISupporterImpl? supporter = null)
    {
        _logger = logger;
        _supporter = supporter;
        _soundBuffer = new WebSoundDataBuffer(null);
    }

    // === 输出 ===

    /// <summary>每帧触发，仅在注册了订阅者时才分配帧副本</summary>
    public event Action<byte[]>? OnFrameReady;

    /// <summary>音频数据缓冲，由调用方定时采集</summary>
    public WebSoundDataBuffer SoundBuffer => _soundBuffer;

    // === 状态查询 ===

    public bool IsRomLoaded { get; private set; }
    public uint FrameCount { get; private set; }
    public RomHeaderInfo? CurrentRomInfo { get; private set; }

    // === 生命周期 ===

    /// <summary>
    /// 创建 NES 实例并加载 ROM。
    /// 调用方应在调用前设置 <c>SupporterImpl.CurrentRomId</c>，以便 NES 构造回调找到 ROM 数据。
    /// </summary>
    /// <param name="romBytes">ROM 文件字节数据</param>
    /// <param name="fourPlayer">是否启用四人模式</param>
    /// <param name="romInfo">ROM 头信息（可选）</param>
    /// <param name="romId">ROM 标识符（可选，用于在全局构造锁内设置 CurrentRomId）</param>
    /// <returns>(true, null) 表示成功，(false, errorMessage) 表示失败</returns>
    public async Task<(bool Success, string? Error)> CreateAsync(byte[] romBytes, bool fourPlayer,
        RomHeaderInfo? romInfo = null, string? romId = null)
    {
        if (romBytes == null || romBytes.Length == 0)
            return (false, "ROM data is empty");

        if (_nes != null)
            return (false, "ROM already loaded — call Dispose first");

        try
        {
            // 将 ROM 写入临时文件
            var tempDir = Path.GetTempPath();
            _tempRomPath = Path.Combine(tempDir, $"nes_runner_{Guid.NewGuid():N}.nes");
            await File.WriteAllBytesAsync(_tempRomPath, romBytes).ConfigureAwait(false);

            NesCore? newNes = null;

            // 全局锁内原子执行 NES 构造（保护 CurrentRomId / bFourPlayer 全局状态）
            await _createLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // ★ 在锁内设置 CurrentRomId，确保 NES 构造回调的原子性
                if (_supporter is SupporterImpl supporterImpl && romId != null)
                    supporterImpl.CurrentRomId = romId;

                await Task.Run(() =>
                {
                    newNes = new NesCore(_tempRomPath);
                }).ConfigureAwait(false);
            }
            finally
            {
                // CurrentRomId 不在此重置——由调用方管理
                _createLock.Release();
            }

            if (newNes == null)
            {
                CleanupTempFile();
                return (false, "NES construction returned null");
            }

            _nes = newNes;
            _fourPlayer = fourPlayer;

            // 构造时一次性设置 bFourPlayer（不改 Core 层的短期方案）
            if (_supporter != null)
                _supporter.Config.emulator.bFourPlayer = _fourPlayer;

            // 分配 RGBA 帧缓冲
            _frameBuffer = new byte[VisibleWidth * VisibleHeight * 4];

            CurrentRomInfo = romInfo;
            IsRomLoaded = true;
            FrameCount = 0;

            _logger?.LogInformation(
                "NESRunner 创建成功：Mapper #{Mapper}，FourPlayer={FourPlayer}",
                romInfo?.MapperNo, _fourPlayer);

            return (true, null);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "NESRunner.CreateAsync 失败");
            CleanupTempFile();
            return (false, ex.Message);
        }
    }

    // === FDS 磁盘控制 ===

    /// <summary>
    /// 切换 FDS 磁盘面（0=A面, 1=B面）。对应 Core 层 <c>NES.SwitchDisk(int)</c>（待实现）。
    /// 当前通过 Mapper 20 (FDS) 直接操作磁盘数据。
    /// </summary>
    public void SwitchDisk(int side)
    {
        _nesLock.Wait();
        try
        {
            if (_nes?.mapper == null) return;
            var mapperType = _nes.mapper.GetType();
            var method = mapperType.GetMethod("SwitchDisk",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            method?.Invoke(_nes.mapper, [side]);
        }
        finally
        {
            _nesLock.Release();
        }
    }

    // === NSF 播放器 ===

    /// <summary>
    /// 创建 NSF 播放器实例（跳过 PPU/PAD 初始化，仅音频）。
    /// </summary>
    public async Task<(bool Success, string? Error)> CreateNsfAsync(byte[] romBytes)
    {
        if (romBytes == null || romBytes.Length == 0)
            return (false, "ROM data is empty");

        if (_nes != null)
            return (false, "ROM already loaded — call Dispose first");

        try
        {
            var tempDir = Path.GetTempPath();
            _tempRomPath = Path.Combine(tempDir, $"nes_nsf_{Guid.NewGuid():N}.nsf");
            await File.WriteAllBytesAsync(_tempRomPath, romBytes).ConfigureAwait(false);

            NesCore? newNes = null;

            await _createLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    newNes = new NesCore(_tempRomPath);
                }).ConfigureAwait(false);
            }
            finally
            {
                _createLock.Release();
            }

            if (newNes == null)
            {
                CleanupTempFile();
                return (false, "NSF construction returned null");
            }

            _nes = newNes;
            _frameBuffer = new byte[VisibleWidth * VisibleHeight * 4];
            IsRomLoaded = true;
            FrameCount = 0;

            _logger?.LogInformation("NESRunner NSF 播放器创建成功");
            return (true, null);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "NESRunner.CreateNsfAsync 失败");
            CleanupTempFile();
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// 仅释放内部 NES 核心（保存 SRAM），不销毁 Runner 本身。
    /// 用于 ROM 切换场景——卸载旧 ROM 后可再次 CreateAsync。
    /// </summary>
    public void DisposeNesOnly()
    {
        NesUserContext.Current.Value = _userName;
        try
        {
            _nesLock.Wait();
            try
            {
                _nes?.Dispose();  // 内部 SaveSRAM → SupporterImpl → NesUserContext
                _nes = null;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "NESRunner.DisposeNesOnly 释放 NES 实例时异常");
            }
            finally
            {
                _nesLock.Release();
            }
        }
        finally
        {
            NesUserContext.Current.Value = null;
        }

        IsRomLoaded = false;
        FrameCount = 0;
        _frameBuffer = [];
        _soundBuffer.ResetBuffer();

        // 清理旧 ROM 的临时文件（NES 核心已释放，文件不再需要）
        CleanupTempFile();
    }

    /// <summary>
    /// 释放 NES 实例及所有资源（包括 _nesLock）。
    /// 仅在 NESRunner 生命周期结束时调用一次。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // ★ 在 Dispose 前设置 NesUserContext，使 NES 内部的 SaveSRAM 回调能获取正确用户名
        NesUserContext.Current.Value = _userName;
        try
        {
            try
            {
                // 超时等待获取锁（防止死锁）
                if (!_nesLock.Wait(TimeSpan.FromSeconds(3)))
                {
                    _logger?.LogWarning("NESRunner.Dispose 无法在超时内获取 _nesLock，跳过 NES 释放");
                }
                else
                {
                    try
                    {
                        _nes?.Dispose();
                        _nes = null;
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "NESRunner.Dispose 释放 NES 实例时异常");
                    }
                    finally
                    {
                        _nesLock.Release();
                    }
                }
            }
            finally
            {
                // ★ 始终释放 _nesLock，防止 SemaphoreSlim 泄漏
                try { _nesLock.Dispose(); }
                catch (Exception ex) { _logger?.LogWarning(ex, "释放 _nesLock 时异常"); }
            }
        }
        finally
        {
            NesUserContext.Current.Value = null;
        }

        IsRomLoaded = false;
        FrameCount = 0;
        _frameBuffer = [];
        _soundBuffer.ResetBuffer();

        CleanupTempFile();
        GC.SuppressFinalize(this);
    }

    // === 帧循环 ===

    /// <summary>
    /// 执行一帧 NES 模拟。内部 catch 所有异常以防止帧循环终止。
    /// <see cref="ConvertFrameBuffer"/> 在锁内执行，防止 Use-After-Dispose。
    /// </summary>
    /// <param name="state">已聚合的控制器状态（调用方负责合并输入）</param>
    public void Tick(ControllerState state)
    {
        if (!IsRomLoaded || _disposed)
            return;

        NesUserContext.Current.Value = _userName;
        try
        {
            _nesLock.Wait();
            try
            {
                var nes = _nes;
                if (nes == null) return;

                // 注入输入 + 模拟一帧
                nes.pad.Sync(state);
                nes.EmulateFrame(true);

                // 音频处理
                int sampleRate = _supporter?.Config.sound.nRate ?? 48000;
                int nBits = _supporter?.Config.sound.nBits ?? 8;
                int frameRate = nes.nescfg.FrameRate;
                uint dwSize = (uint)(sampleRate / frameRate * (nBits / 8));
                nes.apu.Process(_soundBuffer, dwSize);

                // ★ 锁内帧转换（避免 Use-After-Dispose）
                ConvertFrameBuffer(nes);

                FrameCount++;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "NESRunner.Tick 异常");
                // 不向上抛——保护帧循环不因单帧异常而终止
            }
            finally
            {
                _nesLock.Release();
            }

            // 锁外深拷贝 + 事件触发（不持有锁，不影响帧率）
            var handler = OnFrameReady;
            if (handler != null)
            {
                // ★ 快照 _frameBuffer 引用，防止 Dispose 在两次读取间替换数组
                var buffer = _frameBuffer;
                var clone = new byte[buffer.Length];
                Array.Copy(buffer, clone, buffer.Length);
                handler.Invoke(clone);
            }
        }
        catch (Exception ex)
        {
            // 最外层兜底（_nesLock.Wait() 可能因 ObjectDisposedException 抛出）
            _logger?.LogError(ex, "NESRunner.Tick 外层异常");
        }
        finally
        {
            NesUserContext.Current.Value = null;
        }
    }

    // === 帧缓冲转换 ===

    /// <summary>
    /// 将 PPU 输出的 6 位调色板索引（0-63）转换为 RGBA 像素数据。
    /// 从 272×240 PPU 帧缓冲裁剪到 256×224 NES 可见区域。
    /// </summary>
    /// <param name="nes">NES 实例引用（由调用方在锁内传递，避免 TOCTOU）</param>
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

    // === 帧缓冲访问 ===

    /// <summary>
    /// 返回当前帧缓冲的深拷贝（线程安全）。
    /// </summary>
    /// <returns>256×224 RGBA 字节数组的副本，未加载 ROM 时返回 null</returns>
    public byte[]? GetFramePixels()
    {
        // ★ 快照引用，防止 Dispose 在检查与复制间替换数组
        var buffer = _frameBuffer;
        if (buffer.Length == 0)
            return null;

        var copy = new byte[buffer.Length];
        Array.Copy(buffer, copy, buffer.Length);
        return copy;
    }

    // === 存档 ===

    /// <summary>
    /// 获取当前 NES 实例的完整状态快照。
    /// </summary>
    public byte[]? GetState()
    {
        _nesLock.Wait();
        try
        {
            if (_nes == null) return null;
            return _nes.GetState().ToBytes();
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 从状态快照恢复 NES 实例。加载后清空音频缓冲。
    /// </summary>
    /// <exception cref="ArgumentNullException">stateData 为 null 时抛出</exception>
    public void LoadState(byte[] stateData)
    {
        if (stateData == null)
            throw new ArgumentNullException(nameof(stateData));

        _nesLock.Wait();
        try
        {
            if (_nes == null)
            {
                _logger?.LogWarning("无法加载存档：NES 实例未初始化");
                return;
            }

            var state = new State();
            state.FromByte(stateData);
            _nes.LoadState(state);
            _soundBuffer.ResetBuffer();
        }
        finally
        {
            _nesLock.Release();
        }
    }

    // === 控制 ===

    /// <summary>
    /// 硬件复位（完全重新初始化）。复位后清空音频缓冲。
    /// </summary>
    public void Reset()
    {
        _nesLock.Wait();
        try
        {
            _nes?.Reset();
            _soundBuffer.ResetBuffer();
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 软件复位（仅复位 CPU/APU/PAD，保留内存数据）。复位后清空音频缓冲。
    /// </summary>
    public void SoftReset()
    {
        _nesLock.Wait();
        try
        {
            _nes?.SoftReset();
            _soundBuffer.ResetBuffer();
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 设置 PPU 渲染方式。
    /// </summary>
    public void SetRenderMethod(EnumRenderMethod method)
    {
        _nesLock.Wait();
        try
        {
            _nes?.SetRenderMethod(method);
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 切换 NTSC / PAL 制式。通过反射调用 internal 方法。
    /// </summary>
    public void SetVideoMode(bool pal)
    {
        if (s_setVideoModeMethod == null)
        {
            _logger?.LogWarning("SetVideoMode 不可用：NES 核心中未找到该方法");
            return;
        }

        _nesLock.Wait();
        try
        {
            if (_nes == null) return;
            s_setVideoModeMethod.Invoke(_nes, [pal]);
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 设置指定声道的静音状态。通过反射访问 APU 内部 m_bMute 字段。
    /// </summary>
    public void SetChannelMute(int channel, bool muted)
    {
        _nesLock.Wait();
        try
        {
            if (_nes?.apu == null) return;
            var muteArray = (bool[]?)s_apuMuteField?.GetValue(_nes.apu);
            if (muteArray != null && channel < muteArray.Length)
                muteArray[channel] = muted;
        }
        finally
        {
            _nesLock.Release();
        }
    }

    /// <summary>
    /// 获取指定声道的静音状态。通过反射访问 APU 内部 m_bMute 字段。
    /// </summary>
    public bool GetChannelMute(int channel)
    {
        _nesLock.Wait();
        try
        {
            if (_nes?.apu == null) return false;
            var muteArray = (bool[]?)s_apuMuteField?.GetValue(_nes.apu);
            if (muteArray != null && channel < muteArray.Length)
                return muteArray[channel];
            return false;
        }
        finally
        {
            _nesLock.Release();
        }
    }

    // === 私有辅助 ===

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
                _logger?.LogWarning(ex, "清理临时 ROM 文件失败：{Path}", _tempRomPath);
            }
            finally
            {
                _tempRomPath = null;
            }
        }
    }
}
