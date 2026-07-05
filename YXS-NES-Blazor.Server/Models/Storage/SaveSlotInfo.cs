namespace YXS_NES_Blazor.Server.Models.Storage;

public class SaveSlotInfo
{
    public int SlotIndex { get; set; }
    public DateTime SavedAt { get; set; }
    public long FrameCount { get; set; }
    public string? GameName { get; set; }
    public string? RomId { get; set; }
    public int FileSize { get; set; }
    /// <summary>存档缩略图（Base64 PNG，256×224 可见区域缩小至 ~128×112）</summary>
    public string? ThumbnailData { get; set; }
}
