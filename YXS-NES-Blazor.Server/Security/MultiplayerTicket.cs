namespace YXS_NES_Blazor.Server.Security;

public sealed record MultiplayerTicket(
    string UserId,
    string UserName,
    DateTimeOffset ExpiresAt,
    string Nonce);
