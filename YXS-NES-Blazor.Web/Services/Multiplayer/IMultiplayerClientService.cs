using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;

namespace YXS_NES_Blazor.Web.Services.Multiplayer;

public interface IMultiplayerClientService : IAsyncDisposable
{
    event Func<RoomInfo, Task>? RoomUpdated;
    event Func<List<RoomListItem>, Task>? RoomListUpdated;
    event Func<PlayerSlot, Task>? PlayerJoined;
    event Func<string, int, Task>? PlayerLeft;
    event Func<long, Task>? FrameStatsUpdated;
    event Func<string, Task>? HostChanged;
    event Func<string, Task>? Kicked;
    event Func<string, Task>? RoomClosed;
    event Func<Task>? GameStarted;
    event Func<Task>? GamePaused;
    event Func<Task>? GameResumed;
    event Func<Task>? GameReset;
    event Func<ChatMessagePayload, Task>? ChatMessageReceived;
    event Func<string, Task>? Error;

    bool IsConnected { get; }
    string? ParticipantId { get; }
    RoomInfo? CurrentRoom { get; }

    Task EnsureConnectedAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RoomListItem>> GetRoomListAsync(CancellationToken ct = default);
    Task<JoinRoomResult> CreateRoomAsync(CreateRoomRequest request, CancellationToken ct = default);
    Task<JoinRoomResult> JoinRoomAsync(string roomId, string? password = null, CancellationToken ct = default);
    Task LeaveRoomAsync(CancellationToken ct = default);
    Task SendInputAsync(GameInputPayload input, CancellationToken ct = default);
    Task StartGameAsync(CancellationToken ct = default);
    Task PauseGameAsync(CancellationToken ct = default);
    Task ResumeGameAsync(CancellationToken ct = default);
    Task ResetGameAsync(CancellationToken ct = default);
    Task ChangeGameAsync(string romId, CancellationToken ct = default);
    Task KickPlayerAsync(string participantId, CancellationToken ct = default);
    Task PromoteSpectatorAsync(string participantId, CancellationToken ct = default);
    Task DemotePlayerAsync(string participantId, CancellationToken ct = default);
    Task ReassignSlotAsync(string participantId, int newSlotIndex, CancellationToken ct = default);
    Task SendChatAsync(string text, CancellationToken ct = default);
    Task<byte[]?> RequestSaveStateAsync(CancellationToken ct = default);
    Task ApplySaveStateAsync(byte[] stateData, CancellationToken ct = default);
}
