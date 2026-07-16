using System.Diagnostics;

namespace YXS_NES_Blazor.Server.Models.Game;

/// <summary>
/// 单个玩家的输入快照。联机房间中按槽位索引（0-3）存储每个玩家的最新输入。
/// 跨线程字段由调用方通过 Volatile/Interlocked 访问；断线、离开和踢出时立即清零。
/// </summary>
public class PlayerInputState
{
    /// <summary>按钮标志位（EnumButtonType 组合）。x64 上 uint 原子读写，volatile 保证跨线程可见</summary>
    public uint ButtonFlags;

    /// <summary>最后一次收到输入的时间戳（Stopwatch.GetTimestamp()）</summary>
    public long LastInputTicks;

    /// <summary>客户端报告的延迟（毫秒）</summary>
    public int LatencyMs;
}
