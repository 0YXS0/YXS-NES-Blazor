using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.RomStorage;

public interface IRomStorageService
{
    Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream);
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

    // === 游玩历史 ===
    List<PlayHistoryEntry> GetPlayHistory(string userName);
    void AddPlayHistory(string userName, string romId, int durationSeconds);
}
