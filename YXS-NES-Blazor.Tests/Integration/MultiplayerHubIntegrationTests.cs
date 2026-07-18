using Microsoft.AspNetCore.SignalR.Client;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Integration;

/// <summary>
/// 对应《测试与验收策略》v3.0 §10：Hub 协议与联机集成测试。
/// 真实 Kestrel + SignalR 客户端 + MessagePack 协议 + 认证管道。
/// </summary>
public sealed class MultiplayerHubIntegrationTests : IAsyncDisposable
{
    private readonly HubTestFixture _fixture = new();

    public async ValueTask DisposeAsync() => await _fixture.DisposeAsync();

    // === 连接建立 ===

    [Fact]
    public async Task Connection_EstablishesSuccessfully()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();

        await conn.StartAsync();
        Assert.Equal(HubConnectionState.Connected, conn.State);
        await conn.StopAsync();
    }

    // === Ping ===

    [Fact]
    public async Task Ping_ReturnsSentTicks()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        var result = await conn.InvokeAsync<long>("Ping", 12345L);
        Assert.Equal(12345L, result);
        await conn.StopAsync();
    }

    // === 创建房间 ===

    [Fact]
    public async Task CreateRoom_ReturnsJoinRoomResult()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        var result = await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "TestRoom", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });

        Assert.NotNull(result);
        Assert.NotNull(result.Room);
        Assert.Equal("TestRoom", result.Room!.RoomName);
        await conn.StopAsync();
    }

    // === 获取房间列表 ===

    [Fact]
    public async Task GetRoomList_ReturnsRooms()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        // 先创建一个房间
        await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "LobbyRoom", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });

        // 再获取列表
        var rooms = await conn.InvokeAsync<List<RoomListItem>>("GetRoomList");
        Assert.NotEmpty(rooms);
        Assert.Contains(rooms, r => r.RoomName == "LobbyRoom");
        await conn.StopAsync();
    }

    // === 加入房间 ===

    [Fact]
    public async Task JoinRoom_ReturnsResult()
    {
        await _fixture.StartAsync();
        await using var host = _fixture.CreateConnection("host", "Host");
        await using var guest = _fixture.CreateConnection("guest", "Guest");

        await host.StartAsync();
        await guest.StartAsync();

        var created = await host.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "JoinTest", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });
        var roomId = created.Room!.RoomId;

        var joined = await guest.InvokeAsync<JoinRoomResult>("JoinRoom",
            new { RoomId = roomId, Password = (string?)null, ReconnectToken = (string?)null });

        Assert.NotNull(joined);
        Assert.Equal(roomId, joined.Room!.RoomId);

        await host.StopAsync();
        await guest.StopAsync();
    }

    // === ReportLatency ===

    [Fact]
    public async Task ReportLatency_DoesNotThrow()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        await conn.InvokeAsync("ReportLatency", 42);
        // 不抛异常即通过
        await conn.StopAsync();
    }

    // === 聊天消息 ===

    [Fact]
    public async Task SendChat_DoesNotThrow()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        // 先加入房间
        await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "ChatRoom", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });

        await conn.InvokeAsync("SendChat", "Hello Hub!");
        // 不抛异常即通过（广播由 RoomService.IHubContext 处理，FakeRoomService 无 IHubContext）
        await conn.StopAsync();
    }

    // === LeaveRoom ===

    [Fact]
    public async Task LeaveRoom_DoesNotThrow()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection();
        await conn.StartAsync();

        await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "LeaveTest", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });
        await conn.InvokeAsync("LeaveRoom");
        await conn.StopAsync();
    }

    // === 密码房间 ===

    [Fact]
    public async Task PrivateRoom_WrongPassword_ReturnsEmptyResult()
    {
        await _fixture.StartAsync();
        await using var host = _fixture.CreateConnection("host", "Host");
        await using var guest = _fixture.CreateConnection("guest", "Guest");

        await host.StartAsync();
        await guest.StartAsync();

        var created = await host.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "PrivateRoom", MaxPlayers = 4, IsPrivate = true, Password = "secret123" });
        var roomId = created.Room!.RoomId;

        // 错误密码：不抛异常 + 返回结果中 ParticipantId 为空
        var joined = await guest.InvokeAsync<JoinRoomResult>("JoinRoom",
            new { RoomId = roomId, Password = "wrong-password", ReconnectToken = (string?)null });
        Assert.True(string.IsNullOrEmpty(joined.ParticipantId));

        await host.StopAsync();
        await guest.StopAsync();
    }

    [Fact]
    public async Task PrivateRoom_CorrectPassword_Joins()
    {
        await _fixture.StartAsync();
        await using var host = _fixture.CreateConnection("host", "Host");
        await using var guest = _fixture.CreateConnection("guest", "Guest");

        await host.StartAsync();
        await guest.StartAsync();

        var created = await host.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "PwdRoom", MaxPlayers = 4, IsPrivate = true, Password = "secret123" });
        var roomId = created.Room!.RoomId;

        var joined = await guest.InvokeAsync<JoinRoomResult>("JoinRoom",
            new { RoomId = roomId, Password = "secret123", ReconnectToken = (string?)null });
        Assert.NotNull(joined.Room);
        Assert.Equal(roomId, joined.Room!.RoomId);

        await host.StopAsync();
        await guest.StopAsync();
    }

    // === 断线重连 ===

    [Fact]
    public async Task Disconnect_ThenReconnect_SameParticipantId()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection("user1", "Player");

        await conn.StartAsync();
        var joined = await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
            new { RoomName = "ReconnectRoom", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });

        var token = joined.ReconnectToken;
        var pid = joined.ParticipantId;
        Assert.NotNull(token);

        // 模拟断线
        await conn.StopAsync();

        // 重连
        await using var conn2 = _fixture.CreateConnection("user1", "Player");
        await conn2.StartAsync();
        var reconnected = await conn2.InvokeAsync<JoinRoomResult>("JoinRoom",
            new { RoomId = joined.Room!.RoomId, Password = (string?)null, ReconnectToken = token });

        Assert.NotNull(reconnected);
        // 重连应返回同一 ParticipantId
        Assert.Equal(pid, reconnected.ParticipantId);
        await conn2.StopAsync();
    }

    // === 限速端到端 ===

    [Fact]
    public async Task CreateRoom_RateLimited_ThrowsAfterLimit()
    {
        await _fixture.StartAsync();
        await using var conn = _fixture.CreateConnection("spammer", "Spammer");
        await conn.StartAsync();

        // CreateRoom 限制 3 次/分钟
        for (int i = 0; i < 3; i++)
        {
            await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
                new { RoomName = $"Room{i}", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });
        }

        // 第 4 次应被限速拒绝（服务端抛 HubException → 客户端包装为 HubInvocationException）
        var ex = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await conn.InvokeAsync<JoinRoomResult>("CreateRoom",
                new { RoomName = "RoomOver", MaxPlayers = 4, IsPrivate = false, Password = (string?)null });
        });
        Assert.Contains("频繁", ex.Message);

        await conn.StopAsync();
    }
}
