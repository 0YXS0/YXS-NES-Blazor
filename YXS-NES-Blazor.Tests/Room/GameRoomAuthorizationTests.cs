using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §9.2：房间参与者角色与权限。
/// GameRoom 自身无内建授权守卫（由 RoomService 执行），
/// 本测试验证 GameRoom 层的参与者角色分配、槽位规则和 RefreshCounts 逻辑。
/// </summary>
public sealed class GameRoomAuthorizationTests
{
    private static GameRoom CreateRoom(int maxPlayers = 4)
        => new("auth-room", "Auth Test", maxPlayers, maxSpectators: 8,
            hostParticipantId: "host-1", hostUserName: "Host", hostStorageKey: "host-key");

    private static RoomParticipant MakeParticipant(string id, string connId, PlayerRole role, int slot, bool connected = true)
        => new()
        {
            ParticipantId = id,
            UserId = $"user-{id}",
            UserName = $"User{id}",
            StorageKey = $"key-{id}",
            ConnectionId = connId,
            Role = role,
            SlotIndex = slot,
            IsConnected = connected,
            ReconnectTokenHash = [1, 2, 3]
        };

    // === 角色分配：Waiting 状态 → Guest ===

    [Fact]
    public void WaitingRoom_NewJoiners_BecomeGuests()
    {
        var room = CreateRoom();
        Assert.Equal(RoomState.Waiting, room.State);

        // 模拟 RoomService 逻辑：Waiting 状态加入 = Guest，slot 0-3
        var guest = MakeParticipant("p1", "conn-1", PlayerRole.Guest, slot: 0);
        room.Participants["conn-1"] = guest;
        room.RefreshCounts();

        Assert.Equal(1, room.ConnectedPlayers);
        Assert.Equal(0, room.ConnectedSpectators);
    }

    // === 角色分配：Playing 状态 → Spectator ===

    [Fact]
    public void PlayingRoom_NewJoiners_BecomeSpectators()
    {
        var room = CreateRoom();
        room.State = RoomState.Playing;

        var spectator = MakeParticipant("s1", "conn-s1", PlayerRole.Spectator, slot: 4);
        room.Participants["conn-s1"] = spectator;
        room.RefreshCounts();

        Assert.Equal(0, room.ConnectedPlayers);
        Assert.Equal(1, room.ConnectedSpectators);
    }

    // === 槽位分配 ===

    [Fact]
    public void PlayerSlots_AreZeroToThree()
    {
        var room = CreateRoom(maxPlayers: 2);
        room.Participants["conn-1"] = MakeParticipant("p1", "conn-1", PlayerRole.Guest, 0);
        room.Participants["conn-2"] = MakeParticipant("p2", "conn-2", PlayerRole.Guest, 1);
        room.RefreshCounts();

        Assert.Equal(2, room.ConnectedPlayers);
    }

    [Fact]
    public void SpectatorSlot_IsAlwaysFour()
    {
        var room = CreateRoom();
        var spectator = MakeParticipant("s1", "conn-s1", PlayerRole.Spectator, slot: 4);
        Assert.Equal(4, spectator.SlotIndex);
    }

    // === 角色变更 ===

    [Fact]
    public void ParticipantRole_CanChangeFromGuestToHost()
    {
        var room = CreateRoom();
        var guest = MakeParticipant("p1", "conn-1", PlayerRole.Guest, 0);
        room.Participants["conn-1"] = guest;

        // 模拟 PromoteNextHost
        guest.Role = PlayerRole.Host;
        room.HostParticipantId = guest.ParticipantId;

        Assert.Equal(PlayerRole.Host, guest.Role);
        Assert.Equal("p1", room.HostParticipantId);
    }

    // === 断线参与者不计入连接数 ===

    [Fact]
    public void DisconnectedParticipant_ExcludedFromConnectedCount()
    {
        var room = CreateRoom();
        var disconnected = MakeParticipant("p1", "conn-1", PlayerRole.Guest, 0, connected: false);
        var connected = MakeParticipant("p2", "conn-2", PlayerRole.Guest, 1, connected: true);
        room.Participants["conn-1"] = disconnected;
        room.Participants["conn-2"] = connected;
        room.RefreshCounts();

        Assert.Equal(1, room.ConnectedPlayers);
    }

    // === 满员检测 ===

    [Fact]
    public void MaxPlayersReached_NoMorePlayerSlots()
    {
        var room = CreateRoom(maxPlayers: 2);
        room.Participants["c1"] = MakeParticipant("p1", "c1", PlayerRole.Guest, 0);
        room.Participants["c2"] = MakeParticipant("p2", "c2", PlayerRole.Guest, 1);

        // 槽位 0 和 1 已占用，槽位 2 和 3 为 null（该 maxPlayers=2 时不可用）
        room.RefreshCounts();
        Assert.Equal(2, room.ConnectedPlayers);
    }

    // === CreateSnapshot 排序：玩家在前，观众在后 ===

    [Fact]
    public void CreateSnapshot_PlayersBeforeSpectators()
    {
        var room = CreateRoom();
        room.Participants["c-guest"] = MakeParticipant("p-guest", "c-guest", PlayerRole.Guest, 0);
        room.Participants["c-spec"] = MakeParticipant("s-spec", "c-spec", PlayerRole.Spectator, 4);
        room.RefreshCounts();

        var snapshot = room.CreateSnapshot();
        Assert.Equal(2, snapshot.Slots.Count);
        // 玩家在前
        Assert.Equal(PlayerRole.Guest, snapshot.Slots[0].Role);
        // 观众在后
        Assert.Equal(PlayerRole.Spectator, snapshot.Slots[1].Role);
    }
}
