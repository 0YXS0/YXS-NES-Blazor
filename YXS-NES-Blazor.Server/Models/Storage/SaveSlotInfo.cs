namespace YXS_NES_Blazor.Server.Models.Storage;

public class SaveSlotInfo
{
    public int SlotIndex { get; set; }
    public DateTime SavedAt { get; set; }
    public long FrameCount { get; set; }
    public string? GameName { get; set; }
    public string? RomId { get; set; }
    public int FileSize { get; set; }
}
