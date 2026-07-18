using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Integration;

/// <summary>
/// 测试用 Fake 票据服务——绕过 Data Protection。
/// 票据格式："{userId}|{userName}"，简单字符串拼接，永不过期。
/// </summary>
public sealed class FakeMultiplayerTicketService : IMultiplayerTicketService
{
    public string Issue(string userId, string userName, TimeSpan? lifetime = null)
        => $"{userId}|{userName}";

    public bool TryValidate(string token, out MultiplayerTicket? ticket)
    {
        ticket = null;
        if (string.IsNullOrEmpty(token)) return false;

        var parts = token.Split('|');
        if (parts.Length != 2) return false;

        ticket = new MultiplayerTicket(
            parts[0], parts[1],
            DateTimeOffset.MaxValue, "test-nonce");
        return true;
    }
}
