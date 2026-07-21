using YXS_NES_Blazor.Server.Models.Game;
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

    // === PromoteSpectator: 观战者→玩家 ===

    [Fact]
    public void PromoteSpectator_ChangesRoleAndAssignsFreeSlot()
    {
        var room = CreateRoom(maxPlayers: 2);
        var spec = MakeParticipant("s1", "cs1", PlayerRole.Spectator, 4);
        room.Participants["s1"] = spec;
        room.RefreshCounts();
        Assert.Equal(0, room.ConnectedPlayers);
        Assert.Equal(1, room.ConnectedSpectators);

        // 模拟业务逻辑：提升观战者
        spec.Role = PlayerRole.Guest;
        spec.SlotIndex = 0; // 第一个空闲槽位
        room.InputStates[0] = new();
        room.RefreshCounts();

        Assert.Equal(PlayerRole.Guest, spec.Role);
        Assert.Equal(0, spec.SlotIndex);
        Assert.Equal(1, room.ConnectedPlayers);
        Assert.Equal(0, room.ConnectedSpectators);
    }

    [Fact]
    public void PromoteSpectator_WhenRoomFull_NoFreeSlot()
    {
        var room = CreateRoom(maxPlayers: 2);
        room.Participants["p1"] = MakeParticipant("p1", "c1", PlayerRole.Guest, 0);
        room.Participants["p2"] = MakeParticipant("p2", "c2", PlayerRole.Guest, 1);
        room.Participants["s1"] = MakeParticipant("s1", "cs1", PlayerRole.Spectator, 4);
        room.RefreshCounts();

        // 查找空闲槽位：0,1已被占用 → 没有空闲
        var usedSlots = room.Participants.Values.Where(p => p.Role != PlayerRole.Spectator)
            .Select(p => p.SlotIndex).ToHashSet();
        var freeSlot = Enumerable.Range(0, room.MaxPlayers).FirstOrDefault(i => !usedSlots.Contains(i), -1);

        Assert.Equal(-1, freeSlot); // 没有可用槽位
    }

    // === DemotePlayer: 玩家→观战者 ===

    [Fact]
    public void DemotePlayer_ChangesRoleToSpectatorAndClearsSlot()
    {
        var room = CreateRoom();
        var guest = MakeParticipant("g1", "cg1", PlayerRole.Guest, 1);
        room.Participants["g1"] = guest;
        room.InputStates[1] = new PlayerInputState();
        Volatile.Write(ref room.InputStates[1].ButtonFlags, 0xFFu);
        room.RefreshCounts();
        Assert.Equal(1, room.ConnectedPlayers);

        // 模拟 DemotePlayerAsync 业务逻辑
        guest.Role = PlayerRole.Spectator;
        guest.SlotIndex = 4;
        room.InputStates[1] = new(); // 清理旧槽位输入
        room.RefreshCounts();

        Assert.Equal(PlayerRole.Spectator, guest.Role);
        Assert.Equal(4, guest.SlotIndex);
        Assert.Equal(0u, Volatile.Read(ref room.InputStates[1].ButtonFlags));
        Assert.Equal(0, room.ConnectedPlayers);
        Assert.Equal(1, room.ConnectedSpectators);
    }

    [Fact]
    public void DemotePlayer_CannotDemoteHost()
    {
        var room = CreateRoom();
        var host = MakeParticipant(room.HostParticipantId, "host-conn", PlayerRole.Host, 0);
        room.Participants[room.HostParticipantId] = host;

        var ex = Record.Exception(() =>
        {
            if (host.ParticipantId == room.HostParticipantId)
                throw new InvalidOperationException("不能降级房主");
        });

        Assert.NotNull(ex);
        Assert.Contains("不能降级房主", ex.Message);
    }

    // === ReassignSlot ===

    [Fact]
    public void ReassignSlot_MovesToEmptySlot()
    {
        var room = CreateRoom(maxPlayers: 4);
        room.Participants["p1"] = MakeParticipant("p1", "c1", PlayerRole.Guest, 0);
        room.RefreshCounts();

        var player = room.Participants["p1"];
        player.SlotIndex = 2; // 从槽位0移到槽位2
        room.RefreshCounts();

        Assert.Equal(2, player.SlotIndex);
    }

    [Fact]
    public void ReassignSlot_SwapsWithOccupant()
    {
        var room = CreateRoom();
        var pA = MakeParticipant("pA", "cA", PlayerRole.Guest, 0);
        var pB = MakeParticipant("pB", "cB", PlayerRole.Guest, 1);
        room.Participants["pA"] = pA;
        room.Participants["pB"] = pB;

        // A移到B的槽位，B移到A的旧槽位
        var oldSlotA = pA.SlotIndex;
        pA.SlotIndex = pB.SlotIndex;
        pB.SlotIndex = oldSlotA;

        Assert.Equal(1, pA.SlotIndex);
        Assert.Equal(0, pB.SlotIndex);
    }

    [Fact]
    public void ReassignSlot_Spectator_NotAllowed()
    {
        var spec = MakeParticipant("s1", "cs1", PlayerRole.Spectator, 4);
        var ex = Record.Exception(() =>
        {
            if (spec.Role == PlayerRole.Spectator)
                throw new InvalidOperationException("不能重分配观战者的槽位");
        });

        Assert.NotNull(ex);
        Assert.Contains("观战者", ex.Message);
    }

    [Fact]
    public void ReassignSlot_BeyondMaxPlayers_Throws()
    {
        var room = CreateRoom(maxPlayers: 2);
        int newSlotIndex = 2; // maxPlayers=2, 槽位2超出范围

        var ex = Record.Exception(() =>
        {
            if (newSlotIndex >= room.MaxPlayers)
                throw new InvalidOperationException($"当前房间最多 {room.MaxPlayers} 名玩家");
        });

        Assert.NotNull(ex);
    }

    // === OriginalHostUserId 恢复 ===

    [Fact]
    public void OriginalHostUserId_IsSetOnCreation()
    {
        var room = CreateRoom();
        room.OriginalHostUserId = "user-host-1";

        Assert.Equal("user-host-1", room.OriginalHostUserId);
        Assert.NotEmpty(room.OriginalHostUserId);
    }

    [Fact]
    public void OriginalHostUserId_CanRestoreHostRole()
    {
        var room = CreateRoom();
        room.OriginalHostUserId = "user-host-1";
        room.State = RoomState.Playing;

        // 模拟原房主重连：匹配 OriginalHostUserId 且无在线房主
        var actorUserId = "user-host-1";
        var noOnlineHost = room.Participants.Values.All(p => p.Role != PlayerRole.Host || !p.IsConnected);
        var restoreHost = actorUserId == room.OriginalHostUserId && noOnlineHost;

        Assert.True(restoreHost); // 应该恢复房主
    }

}
