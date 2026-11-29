namespace YXS_NES_Blazor.Server.Models.Room;

public class RoomInfo
{
    public string RoomId { get; set; } = "";
    public string RoomName { get; set; } = "";
    public int MaxPlayers { get; set; }
    public int CurrentPlayers { get; set; }
    public int CurrentSpectators { get; set; }
    public bool IsPrivate { get; set; }
    public string? GameName { get; set; }
    public string? RomId { get; set; }
    public string HostParticipantId { get; set; } = "";
    /// <summary>当前房主的存储身份（= 用户目录名）。存档面板据此定位房主存档目录。</summary>
    public string HostUserName { get; set; } = "";
    public RoomState State { get; set; } = RoomState.Waiting;
    public List<PlayerSlot> Slots { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public long Version { get; set; }
}
