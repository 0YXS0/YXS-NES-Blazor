using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Hubs;

/// <summary>
/// 联机 SignalR Hub（<c>/hubs/multiplayer</c>）。
/// 处理房间管理、输入上传、游戏控制等联机功能。
/// 设计文档 v1.4 对齐：含连接生命周期、延迟测量、存档方法。
/// </summary>
public class MultiplayerHub : Hub<IMultiplayerClient>
{
    private readonly IRoomService _roomService;
    private readonly UserService _userService;
    private readonly ISaveStateService _saveStateService;
    private readonly ILogger<MultiplayerHub> _logger;

    public MultiplayerHub(
        IRoomService roomService,
        UserService userService,
        ISaveStateService saveStateService,
        ILogger<MultiplayerHub> logger)
    {
        _roomService = roomService;
        _userService = userService;
        _saveStateService = saveStateService;
        _logger = logger;
    }

    // === 房间管理 ===

    public async Task<RoomInfo> CreateRoom(CreateRoomRequest request)
    {
        var info = await _roomService.CreateRoomAsync(
            Context.ConnectionId, request, _userService.CurrentUserName);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room_{info.RoomId}");
        _logger.LogInformation("创建房间：{RoomId}，房主={Host}", info.RoomId, _userService.CurrentUserName);
        return info;
    }

    public async Task<RoomInfo> JoinRoom(JoinRoomRequest request)
    {
        request.UserName ??= _userService.CurrentUserName;
        var info = await _roomService.JoinRoomAsync(Context.ConnectionId, request);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room_{info.RoomId}");
        return info;
    }

    public async Task LeaveRoom()
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"room_{roomId}");
        await _roomService.LeaveRoomAsync(Context.ConnectionId);
    }

    public Task<List<RoomListItem>> GetRoomList()
        => Task.FromResult(_roomService.GetRoomList());

    public Task<RoomInfo?> GetRoomInfo(string roomId)
        => Task.FromResult(_roomService.GetRoomInfo(roomId));

    // === 游戏控制 ===

    public Task SendInput(GameInputPayload input)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            return _roomService.ProcessPlayerInput(roomId, Context.ConnectionId, input);
        return Task.CompletedTask;
    }

    public async Task StartGame()
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.StartGameAsync(roomId, Context.ConnectionId);
    }

    public async Task PauseGame()
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.PauseGameAsync(roomId, Context.ConnectionId);
    }

    public async Task ResumeGame()
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.ResumeGameAsync(roomId, Context.ConnectionId);
    }

    public async Task ResetGame()
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.ResetGameAsync(roomId, Context.ConnectionId);
    }

    public async Task ChangeGame(string romId)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.ChangeGameAsync(roomId, Context.ConnectionId, romId);
    }

    public async Task KickPlayer(string targetConnectionId)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await _roomService.KickPlayerAsync(roomId, targetConnectionId, Context.ConnectionId);
    }

    // === 延迟 ===

    public Task ReportLatency(int ms)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            return _roomService.UpdateLatency(roomId, Context.ConnectionId, ms);
        return Task.CompletedTask;
    }

    public Task<long> Ping(long clientTicks)
        => Task.FromResult(clientTicks);

    // === 存档 ===

    public async Task<byte[]?> RequestSaveState(int slot)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId == null) return null;

        var room = _roomService.GetRoomInfo(roomId);
        if (room == null) return null;

        // 仅房主可存档
        if (Context.ConnectionId != room.HostConnectionId)
        {
            await Clients.Caller.Error("仅房主可存档");
            return null;
        }

        var data = _roomService.GetRoomSaveState(roomId);
        if (data != null && !string.IsNullOrEmpty(room.RomId))
        {
            _saveStateService.SaveRoomState(roomId, room.RomId, data);
            _logger.LogInformation("房间存档完成：Room={RoomId} Slot={Slot}，Size={Size}KB",
                roomId, slot, data.Length / 1024);
        }
        return data;
    }

    public async Task LoadSaveState(int slot)
    {
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId == null) return;

        var room = _roomService.GetRoomInfo(roomId);
        if (room == null || string.IsNullOrEmpty(room.RomId)) return;

        // 仅房主可读档
        if (Context.ConnectionId != room.HostConnectionId)
        {
            await Clients.Caller.Error("仅房主可读档");
            return;
        }

        var data = _saveStateService.LoadRoomState(roomId, room.RomId);
        if (data != null)
        {
            _roomService.LoadRoomSaveState(roomId, data);
            // 广播 GameReset 触发全员客户端画面刷新
            await Clients.Group($"room_{roomId}").GameReset();
            _logger.LogInformation("房间读档完成：Room={RoomId} Slot={Slot}，Size={Size}KB",
                roomId, slot, data.Length / 1024);
        }
        else
        {
            await Clients.Caller.Error($"槽位 {slot} 没有房间存档数据");
        }
    }

    // === 断线重连 ===

    public async Task<RoomInfo?> Reconnect(string oldConnectionId)
    {
        var roomId = _roomService.FindRoomIdByConnection(oldConnectionId);
        if (roomId == null)
        {
            _logger.LogInformation("Reconnect 失败：旧连接无房间，ConnId={OldConnId}", oldConnectionId);
            return null;
        }

        var room = _roomService.GetRoomInfo(roomId);
        if (room == null || room.State == Models.Room.RoomState.Closing)
            return null;

        // 新连接接管旧槽位
        var info = await _roomService.JoinRoomAsync(Context.ConnectionId,
            new JoinRoomRequest { RoomId = roomId, UserName = _userService.CurrentUserName });
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room_{roomId}");
        _logger.LogInformation("Reconnect 成功：{ConnId} 重连到 {RoomId}", Context.ConnectionId, roomId);
        return info;
    }

    // === 连接生命周期 ===

    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("联机客户端连接：{ConnectionId}", Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("联机客户端断开：{ConnectionId}", Context.ConnectionId);

        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId != null)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"room_{roomId}");

        await _roomService.LeaveRoomAsync(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
