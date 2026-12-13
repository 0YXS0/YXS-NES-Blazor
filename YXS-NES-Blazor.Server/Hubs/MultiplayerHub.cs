using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Server.Hubs;

/// <summary>联机唯一客户端入口。身份来自服务器签发票据，领域权限由 RoomService 再次校验。</summary>
[Authorize(AuthenticationSchemes = MultiplayerAuthenticationHandler.AuthenticationScheme, Policy = "Multiplayer")]
public sealed class MultiplayerHub : Hub<IMultiplayerClient>
{
    private readonly IRoomService _roomService;
    private readonly IAuditLogger _audit;
    private readonly Serilog.ILogger _logger;

    public MultiplayerHub(
        IRoomService roomService,
        IAuditLogger audit,
        ILogger<MultiplayerHub> logger)
    {
        _roomService = roomService;
        _audit = audit;
        _logger = Serilog.Log.Logger
            .ForContext("SourceContext", typeof(MultiplayerHub).FullName!)
            .ForContext("LogCategory", "Multiplayer");
    }

    public async Task<JoinRoomResult> CreateRoom(CreateRoomRequest request)
    {
        var result = await _roomService.CreateRoomAsync(GetActor(), request, Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(result.Room.RoomId));
        await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroupName(result));
        return result;
    }

    public async Task<JoinRoomResult> JoinRoom(JoinRoomRequest request)
    {
        var result = await _roomService.JoinRoomAsync(GetActor(), request, Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(result.Room.RoomId));
        await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroupName(result));
        return result;
    }

    public async Task LeaveRoom()
    {
        await _roomService.LeaveRoomAsync(GetActor(), Context.ConnectionAborted);
    }

    public Task<List<RoomListItem>> GetRoomList()
        => Task.FromResult(_roomService.GetRoomList().ToList());

    public Task<RoomInfo?> GetRoomInfo(string roomId)
        => _roomService.GetRoomInfoAsync(roomId, GetActor(), Context.ConnectionAborted);

    public Task SendInput(GameInputPayload input)
        => _roomService.ProcessPlayerInputAsync(GetActor(), input, Context.ConnectionAborted);

    public Task StartGame()
        => _roomService.StartGameAsync(GetActor(), Context.ConnectionAborted);

    public Task PauseGame()
        => _roomService.PauseGameAsync(GetActor(), Context.ConnectionAborted);

    public Task ResumeGame()
        => _roomService.ResumeGameAsync(GetActor(), Context.ConnectionAborted);

    public Task ResetGame()
        => _roomService.ResetGameAsync(GetActor(), Context.ConnectionAborted);

    public Task ChangeGame(string romId)
        => _roomService.ChangeGameAsync(GetActor(), romId, Context.ConnectionAborted);

    public Task KickPlayer(string targetParticipantId)
        => _roomService.KickPlayerAsync(GetActor(), targetParticipantId, Context.ConnectionAborted);

    public Task PromoteSpectator(string targetParticipantId)
        => _roomService.PromoteSpectatorAsync(GetActor(), targetParticipantId, Context.ConnectionAborted);

    public Task DemotePlayer(string targetParticipantId)
        => _roomService.DemotePlayerAsync(GetActor(), targetParticipantId, Context.ConnectionAborted);

    public Task ReassignSlot(string targetParticipantId, int newSlotIndex)
        => _roomService.ReassignSlotAsync(GetActor(), targetParticipantId, newSlotIndex, Context.ConnectionAborted);

    public Task ReportLatency(int ms)
        => _roomService.UpdateLatencyAsync(GetActor(), ms, Context.ConnectionAborted);

    public Task<long> Ping(long clientTicks) => Task.FromResult(clientTicks);

    public async Task<byte[]?> RequestSaveState()
    {
        var actor = GetActor();
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId)
            ?? throw new HubException("当前连接不在房间中");
        var room = await _roomService.GetRoomInfoAsync(roomId, actor, Context.ConnectionAborted)
            ?? throw new HubException("房间不存在");
        if (string.IsNullOrWhiteSpace(room.RomId)) return null;

        // 联机存档不再落房间私有目录：房主客户端把返回的状态写入房主用户存档目录。
        return await _roomService.GetRoomSaveStateAsync(actor, Context.ConnectionAborted);
    }

    public async Task ApplySaveState(byte[] stateData)
    {
        await _roomService.LoadRoomSaveStateAsync(GetActor(), stateData, Context.ConnectionAborted);
        var roomId = _roomService.FindRoomIdByConnection(Context.ConnectionId);
        if (roomId is not null)
            await Clients.Group(GroupName(roomId)).GameReset();
    }

    public override Task OnConnectedAsync()
    {
        var actor = GetActor();
        _logger.Information("联机连接建立：Connection={ConnectionId} UserId={UserId}",
            Context.ConnectionId, actor.UserId);
        TryAudit(new AuditEvent
        {
            EventType = "room.connected",
            Category = AuditCategory.Room,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ConnectionId = actor.ConnectionId,
            TargetType = "connection",
            TargetId = actor.ConnectionId
        });
        return base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var userName = Context.User?.Identity?.Name;
        await _roomService.MarkDisconnectedAsync(Context.ConnectionId, CancellationToken.None);
        _logger.Information("联机连接断开：Connection={ConnectionId}", Context.ConnectionId);
        TryAudit(new AuditEvent
        {
            EventType = "room.disconnected",
            Category = AuditCategory.Room,
            ActorUserId = userId,
            ActorUserName = userName,
            ConnectionId = Context.ConnectionId,
            TargetType = "connection",
            TargetId = Context.ConnectionId,
            Reason = exception?.Message ?? "连接关闭"
        });
        await base.OnDisconnectedAsync(exception);
    }

    private void TryAudit(AuditEvent auditEvent)
    {
        try { _audit.Write(auditEvent); }
        catch { /* 审计失败不影响连接 */ }
    }

    private MultiplayerActor GetActor()
    {
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var userName = Context.User?.Identity?.Name;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(userName))
        {
            TryAudit(new AuditEvent
            {
                EventType = "auth.ticket_failed",
                Category = "security",
                Outcome = AuditOutcome.Denied,
                Reason = "联机身份无效",
                ConnectionId = Context.ConnectionId,
                TargetType = "connection",
                TargetId = Context.ConnectionId
            });
            throw new HubException("联机身份无效，请重新登录");
        }
        return new MultiplayerActor(userId, userName, Context.ConnectionId);
    }

    private static string GroupName(string roomId) => $"room_{roomId}";

    private static string RoleGroupName(JoinRoomResult result)
    {
        var role = result.Room.Slots
            .FirstOrDefault(p => p.ParticipantId == result.ParticipantId)?.Role;
        return role == PlayerRole.Spectator
            ? $"room_{result.Room.RoomId}_spectators"
            : $"room_{result.Room.RoomId}_players";
    }
}
