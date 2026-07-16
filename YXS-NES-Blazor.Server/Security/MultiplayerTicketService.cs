using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace YXS_NES_Blazor.Server.Security;

public sealed class MultiplayerTicketService : IMultiplayerTicketService
{
    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);
    private readonly IDataProtector _protector;

    public MultiplayerTicketService(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("YXS-NES.MultiplayerTicket.v1");
    }

    public string Issue(string userId, string userName, TimeSpan? lifetime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);

        var ticket = new MultiplayerTicket(
            userId,
            userName,
            DateTimeOffset.UtcNow.Add(lifetime ?? DefaultLifetime),
            Guid.NewGuid().ToString("N"));
        return _protector.Protect(JsonSerializer.Serialize(ticket));
    }

    public bool TryValidate(string token, out MultiplayerTicket? ticket)
    {
        ticket = null;
        if (string.IsNullOrWhiteSpace(token)) return false;

        try
        {
            ticket = JsonSerializer.Deserialize<MultiplayerTicket>(_protector.Unprotect(token));
            return ticket is not null
                && ticket.ExpiresAt > DateTimeOffset.UtcNow
                && !string.IsNullOrWhiteSpace(ticket.UserId)
                && !string.IsNullOrWhiteSpace(ticket.UserName);
        }
        catch
        {
            return false;
        }
    }
}
