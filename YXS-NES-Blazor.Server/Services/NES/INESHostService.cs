using VirtualNes.Core;
using VirtualNes.Core.Debug;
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
