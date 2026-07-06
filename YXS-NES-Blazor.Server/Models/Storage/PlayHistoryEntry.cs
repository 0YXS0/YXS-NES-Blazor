namespace YXS_NES_Blazor.Server.Models.Storage;

/// <summary>
/// 用户游玩历史记录条目。
/// </summary>
public class PlayHistoryEntry
{
    public string RomId { get; set; } = "";
    public DateTime PlayedAt { get; set; }
    public int DurationSeconds { get; set; }
}
