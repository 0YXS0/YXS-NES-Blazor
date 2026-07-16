using Microsoft.AspNetCore.DataProtection;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Security;

public sealed class MultiplayerTicketTests
{
    [Fact]
    public void Issue_ValidTicket_CanBeValidated()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var token = service.Issue("user-01", "测试用户");

        var valid = service.TryValidate(token, out var ticket);

        Assert.True(valid);
        Assert.Equal("user-01", ticket!.UserId);
        Assert.Equal("测试用户", ticket.UserName);
    }

    [Fact]
    public void Validate_TamperedOrExpiredTicket_IsRejected()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var token = service.Issue("user-01", "User", TimeSpan.FromMilliseconds(-1));

        Assert.False(service.TryValidate(token, out _));
        Assert.False(service.TryValidate(token + "tampered", out _));
    }
}
