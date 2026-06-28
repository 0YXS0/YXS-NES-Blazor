using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Hubs;

/// <summary>
/// 模拟器客户端回调接口（服务端 → 客户端）。
/// 定义 <see cref="EmulatorHub"/> 可调用的客户端方法签名。
/// </summary>
/// <remarks>
/// 所有方法返回 <see cref="Task"/> 以支持 SignalR 的异步调用模式。
/// 客户端通过 SignalR 连接处理这些回调。
/// </remarks>
public interface IEmulatorClient
{
    /// <summary>帧画面数据就绪，包含 RGBA 像素数据</summary>
    Task FrameReady(byte[] pixelData);

    /// <summary>音频 PCM 数据就绪</summary>
    Task AudioReady(byte[] audioData);

    /// <summary>ROM 加载成功，返回 ROM 头信息</summary>
    Task RomLoaded(RomHeaderInfo info);

    /// <summary>存档状态数据就绪</summary>
    Task StateLoaded(byte[] stateData);

    /// <summary>发生错误时的通知</summary>
    Task Error(string message);
}
