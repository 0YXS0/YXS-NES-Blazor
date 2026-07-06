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

    // === 游玩历史 ===
    List<PlayHistoryEntry> GetPlayHistory(string userName);
    void AddPlayHistory(string userName, string romId, int durationSeconds);
}
