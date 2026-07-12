using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Models.Game;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// 房间管理服务接口 — 管理联机房间的创建、加入、离开和游戏流程。
/// 设计文档 v1.4 对齐：游戏控制方法含 connectionId 房主验证，UpdateLatency 延迟上报。
/// </summary>
public interface IRoomService
{
    // === 服务端事件（供 Blazor 页面订阅，替代 SignalR 广播） ===
    event Action<RoomInfo>? OnRoomUpdated;
    event Action<List<RoomListItem>>? OnRoomListUpdated;
    event Action<string, PlayerSlot>? OnPlayerJoined;
    event Action<string, int>? OnPlayerLeft;
    event Action<string, string>? OnHostChanged;
    event Action<string, string>? OnRoomClosed;
    event Action<string>? OnGameStarted;
    event Action<string>? OnGamePaused;
    event Action<string>? OnGameResumed;
    event Action<string>? OnGameReset;
    event Action<string, byte[], byte[]?>? OnFrameReady;
    event Action<string, string, string>? OnChatMessage;

    // === 房间生命周期 ===
    Task<RoomInfo> CreateRoomAsync(string connectionId, CreateRoomRequest request, string hostUserName);
    Task<RoomInfo> JoinRoomAsync(string connectionId, JoinRoomRequest request);
    Task LeaveRoomAsync(string connectionId);
    List<RoomListItem> GetRoomList();
    RoomInfo? GetRoomInfo(string roomId);

    /// <summary>根据连接 ID 查找所在房间</summary>
    string? FindRoomIdByConnection(string connectionId);

    /// <summary>标记玩家断开（Circuit断开/刷新时调用，不立即移除，保留重连宽限期）</summary>
    void MarkDisconnected(string connectionId);

    Task KickPlayerAsync(string roomId, string targetConnectionId, string requestorConnectionId);

    // === 游戏流程（含房主验证） ===
    Task StartGameAsync(string roomId, string connectionId);
    Task PauseGameAsync(string roomId, string connectionId);
    Task ResumeGameAsync(string roomId, string connectionId);
    Task ResetGameAsync(string roomId, string connectionId);
    Task ChangeGameAsync(string roomId, string connectionId, string romId);

    // === 输入 ===
    Task ProcessPlayerInput(string roomId, string connectionId, GameInputPayload input);

    // === 延迟 ===
    Task UpdateLatency(string roomId, string connectionId, int latencyMs);

    // === 聊天 ===
    void SendChatMessage(string roomId, string sender, string text);

    // === 存档 ===
    byte[]? GetRoomSaveState(string roomId);
    void LoadRoomSaveState(string roomId, byte[] stateData);
}
