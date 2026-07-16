namespace YXS_NES_Blazor.Server.Models.Room;

/// <summary>仅返回给当前调用者的加入结果；重连令牌不会进入房间广播。</summary>
public sealed class JoinRoomResult
{
    public RoomInfo Room { get; set; } = new();
    public string ParticipantId { get; set; } = "";
    public string ReconnectToken { get; set; } = "";
    public DateTime ReconnectExpiresAt { get; set; }
}
