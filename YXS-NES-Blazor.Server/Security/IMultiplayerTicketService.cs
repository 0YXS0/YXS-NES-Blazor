namespace YXS_NES_Blazor.Server.Security;

public interface IMultiplayerTicketService
{
    string Issue(string userId, string userName, TimeSpan? lifetime = null);
    bool TryValidate(string token, out MultiplayerTicket? ticket);
}
