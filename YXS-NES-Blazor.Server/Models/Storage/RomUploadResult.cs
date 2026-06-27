namespace YXS_NES_Blazor.Server.Models.Storage;

public class RomUploadResult
{
    public bool Success { get; set; }
    public string? RomId { get; set; }
    public string? ErrorMessage { get; set; }
    public RomHeaderInfo? HeaderInfo { get; set; }
}
