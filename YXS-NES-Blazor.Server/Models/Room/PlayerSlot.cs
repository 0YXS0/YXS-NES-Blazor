namespace YXS_NES_Blazor.Server.Models.Room;

public class PlayerSlot
{
    public int SlotIndex { get; set; }
    public string ParticipantId { get; set; } = "";
    public string? Nickname { get; set; }
    public bool IsConnected { get; set; }
    public int LatencyMs { get; set; }
    public PlayerRole Role { get; set; } = PlayerRole.Guest;
}
