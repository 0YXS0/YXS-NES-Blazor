using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §9.2：房间参与者管理与授权。
/// GameRoom 可直接操作 Participants Dictionary 和 InputStates 数组。
/// </summary>
public sealed class GameRoomParticipantTests
{
    private static GameRoom CreateRoom(int maxPlayers = 4)
        => new("test-room", "Test", maxPlayers, maxSpectators: 8,
            hostParticipantId: "host-1", hostUserName: "Host", hostStorageKey: "host-key");

    private static RoomParticipant MakeParticipant(string id, PlayerRole role, int slot)
        => new()
        {
            ParticipantId = id,
            UserId = $"user-{id}",
            UserName = $"User{id}",
            StorageKey = $"key-{id}",
            ConnectionId = $"conn-{id}",
            Role = role,
            SlotIndex = slot,
            IsConnected = true,
            ReconnectTokenHash = [1, 2, 3]
        };

    // === 参与者管理 ===

    [Fact]
    public void AddParticipant_AppearsInDictionary()
    {
        var room = CreateRoom();
        var p = MakeParticipant("p1", PlayerRole.Guest, slot: 0);
        room.Participants["conn-p1"] = p;

        Assert.Single(room.Participants);
        Assert.Same(p, room.Participants["conn-p1"]);
    }

    [Fact]
    public void RemoveParticipant_ClearsFromDictionary()
    {
        var room = CreateRoom();
        room.Participants["conn-p1"] = MakeParticipant("p1", PlayerRole.Guest, 0);
        room.Participants.TryRemove("conn-p1", out _);

        Assert.Empty(room.Participants);
    }

    // === CreateSnapshot 反映参与者 ===

    [Fact]
    public void CreateSnapshot_WithParticipants_IncludesSlots()
    {
        var room = CreateRoom();
        room.Participants["conn-p1"] = MakeParticipant("p1", PlayerRole.Guest, 0);
        room.Participants["conn-p2"] = MakeParticipant("p2", PlayerRole.Guest, 1);
        room.RefreshCounts();

        var snapshot = room.CreateSnapshot();
        Assert.Equal(2, snapshot.Slots.Count);
        Assert.Equal(2, snapshot.CurrentPlayers);
    }

    [Fact]
    public void CreateSnapshot_Spectators_CountedSeparately()
    {
        var room = CreateRoom();
        room.Participants["conn-s1"] = MakeParticipant("s1", PlayerRole.Spectator, 4);
        room.RefreshCounts();

        var snapshot = room.CreateSnapshot();
        Assert.Equal(1, snapshot.CurrentSpectators);
        Assert.Equal(0, snapshot.CurrentPlayers);
    }

    // === RefreshCounts ===

    [Fact]
    public void RefreshCounts_DisconnectedParticipants_NotCountedAsConnected()
    {
        var room = CreateRoom();
        var p = MakeParticipant("p1", PlayerRole.Guest, 0);
        p.IsConnected = false;
        room.Participants["conn-p1"] = p;
        room.RefreshCounts();

        Assert.Equal(0, room.ConnectedPlayers);
    }

    [Fact]
    public void RefreshCounts_MixedRoles_CountsCorrectly()
    {
        var room = CreateRoom(maxPlayers: 4);
        room.Participants["c1"] = MakeParticipant("p1", PlayerRole.Host, 0);
        room.Participants["c2"] = MakeParticipant("p2", PlayerRole.Guest, 1);
        room.Participants["c3"] = MakeParticipant("p3", PlayerRole.Spectator, 4);
        room.RefreshCounts();

        Assert.Equal(2, room.ConnectedPlayers);
        Assert.Equal(1, room.ConnectedSpectators);
    }

    // === CollectInputs ===

    [Fact]
    public void CollectInputs_EmptyInputStates_ReturnsDefault()
    {
        var room = CreateRoom();
        var result = room.CollectInputs();
        Assert.False(result.valid);
    }

    [Fact]
    public void CollectInputs_PacksPlayerInputs()
    {
        var room = CreateRoom();
        // ButtonFlags 是 public field，可直接设置
        room.InputStates[0].ButtonFlags = (uint)(
            VirtualNes.Core.EnumButtonType.A | VirtualNes.Core.EnumButtonType.RIGHT);

        var result = room.CollectInputs();
        Assert.True(result.valid);
        Assert.True(result.HasButton(0, VirtualNes.Core.EnumButtonType.A));
        Assert.True(result.HasButton(0, VirtualNes.Core.EnumButtonType.RIGHT));
    }

    // === Host 迁移 ===

    [Fact]
    public void SetHostParticipantId_ChangesHost()
    {
        var room = CreateRoom();
        room.HostParticipantId = "new-host";
        Assert.Equal("new-host", room.HostParticipantId);
    }

    [Fact]
    public async Task HostChange_ReflectedInSnapshot()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(1000);

        await room.EnqueueAsync(() =>
        {
            room.HostParticipantId = "promoted-guest";
            room.HostUserName = "promoted-user"; // 房主迁移同时更新存档归属
        }, cts.Token);

        var snapshot = room.CreateSnapshot();
        Assert.Equal("promoted-guest", snapshot.HostParticipantId);
        Assert.Equal("promoted-user", snapshot.HostUserName);
    }

    // === ReconnectToken 已由 GameRoomActorTests 覆盖，此处补充过期逻辑 ===

    [Fact]
    public void ReconnectToken_Expired_IsRejected()
    {
        var (token, hash) = RoomParticipant.CreateReconnectToken();
        var participant = MakeParticipant("p1", PlayerRole.Guest, 0);
        participant.ReconnectTokenHash = hash;
        participant.ReconnectExpiresAt = DateTime.UtcNow.AddHours(-1); // 1 小时前过期

        Assert.False(participant.VerifyReconnectToken(token));
    }

    [Fact]
    public void ReconnectToken_NotYetExpired_IsAccepted()
    {
        var (token, hash) = RoomParticipant.CreateReconnectToken();
        var participant = MakeParticipant("p1", PlayerRole.Guest, 0);
        participant.ReconnectTokenHash = hash;
        participant.ReconnectExpiresAt = DateTime.UtcNow.AddHours(1);

        Assert.True(participant.VerifyReconnectToken(token));
    }
}
