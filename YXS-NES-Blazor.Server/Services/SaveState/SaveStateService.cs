using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.SaveState;

/// <summary>
/// 存档管理服务（v2.0 — 用户隔离）。
/// 按用户目录隔离存储即时存档和 SRAM/DISK 存档。
/// 使用 AtomicFileWriter 保证写入原子性。
/// </summary>
public class SaveStateService : ISaveStateService
{
    private readonly ILogger<SaveStateService> _logger;
    private readonly string _stateDir;
    private readonly string _saveDir;
    private readonly IWebHostEnvironment _env;

    /// <summary>
    /// 槽位元数据缓存（key = "{userName}|{romId}" → 槽位列表），应用运行期间的内存镜像。
    /// </summary>
    private readonly ConcurrentDictionary<string, List<SaveSlotInfo>> _slotMetaCache = new();

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private const string MigrationMarker = ".migrated_v2";

    public SaveStateService(ILogger<SaveStateService> logger, IWebHostEnvironment env)
    {
        _logger = logger;
        _env = env;
        _stateDir = Path.Combine(env.ContentRootPath, "data", "state");
        _saveDir = Path.Combine(env.ContentRootPath, "data", "save");
    }

    // === 即时存档 ===

    /// <inheritdoc />
    public void SaveToSlot(string userName, string romId, int slotIndex, byte[] stateData,
        string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0)
    {
        if (slotIndex < 0 || slotIndex > 9)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), "槽位索引必须在 0-9 之间。");

        var stateRomDir = GetStateRomDir(userName, romId);
        EnsureDirectoryExists(stateRomDir);

        var filePath = Path.Combine(stateRomDir, $"slot_{slotIndex}.vns");
        AtomicFileWriter.WriteAllBytes(filePath, stateData);

        UpdateSlotMeta(userName, romId, slotIndex, new SaveSlotInfo
        {
            SlotIndex = slotIndex,
            SavedAt = DateTime.UtcNow,
            FrameCount = frameCount,
            FileSize = stateData.Length,
            GameName = gameName,
            RomId = romId,
            ThumbnailData = thumbnailBase64
        });

        _logger.LogDebug(
            "存档已保存：{User}/{RomId} Slot#{Slot}（{Size}KB）",
            userName, romId, slotIndex, stateData.Length / 1024);
    }

    /// <inheritdoc />
    public byte[]? LoadFromSlot(string userName, string romId, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex > 9)
            return null;

        var filePath = GetSlotFilePath(userName, romId, slotIndex);
        if (!File.Exists(filePath))
        {
            _logger.LogDebug("读档失败：{User}/{RomId} Slot#{Slot} 文件不存在", userName, romId, slotIndex);
            return null;
        }

        try
        {
            var data = File.ReadAllBytes(filePath);
            _logger.LogDebug("读档成功：{User}/{RomId} Slot#{Slot}（{Size}KB）",
                userName, romId, slotIndex, data.Length / 1024);
            return data;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读档失败：{User}/{RomId} Slot#{Slot}", userName, romId, slotIndex);
            return null;
        }
    }

    /// <inheritdoc />
    public void DeleteSlot(string userName, string romId, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex > 9)
            return;

        var filePath = GetSlotFilePath(userName, romId, slotIndex);
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
                _logger.LogDebug("存档已删除：{User}/{RomId} Slot#{Slot}", userName, romId, slotIndex);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除存档文件失败：{Path}", filePath);
        }

        RemoveSlotFromMeta(userName, romId, slotIndex);
    }

    /// <inheritdoc />
    public List<SaveSlotInfo> GetSlotsForRom(string userName, string romId)
    {
        var slots = LoadSlotMeta(userName, romId);

        return slots
            .Where(s =>
            {
                var filePath = GetSlotFilePath(userName, romId, s.SlotIndex);
                var exists = File.Exists(filePath);
                if (exists)
                {
                    try { s.FileSize = (int)new FileInfo(filePath).Length; }
                    catch { }
                }
                return exists;
            })
            .OrderBy(s => s.SlotIndex)
            .ToList();
    }

    /// <inheritdoc />
    public byte[]? ExportSlot(string userName, string romId, int slotIndex)
        => LoadFromSlot(userName, romId, slotIndex);

    /// <inheritdoc />
    public void ImportSlot(string userName, string romId, int slotIndex, byte[] data)
        => SaveToSlot(userName, romId, slotIndex, data);

    // === SRAM 电池存档 ===

    /// <inheritdoc />
    public void SaveSRAM(string userName, string romName, byte[] sramData)
    {
        var userSaveDir = GetUserSaveDir(userName);
        EnsureDirectoryExists(userSaveDir);

        var safeName = SanitizeFileName(romName);
        var filePath = Path.Combine(userSaveDir, $"{safeName}.sav");

        try
        {
            AtomicFileWriter.WriteAllBytes(filePath, sramData);
            _logger.LogDebug("SRAM 存档已保存：{User}/{RomName}（{Size} 字节）",
                userName, romName, sramData.Length);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SRAM 存档保存失败：{User}/{RomName}", userName, romName);
        }
    }

    /// <inheritdoc />
    public byte[]? LoadSRAM(string userName, string romName)
    {
        var userSaveDir = GetUserSaveDir(userName);
        var safeName = SanitizeFileName(romName);
        var filePath = Path.Combine(userSaveDir, $"{safeName}.sav");

        if (!File.Exists(filePath))
            return null;

        try
        {
            var data = File.ReadAllBytes(filePath);
            _logger.LogDebug("SRAM 存档已加载：{User}/{RomName}（{Size} 字节）",
                userName, romName, data.Length);
            return data;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SRAM 存档加载失败：{User}/{RomName}", userName, romName);
            return null;
        }
    }

    // === FDS 磁盘存档 ===

    /// <inheritdoc />
    public void SaveDISK(string userName, string romName, byte[] diskData)
    {
        var userSaveDir = GetUserSaveDir(userName);
        EnsureDirectoryExists(userSaveDir);

        var safeName = SanitizeFileName(romName);
        var filePath = Path.Combine(userSaveDir, $"{safeName}.dsk");

        try
        {
            AtomicFileWriter.WriteAllBytes(filePath, diskData);
            _logger.LogDebug("FDS 磁盘存档已保存：{User}/{RomName}（{Size} 字节）",
                userName, romName, diskData.Length);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FDS 磁盘存档保存失败：{User}/{RomName}", userName, romName);
        }
    }

    // === 旧格式迁移 ===

    /// <inheritdoc />
    public void MigrateFromFlatFormat()
    {
        var markerPath = Path.Combine(_stateDir, MigrationMarker);
        if (File.Exists(markerPath))
        {
            _logger.LogDebug("存档迁移标记已存在，跳过迁移");
            return;
        }

        if (!Directory.Exists(_stateDir))
        {
            // 无存档目录，直接标记
            File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
            return;
        }

        try
        {
            var flatFiles = Directory.GetFiles(_stateDir, "*_slot*.vns");
            if (flatFiles.Length == 0)
            {
                File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
                return;
            }

            _logger.LogInformation("开始迁移 {Count} 个旧格式存档文件...", flatFiles.Length);

            foreach (var flatFile in flatFiles)
            {
                try
                {
                    // 文件名格式：{romId}_slot{n}.vns
                    var fileName = Path.GetFileNameWithoutExtension(flatFile); // {romId}_slot{n}
                    var lastUnderscore = fileName.LastIndexOf("_slot");
                    if (lastUnderscore < 0) continue;

                    var romId = fileName[..lastUnderscore];
                    var slotStr = fileName[(lastUnderscore + "_slot".Length)..];

                    if (!int.TryParse(slotStr, out var slotIndex)) continue;

                    // 目标路径：data/state/Default/{romId}/slot_{n}.vns
                    var destDir = GetStateRomDir("Default", romId);
                    EnsureDirectoryExists(destDir);
                    var destPath = Path.Combine(destDir, $"slot_{slotIndex}.vns");

                    if (!File.Exists(destPath))
                    {
                        File.Move(flatFile, destPath);
                        _logger.LogDebug("已迁移：{Src} → {Dest}", flatFile, destPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "迁移文件失败：{File}", flatFile);
                }
            }

            // 迁移 meta.json 文件
            var metaFiles = Directory.GetFiles(_stateDir, "*_meta.json");
            foreach (var metaFile in metaFiles)
            {
                try
                {
                    var fileName = Path.GetFileNameWithoutExtension(metaFile); // {romId}_meta
                    var romId = fileName[..^5]; // 去掉 "_meta"

                    var destDir = GetStateRomDir("Default", romId);
                    EnsureDirectoryExists(destDir);
                    var destPath = Path.Combine(destDir, "meta.json");

                    if (!File.Exists(destPath))
                    {
                        File.Move(metaFile, destPath);
                        _logger.LogDebug("已迁移 meta：{Src} → {Dest}", metaFile, destPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "迁移 meta 文件失败：{File}", metaFile);
                }
            }

            File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
            _logger.LogInformation("旧格式存档迁移完成");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "存档迁移失败");
        }
    }

    // === 路径方法 ===

    private string GetStateRomDir(string userName, string romId)
        => SafeStoragePath.CombineUnderRoot(_stateDir, userName, romId);

    private string GetSlotFilePath(string userName, string romId, int slotIndex)
        => Path.Combine(GetStateRomDir(userName, romId), $"slot_{slotIndex}.vns");

    private string GetMetaFilePath(string userName, string romId)
        => Path.Combine(GetStateRomDir(userName, romId), "meta.json");

    private string GetUserSaveDir(string userName)
        => SafeStoragePath.CombineUnderRoot(_saveDir, userName);

    private string GetMetaCacheKey(string userName, string romId)
        => $"{userName}|{romId}";

    // === 元数据管理 ===

    private void UpdateSlotMeta(string userName, string romId, int slotIndex, SaveSlotInfo info)
    {
        var slots = LoadSlotMeta(userName, romId);

        lock (slots)
        {
            var existing = slots.Find(s => s.SlotIndex == slotIndex);
            if (existing != null)
            {
                existing.SavedAt = info.SavedAt;
                existing.FrameCount = info.FrameCount;
                existing.GameName = info.GameName ?? existing.GameName;
                existing.RomId = info.RomId ?? existing.RomId;
                existing.FileSize = info.FileSize;
                existing.ThumbnailData = info.ThumbnailData;
            }
            else
            {
                slots.Add(info);
            }
        }

        SaveSlotMeta(userName, romId, slots);
    }

    private void RemoveSlotFromMeta(string userName, string romId, int slotIndex)
    {
        var slots = LoadSlotMeta(userName, romId);
        lock (slots)
        {
            slots.RemoveAll(s => s.SlotIndex == slotIndex);
        }
        SaveSlotMeta(userName, romId, slots);
    }

    private List<SaveSlotInfo> LoadSlotMeta(string userName, string romId)
    {
        var key = GetMetaCacheKey(userName, romId);

        if (_slotMetaCache.TryGetValue(key, out var cached))
            return cached;

        var metaPath = GetMetaFilePath(userName, romId);
        if (!File.Exists(metaPath))
        {
            return _slotMetaCache.GetOrAdd(key, _ => new List<SaveSlotInfo>());
        }

        try
        {
            var json = File.ReadAllText(metaPath);
            var slots = JsonSerializer.Deserialize<List<SaveSlotInfo>>(json, s_jsonOptions)
                        ?? new List<SaveSlotInfo>();
            return _slotMetaCache.GetOrAdd(key, slots);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "加载槽位元数据失败：{User}/{RomId}", userName, romId);
            return _slotMetaCache.GetOrAdd(key, _ => new List<SaveSlotInfo>());
        }
    }

    private void SaveSlotMeta(string userName, string romId, List<SaveSlotInfo> slots)
    {
        var key = GetMetaCacheKey(userName, romId);
        _slotMetaCache[key] = slots;

        var stateRomDir = GetStateRomDir(userName, romId);
        EnsureDirectoryExists(stateRomDir);

        var metaPath = GetMetaFilePath(userName, romId);
        try
        {
            var json = JsonSerializer.Serialize(slots, s_jsonOptions);
            AtomicFileWriter.WriteAllText(metaPath, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "保存槽位元数据失败：{User}/{RomId}", userName, romId);
        }
    }

    // === 联机房间存档 ===

    /// <inheritdoc />
    public void SaveRoomState(string roomId, string romId, byte[] stateData)
    {
        var roomDir = GetRoomStateDir(roomId, romId);
        EnsureDirectoryExists(roomDir);
        var filePath = Path.Combine(roomDir, "state.vns");

        try
        {
            AtomicFileWriter.WriteAllBytes(filePath, stateData);
            _logger.LogDebug("房间存档已保存：Room={RoomId}, RomId={RomId}（{Size} 字节）",
                roomId, romId, stateData.Length);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "房间存档保存失败：Room={RoomId}", roomId);
        }
    }

    /// <inheritdoc />
    public byte[]? LoadRoomState(string roomId, string romId)
    {
        var filePath = Path.Combine(GetRoomStateDir(roomId, romId), "state.vns");
        if (!File.Exists(filePath))
            return null;

        try
        {
            var data = File.ReadAllBytes(filePath);
            _logger.LogDebug("房间存档已加载：Room={RoomId}（{Size} 字节）", roomId, data.Length);
            return data;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "房间存档加载失败：Room={RoomId}", roomId);
            return null;
        }
    }

    /// <inheritdoc />
    public void DeleteRoomState(string roomId)
    {
        var roomDir = GetRoomDir(roomId);
        if (!Directory.Exists(roomDir))
            return;

        try
        {
            Directory.Delete(roomDir, recursive: true);
            _logger.LogInformation("房间存档目录已删除：Room={RoomId}", roomId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除房间存档目录失败：Room={RoomId}", roomId);
        }
    }

    /// <inheritdoc />
    public void MigrateRoomSavesToUser(string roomId, string romId, string userName)
    {
        var roomStateDir = GetRoomStateDir(roomId, romId);
        if (!Directory.Exists(roomStateDir))
        {
            _logger.LogDebug("无房间存档需要迁移：Room={RoomId}", roomId);
            return;
        }

        try
        {
            var userStateDir = GetStateRomDir(userName, romId);
            EnsureDirectoryExists(userStateDir);

            // 将房间存档文件复制到用户目录（找到空闲槽位）
            var roomStatePath = Path.Combine(roomStateDir, "state.vns");
            if (!File.Exists(roomStatePath))
                return;

            // 使用槽位 9（自动存档槽位）作为迁移目标，避免覆盖手动存档
            var destPath = Path.Combine(userStateDir, "slot_9.vns");
            File.Copy(roomStatePath, destPath, overwrite: true);

            _logger.LogInformation(
                "房间存档已迁移至用户：Room={RoomId} → User={UserName}/{RomId} Slot#9",
                roomId, userName, romId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "迁移房间存档失败：Room={RoomId} → User={UserName}", roomId, userName);
        }

        // 迁移后清理房间存档
        DeleteRoomState(roomId);
    }

    // === 用户数据清理 ===

    public void DeleteUserStates(string userName)
    {
        var userStateDir = SafeStoragePath.CombineUnderRoot(_stateDir, userName);
        if (Directory.Exists(userStateDir))
        {
            try
            {
                Directory.Delete(userStateDir, recursive: true);
                _logger.LogInformation("已删除用户即时存档目录：{Dir}", userStateDir);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除用户即时存档目录失败：{Dir}", userStateDir);
                throw;
            }
        }
    }

    public void DeleteUserSram(string userName)
    {
        var userSaveDir = SafeStoragePath.CombineUnderRoot(_saveDir, userName);
        if (Directory.Exists(userSaveDir))
        {
            try
            {
                Directory.Delete(userSaveDir, recursive: true);
                _logger.LogInformation("已删除用户 SRAM 存档目录：{Dir}", userSaveDir);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除用户 SRAM 存档目录失败：{Dir}", userSaveDir);
                throw;
            }
        }
    }

    // === 房间路径 ===

    private string GetRoomDir(string roomId)
        => SafeStoragePath.CombineUnderRoot(
            Path.Combine(_env.ContentRootPath, "data", "rooms"), roomId);

    private string GetRoomStateDir(string roomId, string romId)
        => SafeStoragePath.CombineUnderRoot(GetRoomDir(roomId), "state", romId);

    // === 工具方法 ===

    private static void EnsureDirectoryExists(string path)
    {
        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new char[name.Length];
        for (int i = 0; i < name.Length; i++)
        {
            sanitized[i] = invalid.Contains(name[i]) ? '_' : name[i];
        }
        return new string(sanitized);
    }
}
