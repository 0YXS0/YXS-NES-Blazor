namespace YXS_NES_Blazor.Server.Models.Room;

public class JoinRoomRequest
{
    public string RoomId { get; set; } = "";
    public string? Password { get; set; }
}
