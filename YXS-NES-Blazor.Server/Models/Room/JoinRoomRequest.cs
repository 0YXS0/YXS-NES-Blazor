namespace YXS_NES_Blazor.Server.Models.Room;

public class JoinRoomRequest
{
    public string RoomId { get; set; } = "";
    public string? Password { get; set; }
    /// <summary>加入者的用户名（用于房主回连识别）</summary>
    public string? UserName { get; set; }
}
