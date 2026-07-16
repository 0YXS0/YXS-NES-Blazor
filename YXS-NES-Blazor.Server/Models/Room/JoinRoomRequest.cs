namespace YXS_NES_Blazor.Server.Models.Room;

public class JoinRoomRequest
{
    public string RoomId { get; set; } = "";
    public string? Password { get; set; }

    /// <summary>
    /// 服务器上次签发的重连令牌。首次加入不传；断线恢复时必须同时匹配参与者和有效期。
    /// </summary>
    public string? ReconnectToken { get; set; }
}
