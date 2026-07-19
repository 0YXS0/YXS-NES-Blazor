using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;

namespace YXS_NES_Blazor.Server.Hubs;

/// <summary>
/// 联机客户端 SignalR 回调接口。服务端通过此接口向客户端推送实时事件。
/// 签名按设计文档 v1.4 对齐。
/// </summary>
public interface IMultiplayerClient
{
    /// <summary>房间状态更新（玩家加入/离开/状态变更）</summary>
    Task RoomUpdated(RoomInfo room);

    /// <summary>大厅房间列表更新</summary>
    Task RoomListUpdated(List<RoomListItem> rooms);

    /// <summary>玩家加入房间</summary>
    Task PlayerJoined(PlayerSlot player);

    /// <summary>玩家离开房间</summary>
    Task PlayerLeft(string participantId, int slotIndex);

    /// <summary>收到帧数据（RLE16 压缩调色板索引 + PCM 音频）</summary>
    Task ReceiveFrame(FrameDataPayload frame);

    /// <summary>房主变更</summary>
    Task HostChanged(string newHostParticipantId);

    /// <summary>收到经过服务器身份校验与净化的聊天消息</summary>
    Task ChatMessageReceived(ChatMessagePayload message);

    /// <summary>被踢出房间</summary>
    Task Kicked(string reason);

    /// <summary>房间已关闭</summary>
    Task RoomClosed(string reason);

    /// <summary>游戏已开始</summary>
    Task GameStarted();

    /// <summary>游戏已暂停</summary>
    Task GamePaused();

    /// <summary>游戏已恢复</summary>
    Task GameResumed();

    /// <summary>游戏已重置</summary>
    Task GameReset();

    /// <summary>错误消息</summary>
    Task Error(string message);
}
