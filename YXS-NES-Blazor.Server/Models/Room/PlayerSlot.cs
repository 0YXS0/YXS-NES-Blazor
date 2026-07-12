namespace YXS_NES_Blazor.Server.Models.Room;

public class PlayerSlot
{
    public int SlotIndex { get; set; }
    public string? ConnectionId { get; set; }
    public string? Nickname { get; set; }
    public bool IsConnected { get; set; }
    public int LatencyMs { get; set; }
    public PlayerRole Role { get; set; } = PlayerRole.Guest;
    /// <summary>断开连接的时间（用于重连宽限期判断）</summary>
    public DateTime? DisconnectedAt { get; set; }
}
