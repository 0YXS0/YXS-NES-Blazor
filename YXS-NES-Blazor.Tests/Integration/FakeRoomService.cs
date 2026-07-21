using System.Collections.Concurrent;
using System.Security.Cryptography;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Integration;

/// <summary>
/// 测试用内存 Fake IRoomService。支持密码验证、重连令牌、断线追踪。
/// </summary>
public sealed class FakeRoomService : IRoomService
{
    private readonly ConcurrentDictionary<string, RoomEntry> _rooms = new();
    private readonly ConcurrentDictionary<string, string> _connToRoom = new();

    private sealed class RoomEntry
    {
        public RoomInfo Info = new();
        public string? PasswordHash;
        public readonly ConcurrentDictionary<string, ParticipantInfo> Participants = new();
        public int PlayerCount => Participants.Values.Count(p => p.Role != PlayerRole.Spectator);
    }

    private sealed class ParticipantInfo
    {
        public string ParticipantId = "";
        public string UserName = "";
        public string ConnectionId = "";
        public PlayerRole Role = PlayerRole.Guest;
        public bool IsConnected = true;
        public string? ReconnectToken;
        public DateTime DisconnectedAt;
    }

    private static string HashPassword(string pw)
        => Convert.ToHexString(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(pw + ":test-salt")));

    public Task<JoinRoomResult> CreateRoomAsync(MultiplayerActor actor, CreateRoomRequest request, CancellationToken ct = default)
    {
        var roomId = Guid.NewGuid().ToString("N")[..8];
        var entry = new RoomEntry
        {
            Info = new RoomInfo
            {
                RoomId = roomId, RoomName = request.RoomName, MaxPlayers = request.MaxPlayers,
                IsPrivate = request.IsPrivate, State = RoomState.Waiting,
                HostParticipantId = "host-" + roomId, CreatedAt = DateTime.UtcNow
            },
            PasswordHash = request.IsPrivate ? HashPassword(request.Password ?? "") : null
        };

        var token = Guid.NewGuid().ToString("N");
        entry.Participants[actor.ConnectionId] = new ParticipantInfo
        {
            ParticipantId = "host-" + roomId, UserName = actor.UserName,
            ConnectionId = actor.ConnectionId, Role = PlayerRole.Host, ReconnectToken = token
        };
        _rooms[roomId] = entry;
        _connToRoom[actor.ConnectionId] = roomId;
        entry.Info.CurrentPlayers = entry.PlayerCount;

        return Task.FromResult(new JoinRoomResult
        {
            Room = entry.Info, ParticipantId = "host-" + roomId,
            ReconnectToken = token, ReconnectExpiresAt = DateTime.UtcNow.AddHours(12)
        });
    }

    public Task<JoinRoomResult> JoinRoomAsync(MultiplayerActor actor, JoinRoomRequest request, CancellationToken ct = default)
    {
        if (!_rooms.TryGetValue(request.RoomId, out var entry))
            return Task.FromResult(new JoinRoomResult());

        // 重连路径
        if (request.ReconnectToken != null)
        {
            var existing = entry.Participants.Values
                .FirstOrDefault(p => p.ReconnectToken == request.ReconnectToken);
            if (existing != null && existing.IsConnected == false)
            {
                // 30 秒宽限期
                if ((DateTime.UtcNow - existing.DisconnectedAt).TotalSeconds < 30)
                {
                    existing.IsConnected = true;
                    existing.ConnectionId = actor.ConnectionId;
                    _connToRoom[actor.ConnectionId] = request.RoomId;
                    entry.Info.CurrentPlayers = entry.PlayerCount;
                    return Task.FromResult(new JoinRoomResult
                    {
                        Room = entry.Info, ParticipantId = existing.ParticipantId,
                        ReconnectToken = existing.ReconnectToken!,
                        ReconnectExpiresAt = DateTime.UtcNow.AddHours(12)
                    });
                }
            }
        }

        // 密码验证
        if (entry.PasswordHash != null && HashPassword(request.Password ?? "") != entry.PasswordHash)
            return Task.FromResult(new JoinRoomResult());

        // 新加入
        var pid = "guest-" + request.RoomId + "-" + Guid.NewGuid().ToString("N")[..4];
        var token = Guid.NewGuid().ToString("N");
        var role = entry.Info.State == RoomState.Waiting ? PlayerRole.Guest : PlayerRole.Spectator;
        entry.Participants[actor.ConnectionId] = new ParticipantInfo
        {
            ParticipantId = pid, UserName = actor.UserName,
            ConnectionId = actor.ConnectionId, Role = role, ReconnectToken = token
        };
        _connToRoom[actor.ConnectionId] = request.RoomId;
        entry.Info.CurrentPlayers = entry.PlayerCount;
        entry.Info.CurrentSpectators = entry.Participants.Values.Count(p => p.Role == PlayerRole.Spectator);

        return Task.FromResult(new JoinRoomResult
        {
            Room = entry.Info, ParticipantId = pid,
            ReconnectToken = token, ReconnectExpiresAt = DateTime.UtcNow.AddHours(12)
        });
    }

    public Task LeaveRoomAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (_connToRoom.TryRemove(actor.ConnectionId, out var roomId) && _rooms.TryGetValue(roomId, out var entry))
        {
            entry.Participants.TryRemove(actor.ConnectionId, out _);
            entry.Info.CurrentPlayers = entry.PlayerCount;
            entry.Info.CurrentSpectators = entry.Participants.Values.Count(p => p.Role == PlayerRole.Spectator);
        }
        return Task.CompletedTask;
    }

    public Task MarkDisconnectedAsync(string connectionId, CancellationToken ct = default)
    {
        if (_connToRoom.TryGetValue(connectionId, out var roomId) && _rooms.TryGetValue(roomId, out var entry))
        {
            if (entry.Participants.TryGetValue(connectionId, out var p))
            {
                p.IsConnected = false;
                p.DisconnectedAt = DateTime.UtcNow;
            }
        }
        return Task.CompletedTask;
    }

    public IReadOnlyList<RoomListItem> GetRoomList()
        => _rooms.Values.Where(e => e.Info.State != RoomState.Closed)
            .Select(e => new RoomListItem
            {
                RoomId = e.Info.RoomId, RoomName = e.Info.RoomName,
                MaxPlayers = e.Info.MaxPlayers, Players = e.PlayerCount,
                HasPassword = e.PasswordHash != null,
                IsPlaying = e.Info.State == RoomState.Playing
            }).ToList();

    public Task<RoomInfo?> GetRoomInfoAsync(string roomId, MultiplayerActor actor, CancellationToken ct = default)
        => Task.FromResult(_rooms.TryGetValue(roomId, out var e) ? e.Info : null)!;

    public string? FindRoomIdByConnection(string connectionId)
        => _connToRoom.TryGetValue(connectionId, out var roomId) ? roomId : null;

    public Task SendChatMessageAsync(MultiplayerActor actor, string text, CancellationToken ct = default)
        => Task.CompletedTask;

    // === 安全空实现 ===
    public Task ReassignSlotAsync(MultiplayerActor actor, string targetParticipantId, int newSlotIndex, CancellationToken ct = default) => Task.CompletedTask;
    public Task KickPlayerAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default) => Task.CompletedTask;
    public Task PromoteSpectatorAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default) => Task.CompletedTask;
    public Task DemotePlayerAsync(MultiplayerActor actor, string targetParticipantId, CancellationToken ct = default) => Task.CompletedTask;
    public Task StartGameAsync(MultiplayerActor actor, CancellationToken ct = default) => Task.CompletedTask;
    public Task PauseGameAsync(MultiplayerActor actor, CancellationToken ct = default) => Task.CompletedTask;
    public Task ResumeGameAsync(MultiplayerActor actor, CancellationToken ct = default) => Task.CompletedTask;
    public Task ResetGameAsync(MultiplayerActor actor, CancellationToken ct = default) => Task.CompletedTask;
    public Task ChangeGameAsync(MultiplayerActor actor, string romId, CancellationToken ct = default) => Task.CompletedTask;
    public Task ProcessPlayerInputAsync(MultiplayerActor actor, GameInputPayload input, CancellationToken ct = default) => Task.CompletedTask;
    public Task UpdateLatencyAsync(MultiplayerActor actor, int latencyMs, CancellationToken ct = default) => Task.CompletedTask;
    public Task<byte[]?> GetRoomSaveStateAsync(MultiplayerActor actor, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
    public Task LoadRoomSaveStateAsync(MultiplayerActor actor, byte[] stateData, CancellationToken ct = default) => Task.CompletedTask;
}
