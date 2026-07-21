namespace YXS_NES_Blazor.Server.Models.Room;

public sealed class ChatMessagePayload
{
    public string ParticipantId { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Text { get; set; } = "";
    public long SentAtUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
