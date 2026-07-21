using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>联机领域命令入口。所有写操作必须携带由 Hub 构造的可信调用者上下文。</summary>
public interface IRoomService
{
    Task<JoinRoomResult> CreateRoomAsync(MultiplayerActor actor, CreateRoomRequest request, CancellationToken ct = default);
    Task<JoinRoomResult> JoinRoomAsync(MultiplayerActor actor, JoinRoomRequest request, CancellationToken ct = default);
    Task LeaveRoomAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task MarkDisconnectedAsync(string connectionId, CancellationToken ct = default);

    IReadOnlyList<RoomListItem> GetRoomList();
    Task<RoomInfo?> GetRoomInfoAsync(string roomId, MultiplayerActor actor, CancellationToken ct = default);
    string? FindRoomIdByConnection(string connectionId);

    Task KickPlayerAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default);
    Task PromoteSpectatorAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default);
    Task DemotePlayerAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default);
    Task ReassignSlotAsync(MultiplayerActor actor, string targetParticipantId, int newSlotIndex, CancellationToken ct = default);
    Task StartGameAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task PauseGameAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task ResumeGameAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task ResetGameAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task ChangeGameAsync(MultiplayerActor actor, string romId, CancellationToken ct = default);

    Task ProcessPlayerInputAsync(MultiplayerActor actor, GameInputPayload input, CancellationToken ct = default);
    Task UpdateLatencyAsync(MultiplayerActor actor, int latencyMs, CancellationToken ct = default);
    Task SendChatMessageAsync(MultiplayerActor actor, string text, CancellationToken ct = default);

    Task<byte[]?> GetRoomSaveStateAsync(MultiplayerActor actor, CancellationToken ct = default);
    Task LoadRoomSaveStateAsync(MultiplayerActor actor, byte[] stateData, CancellationToken ct = default);
}
