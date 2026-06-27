using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Models.Game;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// 房间管理服务接口 — 管理联机房间的创建、加入、离开和游戏流程
/// </summary>
public interface IRoomService
{
    Task<RoomInfo> CreateRoomAsync(string connectionId, CreateRoomRequest request);
    Task<RoomInfo> JoinRoomAsync(string connectionId, JoinRoomRequest request);
    Task LeaveRoomAsync(string connectionId);
    List<RoomListItem> GetRoomList();
    RoomInfo? GetRoomInfo(string roomId);
    Task ProcessPlayerInput(string roomId, string connectionId, GameInputPayload input);
    Task KickPlayerAsync(string roomId, string targetConnectionId, string requestorConnectionId);
    Task StartGameAsync(string roomId, string connectionId);
}
