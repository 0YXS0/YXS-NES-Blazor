namespace YXS_NES_Blazor.Server.Models.Room;

public class RoomListItem
{
    public string RoomId { get; set; } = "";
    public string RoomName { get; set; } = "";
    public int Players { get; set; }
    public int MaxPlayers { get; set; }
    public bool HasPassword { get; set; }
    public string? GameName { get; set; }
    public DateTime CreatedAt { get; set; }
    public int LatencyMs { get; set; }
    public string HostName { get; set; } = "";
    public bool IsPlaying { get; set; }
}
