using System.Text.Json.Serialization;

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

    /// <summary>源文件路径（在 roms/ 文件夹中的路径，仅服务端内部使用，不序列化到客户端）</summary>
    [JsonIgnore]
    public string? SourceFilePath { get; set; }

    /// <summary>文件 SHA-256 哈希值</summary>
    public string? FileHash { get; set; }

    /// <summary>上次已知的文件大小</summary>
    public long LastKnownSize { get; set; }

    /// <summary>上次已知的文件修改时间</summary>
    public DateTime LastKnownWriteTime { get; set; }

    /// <summary>标记为待删除（使用中无法立即删除，计数归零后自动清理）</summary>
    [JsonIgnore]
    public bool PendingDelete { get; set; }
}
