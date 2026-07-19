namespace YXS_NES_Blazor.Server.Models.Game;

/// <summary>
/// 联机帧广播数据负载。通过 SignalR Group 推送给房间内所有客户端。
/// 包含 RLE 压缩的调色板索引帧数据 + 可选 PCM 音频数据。
/// 设计文档 v1.4 对齐：Width/Height 字段 + long FrameNumber。
/// </summary>
public class FrameDataPayload
{
    /// <summary>房间 ID</summary>
    public string RoomId { get; set; } = "";

    /// <summary>帧序号（服务端帧计数）</summary>
    public long FrameNumber { get; set; }

    /// <summary>RLE 压缩的调色板索引帧数据（256×224）</summary>
    public byte[]? FrameData { get; set; }

    /// <summary>PCM 音频数据块（8-bit, 48000Hz）</summary>
    public byte[]? AudioData { get; set; }

    /// <summary>画面宽度（默认 256）</summary>
    public int Width { get; set; } = 256;

    /// <summary>画面高度（默认 224）</summary>
    public int Height { get; set; } = 224;

    /// <summary>当前在线玩家数</summary>
    public int PlayerCount { get; set; }

    /// <summary>服务端时间戳（UTC，用于延迟测量）</summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
