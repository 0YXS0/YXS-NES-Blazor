using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// RoomService 领域命令测试。此前只有 GameRoom 单测与 FakeRoomService 集成测试，
/// 真实 RoomService 覆盖率接近 0；本文件覆盖建房/加入前置条件、房主权限、
/// 开始游戏、暂停/恢复幂等（1.1.3 修复的回归）与离开房间。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class RoomServiceTests : IAsyncDisposable
{
    private const string RomId = "rom-room-service";

    private readonly FakeRomStorage _romStorage;
    private readonly StubInstanceManager _instances;
    private readonly FakeHubContext _hub = new();
    private readonly RecordingAuditLogger _audit = new();
    private readonly RoomService _service;

    private readonly MultiplayerActor _host = new("user-host", "HostUser", "conn-host");
    private readonly MultiplayerActor _guest = new("user-guest", "GuestUser", "conn-guest");

    public RoomServiceTests(NesCoreFixture fixture)
    {
        _romStorage = new FakeRomStorage();
        _romStorage.AddRom(RomId, TestRomFactory.BuildNrom(batteryBacked: false));
        _instances = new StubInstanceManager(fixture, _romStorage);
        _service = new RoomService(_hub, _instances, _romStorage, _audit, NullLogger<RoomService>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _instances.Dispose();
    }

    private Task<JoinRoomResult> CreateAsync(MultiplayerActor actor, string name = "测试房", string? romId = RomId, int maxPlayers = 4)
        => _service.CreateRoomAsync(actor, new CreateRoomRequest
        {
            RoomName = name,
            MaxPlayers = maxPlayers,
            RomId = romId
        });

    private Task JoinAsync(MultiplayerActor actor, string roomId)
        => _service.JoinRoomAsync(actor, new JoinRoomRequest { RoomId = roomId });

    private async Task<string> StartGameAsync()
    {
        var roomId = (await CreateAsync(_host)).Room.RoomId;
        await JoinAsync(_guest, roomId);
        await _service.StartGameAsync(_host);
        return roomId;
    }

    // === 建房 ===

    [Fact]
    public async Task CreateRoom_RegistersHostAndWaitsForPlayers()
    {
        var result = await CreateAsync(_host);

        Assert.NotEmpty(result.Room.RoomId);
        Assert.Equal(_host.UserName, result.Room.HostUserName);
        Assert.Equal(RoomState.Waiting, result.Room.State);

        var info = await _service.GetRoomInfoAsync(result.Room.RoomId, _host);
        Assert.NotNull(info);
        Assert.Equal(1, info!.CurrentPlayers);
    }

    [Fact]
    public async Task CreateRoom_DefaultUser_Throws()
    {
        var defaultUser = new MultiplayerActor("user-default", "Default", "conn-default");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateAsync(defaultUser));

        Assert.Contains("Default 用户不可联机", ex.Message);
    }

    // === 审计事件 ===

    [Fact]
    public async Task CreateRoom_WritesAuditEventWithActorAndRoomName()
    {
        var result = await CreateAsync(_host, "审计房");

        var evt = _audit.Snapshot().Single(e => e.EventType == "room.created");
        Assert.Equal("HostUser", evt.ActorUserName);
        Assert.Equal(result.Room.RoomId, evt.RoomId);
        Assert.Equal("审计房", evt.RoomName);
        Assert.Equal(AuditOutcome.Success, evt.Outcome);
    }

    [Fact]
    public async Task JoinRoom_WritesAuditEventWithGuestRoleAndSlot()
    {
        var roomId = (await CreateAsync(_host)).Room.RoomId;

        await JoinAsync(_guest, roomId);

        var evt = _audit.Snapshot().Single(e => e.EventType == "room.joined");
        Assert.Equal("GuestUser", evt.ActorUserName);
        Assert.Equal("Guest", evt.ActorRole);
        Assert.Equal(1, evt.SlotIndex);
        Assert.Equal(roomId, evt.RoomId);
    }

    [Fact]
    public async Task JoinRoom_Failure_WritesFailureAudit()
    {
        var roomId = (await CreateAsync(_host, maxPlayers: 2)).Room.RoomId;
        await JoinAsync(_guest, roomId);
        await _service.MarkDisconnectedAsync(_guest.ConnectionId);

        var outsider = new MultiplayerActor("user-outsider", "Outsider", "conn-outsider");
        await Assert.ThrowsAsync<InvalidOperationException>(() => JoinAsync(outsider, roomId));

        var evt = _audit.Snapshot().Single(e => e.EventType == "room.join_failed");
        Assert.Equal(AuditOutcome.Failure, evt.Outcome);
        Assert.Contains("房间已满", evt.Reason);
    }

    [Fact]
    public async Task LeaveRoom_WritesAuditEvent()
    {
        var roomId = (await CreateAsync(_host)).Room.RoomId;
        await JoinAsync(_guest, roomId);

        await _service.LeaveRoomAsync(_guest);

        var evt = _audit.Snapshot().Single(e => e.EventType == "room.left");
        Assert.Equal("GuestUser", evt.ActorUserName);
        Assert.Equal(roomId, evt.RoomId);
    }

    // === 开始游戏前置条件 ===

    [Fact]
    public async Task StartGame_WithSinglePlayer_Throws()
    {
        await CreateAsync(_host);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.StartGameAsync(_host));

        Assert.Contains("至少需要 2 名玩家", ex.Message);
    }

    [Fact]
    public async Task StartGame_WithoutRom_Throws()
    {
        var roomId = (await CreateAsync(_host, romId: null)).Room.RoomId;
        await JoinAsync(_guest, roomId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.StartGameAsync(_host));

        Assert.Contains("未选择 ROM", ex.Message);
    }

    // === 暂停 / 恢复（1.1.3 幂等修复的回归） ===

    [Fact]
    public async Task Pause_WhenNotPlaying_Throws()
    {
        await CreateAsync(_host);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.PauseGameAsync(_host));

        Assert.Contains("游戏当前未运行", ex.Message);
    }

    [Fact]
    public async Task Pause_ByNonHost_Throws()
    {
        var roomId = (await CreateAsync(_host)).Room.RoomId;
        await JoinAsync(_guest, roomId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.PauseGameAsync(_guest));

        Assert.Contains("仅房主", ex.Message);
    }

    [Fact]
    public async Task PauseTwice_IsIdempotent_AndBroadcastsOnce()
    {
        var roomId = await StartGameAsync();

        await _service.PauseGameAsync(_host);
        await _service.PauseGameAsync(_host); // 重复暂停：不抛异常

        Assert.Equal(1, _hub.Client.GamePausedCount);
        var info = await _service.GetRoomInfoAsync(roomId, _host);
        Assert.Equal(RoomState.Paused, info!.State);
    }

    [Fact]
    public async Task ResumeTwice_IsIdempotent_AndBroadcastsOnce()
    {
        var roomId = await StartGameAsync();
        await _service.PauseGameAsync(_host);

        await _service.ResumeGameAsync(_host);
        await _service.ResumeGameAsync(_host); // 重复恢复：不抛异常

        Assert.Equal(1, _hub.Client.GameResumedCount);
        var info = await _service.GetRoomInfoAsync(roomId, _host);
        Assert.Equal(RoomState.Playing, info!.State);
    }

    [Fact]
    public async Task Resume_WhenNotPaused_Throws()
    {
        await CreateAsync(_host);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.ResumeGameAsync(_host));

        Assert.Contains("游戏当前未运行", ex.Message);
    }

    // === 加入 / 离开 ===

    [Fact]
    public async Task JoinUnknownRoom_Throws()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => JoinAsync(_guest, "000000"));

        Assert.Contains("房间不存在", ex.Message);
    }

    [Fact]
    public async Task JoinAnotherRoom_WhenAlreadyInRoom_Throws()
    {
        await CreateAsync(_host, "房间A");
        var other = await CreateAsync(_guest, "房间B");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => JoinAsync(_host, other.Room.RoomId));

        Assert.Contains("当前用户已在另一个房间中", ex.Message);
    }

    [Fact]
    public async Task JoinRoom_WhenAllSlotsHeldByDisconnectedParticipants_ReturnsRoomFull()
    {
        // 回归：房主在线、访客已断线但仍占槽位时，第三个用户加入应得到“房间已满”，
        // 而不是 LINQ 的 "Sequence contains no matching element"。
        var roomId = (await CreateAsync(_host, maxPlayers: 2)).Room.RoomId;
        await JoinAsync(_guest, roomId);
        await _service.MarkDisconnectedAsync(_guest.ConnectionId);

        var outsider = new MultiplayerActor("user-outsider", "Outsider", "conn-outsider");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => JoinAsync(outsider, roomId));

        Assert.Contains("房间已满", ex.Message);
        Assert.DoesNotContain("Sequence contains", ex.Message);
    }

    [Fact]
    public async Task Rejoin_WithValidToken_AfterDisconnect_KeepsParticipant()
    {
        var roomId = (await CreateAsync(_host, maxPlayers: 2)).Room.RoomId;
        var first = await _service.JoinRoomAsync(_guest, new JoinRoomRequest { RoomId = roomId });
        await _service.MarkDisconnectedAsync(_guest.ConnectionId);

        var rejoined = await _service.JoinRoomAsync(_guest, new JoinRoomRequest
        {
            RoomId = roomId,
            ReconnectToken = first.ReconnectToken
        });

        Assert.Equal(first.ParticipantId, rejoined.ParticipantId);
    }

    [Fact]
    public async Task Rejoin_WithInvalidToken_AfterDisconnect_ReturnsRoomFull()
    {
        var roomId = (await CreateAsync(_host, maxPlayers: 2)).Room.RoomId;
        await JoinAsync(_guest, roomId);
        await _service.MarkDisconnectedAsync(_guest.ConnectionId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.JoinRoomAsync(_guest, new JoinRoomRequest
            {
                RoomId = roomId,
                ReconnectToken = "invalid-token"
            }));

        Assert.Contains("房间已满", ex.Message);
    }

    [Fact]
    public async Task LeaveRoom_WhenHostAlone_RemovesRoom()
    {
        var roomId = (await CreateAsync(_host)).Room.RoomId;

        await _service.LeaveRoomAsync(_host);

        var info = await _service.GetRoomInfoAsync(roomId, _host);
        Assert.Null(info);
    }

    // === 测试替身 ===

    /// <summary>用真实 NESRunner（测试 ROM）替代 NESInstanceManager，避免构造完整 SupporterImpl。</summary>
    private sealed class StubInstanceManager : INESInstanceManager, IDisposable
    {
        private readonly NesCoreFixture _fixture;
        private readonly FakeRomStorage _romStorage;
        private readonly Dictionary<string, NESRunner> _runners = new(StringComparer.Ordinal);

        public StubInstanceManager(NesCoreFixture fixture, FakeRomStorage romStorage)
        {
            _fixture = fixture;
            _romStorage = romStorage;
        }

        public int ActiveCount => _runners.Count;

        public NESRunner? Get(string roomId)
            => _runners.TryGetValue(roomId, out var runner) ? runner : null;

        public async Task<NESRunner?> CreateAsync(string roomId, string romId, bool fourPlayer = true)
        {
            var romBytes = _romStorage.GetRomBytes(romId);
            if (romBytes is null) return null;

            var runner = new NESRunner(
                NullLogger<NESRunner>.Instance,
                _fixture.Supporter,
                instanceTag: $"Room {roomId}",
                logCategory: "Multiplayer");
            var (success, _) = await runner.CreateAsync(
                romBytes, fourPlayer, _romStorage.ParseRomHeader(romId), romId);
            if (!success)
            {
                runner.Dispose();
                return null;
            }

            _runners[roomId] = runner;
            return runner;
        }

        public void Destroy(string roomId)
        {
            if (_runners.Remove(roomId, out var runner))
                runner.Dispose();
        }

        public void Dispose()
        {
            foreach (var runner in _runners.Values)
                runner.Dispose();
            _runners.Clear();
        }
    }

    private sealed class FakeHubContext : IHubContext<MultiplayerHub, IMultiplayerClient>
    {
        public FakeHubContext() => Clients = new FakeHubClients(Client);

        public FakeClient Client { get; } = new();
        public IHubClients<IMultiplayerClient> Clients { get; }
        public IGroupManager Groups { get; } = new FakeGroupManager();
    }

    private sealed class FakeHubClients : IHubClients<IMultiplayerClient>
    {
        private readonly IMultiplayerClient _client;

        public FakeHubClients(IMultiplayerClient client) => _client = client;

        public IMultiplayerClient All => _client;
        public IMultiplayerClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => _client;
        public IMultiplayerClient Client(string connectionId) => _client;
        public IMultiplayerClient Clients(IReadOnlyList<string> connectionIds) => _client;
        public IMultiplayerClient Group(string groupName) => _client;
        public IMultiplayerClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _client;
        public IMultiplayerClient Groups(IReadOnlyList<string> groupNames) => _client;
        public IMultiplayerClient User(string userId) => _client;
        public IMultiplayerClient Users(IReadOnlyList<string> userIds) => _client;
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    /// <summary>记录暂停/恢复广播次数；其余回调忽略。</summary>
    private sealed class FakeClient : IMultiplayerClient
    {
        private int _paused;
        private int _resumed;

        public int GamePausedCount => Volatile.Read(ref _paused);
        public int GameResumedCount => Volatile.Read(ref _resumed);

        public Task RoomUpdated(RoomInfo room) => Task.CompletedTask;
        public Task RoomListUpdated(List<RoomListItem> rooms) => Task.CompletedTask;
        public Task PlayerJoined(PlayerSlot player) => Task.CompletedTask;
        public Task PlayerLeft(string participantId, int slotIndex) => Task.CompletedTask;
        public Task ReceiveFrame(FrameDataPayload frame) => Task.CompletedTask;
        public Task HostChanged(string newHostParticipantId) => Task.CompletedTask;
        public Task Kicked(string reason) => Task.CompletedTask;
        public Task RoomClosed(string reason) => Task.CompletedTask;
        public Task GameStarted() => Task.CompletedTask;
        public Task GamePaused()
        {
            Interlocked.Increment(ref _paused);
            return Task.CompletedTask;
        }

        public Task GameResumed()
        {
            Interlocked.Increment(ref _resumed);
            return Task.CompletedTask;
        }

        public Task GameReset() => Task.CompletedTask;
        public Task Error(string message) => Task.CompletedTask;
    }
}
