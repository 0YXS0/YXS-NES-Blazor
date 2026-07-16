using YXS_NES_Blazor.Server.Models.Room;

namespace YXS_NES_Blazor.Tests.Room;

public sealed class PublicRoomContractTests
{
    [Fact]
    public void PublicDtos_DoNotExposeSecretsOrTransportConnectionIds()
    {
        var roomProperties = typeof(RoomInfo).GetProperties().Select(p => p.Name).ToArray();
        var playerProperties = typeof(PlayerSlot).GetProperties().Select(p => p.Name).ToArray();

        Assert.DoesNotContain("PasswordHash", roomProperties);
        Assert.DoesNotContain("ReconnectToken", roomProperties);
        Assert.DoesNotContain("HostConnectionId", roomProperties);
        Assert.DoesNotContain("ConnectionId", playerProperties);
    }
}
