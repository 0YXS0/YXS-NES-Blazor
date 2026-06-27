namespace YXS_NES_Blazor.Server.Models.Game;

public class GameInputPayload
{
    public int PlayerIndex { get; set; }
    public uint ButtonFlags { get; set; }
    public long FrameCount { get; set; }
    public int? ZapperX { get; set; }
    public int? ZapperY { get; set; }
}
