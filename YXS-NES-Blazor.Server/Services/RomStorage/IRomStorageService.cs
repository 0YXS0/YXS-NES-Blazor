using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.RomStorage;

public interface IRomStorageService
{
    Task<Stream?> OpenRomStreamAsync(string romId);
    List<RomFileInfo> GetRomList();
    RomFileInfo? GetRomInfo(string romId);
    Task DeleteRomAsync(string romId);
    void MarkAsFailed(string romId);
    RomHeaderInfo? ParseRomHeader(string romId);
    byte[]? GetRomBytes(string romId);

    // === 用户收藏 ===
    List<string> GetFavorites(string userName);
    void AddFavorite(string userName, string romId);
    void RemoveFavorite(string userName, string romId);
    bool IsFavorite(string userName, string romId);

    /// <summary>ROM 库变更时触发（扫描完成、新增、删除等）</summary>
    event Action? OnRomLibraryChanged;

    /// <summary>启动文件系统监控（roms/ + FSW + Timer 保底扫描）</summary>
    Task StartMonitoringAsync();

    /// <summary>停止文件系统监控</summary>
    Task StopMonitoringAsync();

    // === 使用计数 ===
    void AddUsage(string romId);
    void RemoveUsage(string romId);
    /// <summary>获取 ROM 当前使用计数（正在被多少个 NES 实例引用）</summary>
    int GetUsageCount(string romId);

    // === 管理操作 ===
    /// <summary>从字节数组导入 ROM（浏览器上传用），返回新 ROM 的 RomId，失败返回 null</summary>
    Task<string?> ImportRomFromBytes(string fileName, byte[] romBytes);
    /// <summary>重命名 ROM 的 GameName</summary>
    Task<bool> RenameRom(string romId, string newGameName);
    /// <summary>获取所有待删除的 ROM 列表</summary>
    List<RomFileInfo> GetRomsWithPendingDelete();
    /// <summary>尝试清理计数归零的待删除 ROM</summary>
    Task CleanupPendingDeletes();

    // === 游玩历史 ===
    List<PlayHistoryEntry> GetPlayHistory(string userName);
    void AddPlayHistory(string userName, string romId, int durationSeconds);
}
