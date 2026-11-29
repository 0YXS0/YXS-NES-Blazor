using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §9.1：房间状态机。
/// GameRoom 无 DI 依赖，可直接构造；State 是公开可设的 auto-property。
/// 状态守卫逻辑在 RoomService 层执行，本测试验证 GameRoom 自身行为。
/// </summary>
public sealed class GameRoomStateMachineTests
{
    private static GameRoom CreateRoom(string roomId = "test-room", int maxPlayers = 4)
        => new(roomId, "Test Room", maxPlayers, maxSpectators: 8,
            hostParticipantId: "host-1", hostUserName: "HostUser", hostStorageKey: "host-key");

    // === 初始状态 ===

    [Fact]
    public void Constructor_InitialState_IsWaiting()
    {
        var room = CreateRoom();
        Assert.Equal(RoomState.Waiting, room.State);
    }

    [Fact]
    public void Constructor_Participants_IsEmpty()
    {
        var room = CreateRoom();
        Assert.Empty(room.Participants);
    }

    [Fact]
    public void Constructor_PauseGate_IsInitiallySet()
    {
        var room = CreateRoom();
        // PauseGate 初始为 Set（未暂停），WaitAsync 应立即完成
        using var cts = new CancellationTokenSource(100);
        var task = room.PauseGate.WaitAsync(cts.Token);
        Assert.True(task.IsCompletedSuccessfully);
    }

    // === State 属性可直接设置（无内建守卫）===

    [Theory]
    [InlineData(RoomState.Playing)]
    [InlineData(RoomState.Paused)]
    [InlineData(RoomState.Closing)]
    [InlineData(RoomState.Closed)]
    public void State_CanBeSetDirectly_ToAnyValue(RoomState target)
    {
        var room = CreateRoom();
        room.State = target;
        Assert.Equal(target, room.State);
    }

    // === CreateSnapshot 在各状态下的行为 ===

    [Fact]
    public void CreateSnapshot_ReflectsCurrentState()
    {
        var room = CreateRoom();
        room.State = RoomState.Playing;
        room.Version = 42;

        var snapshot = room.CreateSnapshot();
        Assert.Equal(RoomState.Playing, snapshot.State);
        Assert.Equal(42, snapshot.Version);
        Assert.Equal("test-room", snapshot.RoomId);
        Assert.Equal("Test Room", snapshot.RoomName);
    }

    [Fact]
    public void CreateSnapshot_HostParticipantId_IsCorrect()
    {
        var room = CreateRoom();
        var snapshot = room.CreateSnapshot();
        Assert.Equal("host-1", snapshot.HostParticipantId);
        // 存档归属依赖快照中的房主存储身份
        Assert.Equal("HostUser", snapshot.HostUserName);
    }

    [Fact]
    public void CreateSnapshot_EmptyRoom_HasZeroPlayers()
    {
        var room = CreateRoom();
        var snapshot = room.CreateSnapshot();
        Assert.Equal(0, snapshot.CurrentPlayers);
        Assert.Equal(0, snapshot.CurrentSpectators);
        Assert.Empty(snapshot.Slots);
    }

    // === 快照版本一致性 ===

    [Fact]
    public async Task CreateSnapshot_AfterEnqueuedMutation_ReflectsChange()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(1000);

        await room.EnqueueAsync(() =>
        {
            room.State = RoomState.Playing;
            room.Version = 100;
        }, cts.Token);

        var snapshot = room.CreateSnapshot();
        Assert.Equal(RoomState.Playing, snapshot.State);
        Assert.Equal(100, snapshot.Version);
    }

    // === EnqueueAsync 串行化 ===

    [Fact]
    public async Task EnqueueAsync_MultipleCommands_ExecuteSequentially()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(2000);
        int concurrent = 0;
        int maxConcurrent = 0;

        var tasks = new List<Task>();
        for (int i = 0; i < 50; i++)
        {
            tasks.Add(Task.Run(async () =>
            {
                await room.EnqueueAsync(() =>
                {
                    int current = Interlocked.Increment(ref concurrent);
                    Interlocked.CompareExchange(ref maxConcurrent, current, current - 1);
                    Thread.Sleep(1); // 微小延迟放大竞态窗口
                    Interlocked.Decrement(ref concurrent);
                }, cts.Token);
            }));
        }

        await Task.WhenAll(tasks);
        Assert.Equal(1, maxConcurrent); // 最多 1 个命令同时执行
    }
}
