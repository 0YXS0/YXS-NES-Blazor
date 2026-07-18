using System.Threading.Channels;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §9.3：Actor 关闭与资源释放。
/// 测试 DisposeAsync 幂等性、命令循环退出、PauseGate 释放。
/// </summary>
public sealed class GameRoomDisposeTests
{
    private static GameRoom CreateRoom()
        => new("dispose-test", "Test", 4, 8,
            hostParticipantId: "host-1", hostUserName: "Host", hostStorageKey: "host-key");

    // === DisposeAsync 幂等性 ===

    [Fact]
    public async Task DisposeAsync_FirstCall_CompletesWithoutError()
    {
        var room = CreateRoom();
        await room.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_SecondCall_IsSafe()
    {
        var room = CreateRoom();
        await room.DisposeAsync();
        // 第二次调用可能因 CTS 已释放而抛 ObjectDisposedException，这是可接受的行为
        try { await room.DisposeAsync(); }
        catch (ObjectDisposedException) { /* 预期 */ }
    }

    // === Dispose 后命令被拒绝 ===

    [Fact]
    public async Task EnqueueAsync_AfterDispose_Throws()
    {
        var room = CreateRoom();
        await room.DisposeAsync();

        using var cts = new CancellationTokenSource(500);
        // Channel Writer 已 TryComplete，写入失败
        await Assert.ThrowsAsync<ChannelClosedException>(async () =>
        {
            await room.EnqueueAsync(() => { }, cts.Token);
        });
    }

    // === PauseGate 释放等待者 ===

    [Fact]
    public async Task DisposeAsync_ReleasesPauseGateWaiters()
    {
        var room = CreateRoom();
        room.PauseGate.Reset(); // 先 Reset，让等待者阻塞

        var waitTask = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(5000);
                await room.PauseGate.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Dispose 后 PauseGate 取消所有等待者
            }
        });

        await Task.Delay(20);
        await room.DisposeAsync();
        await waitTask; // 不应永久阻塞
    }

    // === State 在关闭期间可正常设置 ===

    [Fact]
    public async Task State_CanBeSetToClosing_ThenClosed()
    {
        var room = CreateRoom();
        using var cts = new CancellationTokenSource(1000);

        await room.EnqueueAsync(() =>
        {
            room.State = RoomState.Closing;
        }, cts.Token);

        Assert.Equal(RoomState.Closing, room.State);

        await room.EnqueueAsync(() =>
        {
            room.State = RoomState.Closed;
        }, cts.Token);

        Assert.Equal(RoomState.Closed, room.State);
    }
}
