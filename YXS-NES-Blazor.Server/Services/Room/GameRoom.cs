using System.Collections.Concurrent;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// 联机游戏房间。持有 NESRunner 引擎、玩家输入缓冲及房间状态。
/// 不绑定 DI——由 RoomService 手动创建和管理。
/// </summary>
public class GameRoom
{
    // === 引擎 ===
    /// <summary>NESRunner 统一引擎（由 NESInstanceManager 创建）</summary>
    public NESRunner? Runner { get; set; }

    // === 房间状态 ===
    public RoomInfo Info { get; }
    public string RoomId => Info.RoomId;
    public string RoomGroupName { get; }

    // === 玩家管理 ===
    /// <summary>connectionId → PlayerSlot 映射（线程安全）</summary>
    public ConcurrentDictionary<string, PlayerSlot> Players { get; } = new();

    // === 输入 ===
    /// <summary>4 个玩家的最新输入状态（槽位索引 0-3），构造时初始化为非 null 实例</summary>
    public PlayerInputState[] InputStates { get; } = { new(), new(), new(), new() };

    // === 游戏控制 ===
    /// <summary>暂停信号（帧循环等待）</summary>
    public ManualResetEventSlim PauseEvent { get; } = new(true); // 初始未暂停

    /// <summary>帧循环取消令牌源</summary>
    public CancellationTokenSource? FrameCts { get; set; }

    /// <summary>帧循环任务引用</summary>
    public Task? FrameLoopTask { get; set; }

    // === 游戏状态 ===
    public string RomId { get; set; } = "";
    public string HostUserName { get; set; } = "Default";
    public bool IsRunning { get; set; }

    // === 计时 ===
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? GameStartedAt { get; set; }
    /// <summary>进入 Closing 状态的时间（用于超时强制销毁计时）</summary>
    public DateTime? ClosingAt { get; set; }
    /// <summary>房主断线时间（用于重连宽限期计时）</summary>
    public DateTime? HostDisconnectedAt { get; set; }

    public GameRoom(RoomInfo info)
    {
        Info = info;
        RoomGroupName = $"room_{info.RoomId}";
    }

    /// <summary>
    /// 将各玩家输入聚合为单个 ControllerState（OR 合并 4 个槽位的按钮）。
    /// 跳过超过 1 秒无输入的槽位（视为断线）。
    /// </summary>
    public ControllerState CollectInputs()
    {
        var state = new ControllerState();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long timeoutTicks = System.Diagnostics.Stopwatch.Frequency; // 1 秒

        for (int i = 0; i < 4; i++)
        {
            var input = InputStates[i];
            if (input != null && input.LastInputTicks > 0 && (now - input.LastInputTicks) < timeoutTicks)
            {
                uint flags = input.ButtonFlags;
                switch (i)
                {
                    case 0: state.raw0 |= flags; break;
                    case 1: state.raw1 |= flags; break;
                    case 2: state.raw2 |= flags; break;
                    case 3: state.raw3 |= flags; break;
                }
                state.valid = true;
            }
        }

        return state;
    }

    /// <summary>
    /// 获取非观战在线玩家数
    /// </summary>
    public int ConnectedPlayerCount => Players.Count(p => p.Value.IsConnected && p.Value.Role != PlayerRole.Spectator);

    /// <summary>
    /// 是否有玩家连接
    /// </summary>
    public bool HasPlayers => Players.Any(p => p.Value.IsConnected);

    /// <summary>
    /// 获取房主 ConnectionId
    /// </summary>
    public string? HostConnectionId => Info.HostConnectionId;
}
