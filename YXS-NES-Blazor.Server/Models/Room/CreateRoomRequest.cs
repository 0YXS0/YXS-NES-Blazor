namespace YXS_NES_Blazor.Server.Models.Room;

public class CreateRoomRequest
{
    public string RoomName { get; set; } = "";
    public int MaxPlayers { get; set; } = 2;
    public bool IsPrivate { get; set; }
    public string? Password { get; set; }
    public string? RomId { get; set; }
}
