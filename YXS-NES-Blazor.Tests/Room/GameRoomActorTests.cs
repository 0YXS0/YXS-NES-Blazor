using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

public sealed class GameRoomActorTests
{
    [Fact]
    public async Task ConcurrentCommands_AreExecutedSerially()
    {
        await using var room = new GameRoom(
            "abcdef123456", "test", 2, 2, "host", "Host", "Host");
        var value = 0;

        var commands = Enumerable.Range(0, 500)
            .Select(_ => room.EnqueueAsync(() => value++));
        await Task.WhenAll(commands);

        Assert.Equal(500, value);
    }

    [Fact]
    public void ReconnectToken_IsUnpredictableAndTamperEvident()
    {
        var first = RoomParticipant.CreateReconnectToken();
        var second = RoomParticipant.CreateReconnectToken();
        var participant = new RoomParticipant
        {
            ParticipantId = "p1",
            UserId = "u1",
            UserName = "User",
            StorageKey = "User",
            ConnectionId = "c1",
            ReconnectTokenHash = first.Hash,
            ReconnectExpiresAt = DateTime.UtcNow.AddMinutes(1)
        };

        Assert.NotEqual(first.Token, second.Token);
        Assert.True(participant.VerifyReconnectToken(first.Token));
        Assert.False(participant.VerifyReconnectToken(first.Token + "x"));
    }
}
