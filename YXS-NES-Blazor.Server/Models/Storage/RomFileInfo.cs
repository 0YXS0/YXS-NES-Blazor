namespace YXS_NES_Blazor.Server.Models.Storage;

public class RomFileInfo
{
    public string RomId { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public string? GameName { get; set; }
    public DateTime UploadedAt { get; set; }
    public RomHeaderInfo? HeaderInfo { get; set; }
    /// <summary>ROM 是否可成功加载（false = NES 构造失败的不兼容 ROM）</summary>
    public bool IsLoadable { get; set; } = true;
}
