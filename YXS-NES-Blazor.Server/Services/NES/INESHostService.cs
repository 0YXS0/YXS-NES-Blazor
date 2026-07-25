using VirtualNes.Core;
using VirtualNes.Core.Debug;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.NES;

/// <summary>
/// NES 模拟器主机服务接口 — Web 层通过此接口控制模拟器
/// </summary>
public interface INESHostService
{
    // 生命周期
    Task<bool> LoadRomAsync(string romId);
    void UnloadRom();
    void UpdateUserContext();
    void Pause();
    void Resume();
    void Reset();
    void SoftReset();

    // 状态查询
    bool IsRunning { get; }
    bool IsRomLoaded { get; }
    bool IsPaused { get; }
    uint FrameCount { get; }
    RomHeaderInfo? CurrentRomInfo { get; }
    double SpeedMultiplier { get; }

    /// <summary>音频数据缓冲，供 <see cref="AudioLoopService"/> 定时采集</summary>
    WebSoundDataBuffer SoundBuffer { get; }

    /// <summary>当前是否启用四人模式</summary>
    bool FourPlayer { get; }

    /// <summary>当前加载的 ROM ID。由 Scoped NESHostService 管理，供存档操作定位 ROM</summary>
    string? CurrentRomId { get; }

    /// <summary>单机实例标识（如 "Single 0001"），供后台服务设置日志上下文</summary>
    string InstanceTag { get; }

    // 帧数据
    byte[]? GetCurrentFramePixels();
    event Action<byte[]>? OnFrameReady;

    // 控制
    void Tick();
    void SetControllerState(ControllerState state);
    void SetSpeedMultiplier(double multiplier);
    void SetRenderMethod(EnumRenderMethod method);
    void SetVideoMode(bool pal);

    // 存档
    byte[]? GetSaveState();
    void LoadSaveState(byte[] stateData);

    // 声道控制
    void SetChannelMute(int channel, bool muted);
    bool GetChannelMute(int channel);
}
