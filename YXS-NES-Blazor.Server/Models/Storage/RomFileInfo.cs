namespace YXS_NES_Blazor.Server.Models.Storage;

public class RomFileInfo
{
    public string RomId { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public string? GameName { get; set; }
    public DateTime UploadedAt { get; set; }
    public RomHeaderInfo? HeaderInfo { get; set; }
}
