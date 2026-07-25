using VirtualNes.Core;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 可控 Fake <see cref="INESHostService"/>，供后台循环（FrameTimer/AudioLoop/AutoSave）确定性测试。
/// 状态字段可由测试直接设置；关键访问点带 <see cref="CountingSignal"/>，
/// 作为"循环周期已执行"的同步屏障（循环体每周期首先读取 IsRomLoaded/IsPaused）。
/// </summary>
internal sealed class FakeNesHostService : INESHostService
{
    // === 可控状态 ===
    private volatile bool _isRomLoaded;
    private volatile bool _isPaused;
    private double _speedMultiplier = 1.0;
    private long _frameCount;
    private volatile string? _currentRomId;

    /// <summary>GetSaveState 返回的数据（null 模拟状态不可用）</summary>
    public byte[]? SaveStateData = [0x01, 0x02, 0x03];

    // === 观测信号 ===
    /// <summary>IsRomLoaded getter 访问信号——每个循环周期的第一步，作为周期屏障</summary>
    public CountingSignal StateProbed { get; } = new();

    /// <summary>Tick() 调用信号</summary>
    public CountingSignal Ticked { get; } = new();

    /// <summary>GetSaveState() 调用信号</summary>
    public CountingSignal SaveStateRead { get; } = new();

    public void SetRomLoaded(bool loaded) => _isRomLoaded = loaded;
    public void SetPaused(bool paused) => _isPaused = paused;
    public void SetSpeed(double speed) => Interlocked.Exchange(ref _speedMultiplier, speed);
    public void SetFrameCount(uint frameCount) => Interlocked.Exchange(ref _frameCount, frameCount);
    public void SetCurrentRomId(string? romId) => _currentRomId = romId;

    // === INESHostService 状态查询 ===

    public bool IsRunning => _isRomLoaded && !_isPaused;

    public bool IsRomLoaded
    {
        get
        {
            StateProbed.Pulse();
            return _isRomLoaded;
        }
    }

    public bool IsPaused => _isPaused;

    public uint FrameCount => (uint)Interlocked.Read(ref _frameCount);

    public RomHeaderInfo? CurrentRomInfo => null;

    public double SpeedMultiplier => Interlocked.CompareExchange(ref _speedMultiplier, 0, 0);

    public WebSoundDataBuffer SoundBuffer { get; } = new(null);

    public string? CurrentRomId => _currentRomId;

    public string InstanceTag => "Single 0001";

    public bool FourPlayer => false;

    public event Action<byte[]>? OnFrameReady
    {
        add { }
        remove { }
    }

    // === 控制 ===

    public void Tick()
    {
        Interlocked.Increment(ref _frameCount);
        Ticked.Pulse();
    }

    public Task<bool> LoadRomAsync(string romId) => Task.FromResult(false);

    public void UnloadRom() { }

    public void UpdateUserContext() { }

    public void Pause() => _isPaused = true;

    public void Resume() => _isPaused = false;

    public void Reset() { }

    public void SoftReset() { }

    public byte[]? GetCurrentFramePixels() => null;

    public void SetControllerState(ControllerState state) { }

    public void SetSpeedMultiplier(double multiplier) => SetSpeed(multiplier);

    public void SetRenderMethod(EnumRenderMethod method) { }

    public void SetVideoMode(bool pal) { }

    public byte[]? GetSaveState()
    {
        SaveStateRead.Pulse();
        // 返回防御性拷贝，防止测试意外修改内部共享状态
        return SaveStateData is null ? null : [.. SaveStateData];
    }

    public void LoadSaveState(byte[] stateData) { }

    public void SetChannelMute(int channel, bool muted) { }

    public bool GetChannelMute(int channel) => false;
}
