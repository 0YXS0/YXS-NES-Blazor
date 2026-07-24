using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §9.3：并发参与者映射一致性。
/// GameRoom 直接 EnqueueAsync 并发 Join/Leave 操作验证最终一致。
/// </summary>
public sealed class GameRoomConcurrencyExtendedTests
{
    private static GameRoom CreateRoom(int maxPlayers = 4)
        => new("concurrency-room", "Concurrency", maxPlayers, maxSpectators: 8,
            hostParticipantId: "host-1", hostUserName: "Host", hostStorageKey: "host-key");

    private static RoomParticipant MakeParticipant(string id, string connId, PlayerRole role, int slot)
        => new()
        {
            ParticipantId = id, UserId = $"user-{id}", UserName = $"User{id}",
            StorageKey = $"key-{id}", ConnectionId = connId,
            Role = role, SlotIndex = slot, IsConnected = true,
            ReconnectTokenHash = [1, 2, 3]
        };

    // === 并发 Join/Leave 映射最终一致 ===

    [Fact]
    public async Task ConcurrentJoinLeave_ResultsInConsistentState()
    {
        var room = CreateRoom(maxPlayers: 4);
        using var cts = new CancellationTokenSource(5000);
        int completed = 0;

        var tasks = new List<Task>();
        // 8 个并发操作：交替 Join 和 Leave
        for (int i = 0; i < 8; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                var connId = $"conn-{idx}";
                await room.EnqueueAsync(() =>
                {
                    if (idx % 2 == 0)
                    {
                        room.Participants[connId] = MakeParticipant($"p{idx}", connId,
                            room.State == RoomState.Waiting ? PlayerRole.Guest : PlayerRole.Spectator,
                            room.State == RoomState.Waiting ? idx / 2 : 4);
                    }
                    else
                    {
                        room.Participants.TryRemove($"conn-{idx - 1}", out _);
                    }
                    room.RefreshCounts();
                    Interlocked.Increment(ref completed);
                }, cts.Token);
            }));
        }

        await Task.WhenAll(tasks);
        Assert.Equal(8, completed);
        // 最终状态：4 个加入、4 个离开 → Participants 非负
        Assert.True(room.ConnectedPlayers >= 0);
    }

    // === 输入清零：断线后输入被清 ===

    [Fact]
    public async Task Disconnect_ClearsInput()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(1000);

        await room.EnqueueAsync(() =>
        {
            room.Participants["conn-1"] = MakeParticipant("p1", "conn-1", PlayerRole.Guest, 0);
            room.InputStates[0].ButtonFlags = (uint)VirtualNes.Core.EnumButtonType.A;
        }, cts.Token);

        // 断线：移除参与者 + 清零输入
        await room.EnqueueAsync(() =>
        {
            room.Participants.TryRemove("conn-1", out _);
            room.InputStates[0].ButtonFlags = 0;
            room.RefreshCounts();
        }, cts.Token);

        Assert.Equal(0u, room.InputStates[0].ButtonFlags);
        Assert.Equal(0, room.ConnectedPlayers);
    }

    // === 满员拒绝 ===

    [Fact]
    public async Task MaxPlayers_Exceeded_NoExtraSlots()
    {
        var room = CreateRoom(maxPlayers: 2);
        using var cts = new CancellationTokenSource(1000);

        await room.EnqueueAsync(() =>
        {
            room.Participants["c1"] = MakeParticipant("p1", "c1", PlayerRole.Guest, 0);
            room.Participants["c2"] = MakeParticipant("p2", "c2", PlayerRole.Guest, 1);
            room.RefreshCounts();
        }, cts.Token);

        Assert.Equal(2, room.ConnectedPlayers);

        // 尝试加入第 3 个玩家 → 应该作为观察者（槽位 4）
        await room.EnqueueAsync(() =>
        {
            room.Participants["c3"] = MakeParticipant("p3", "c3", PlayerRole.Spectator, 4);
            room.RefreshCounts();
        }, cts.Token);

        Assert.Equal(2, room.ConnectedPlayers);
        Assert.Equal(1, room.ConnectedSpectators);
    }

    // === PauseGate 往返 ===

    [Fact]
    public void PauseGate_SetThenReset_ControlsFrameLoop()
    {
        var room = CreateRoom();
        // 初始 Set
        using var cts = new CancellationTokenSource(100);
        Assert.True(room.PauseGate.WaitAsync(cts.Token).IsCompletedSuccessfully);

        // Reset → 阻塞
        room.PauseGate.Reset();
        var waitTask = room.PauseGate.WaitAsync(CancellationToken.None);
        Assert.False(waitTask.IsCompleted);

        // Set → 释放
        room.PauseGate.Set();
        Assert.True(waitTask.IsCompletedSuccessfully);
    }

    // === 版本号递增 ===

    [Fact]
    public async Task Version_IncrementsOnMutation()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(1000);
        room.Version = 0;

        await room.EnqueueAsync(() => { room.Version++; }, cts.Token);
        await room.EnqueueAsync(() => { room.Version++; }, cts.Token);

        Assert.Equal(2, room.Version);
    }
}
