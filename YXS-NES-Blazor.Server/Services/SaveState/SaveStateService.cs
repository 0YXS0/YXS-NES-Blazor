using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.SaveState;

/// <summary>
/// 存档管理服务。
/// 管理即时存档（10 个槽位 0-9）、SRAM 电池存档的持久化读写，
/// 以及槽位元数据索引的维护。
/// </summary>
public class SaveStateService : ISaveStateService
{
    private readonly ILogger<SaveStateService> _logger;
    private readonly string _stateDir;
    private readonly string _saveDir;

    /// <summary>
    /// 槽位元数据缓存（romId → 槽位列表），应用运行期间的内存镜像。
    /// </summary>
    private readonly ConcurrentDictionary<string, List<SaveSlotInfo>> _slotMetaCache = new();

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public SaveStateService(ILogger<SaveStateService> logger, IWebHostEnvironment env)
    {
        _logger = logger;
        _stateDir = Path.Combine(env.ContentRootPath, "data", "state");
        _saveDir = Path.Combine(env.ContentRootPath, "data", "save");

        // 确保存储目录存在
        EnsureDirectoryExists(_stateDir);
        EnsureDirectoryExists(_saveDir);
    }

    // === 即时存档 ===

    /// <summary>
    /// 将状态数据保存到指定槽位。写入 .vns 文件并更新槽位元数据。
    /// </summary>
    public void SaveToSlot(string romId, int slotIndex, byte[] stateData, string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0)
    {
        if (slotIndex < 0 || slotIndex > 9)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), "槽位索引必须在 0-9 之间。");

        EnsureDirectoryExists(_stateDir);

        // 写入 .vns 文件
        var filePath = GetSlotFilePath(romId, slotIndex);
        File.WriteAllBytes(filePath, stateData);

        // 更新槽位元数据
        UpdateSlotMeta(romId, slotIndex, new SaveSlotInfo
        {
            SlotIndex = slotIndex,
            SavedAt = DateTime.Now,
            FrameCount = frameCount,
            FileSize = stateData.Length,
            GameName = gameName,
            RomId = romId,
            ThumbnailData = thumbnailBase64
        });

        _logger.LogDebug(
            "存档已保存：{RomId} Slot#{Slot}（{Size}KB）→ {Path}",
            romId, slotIndex, stateData.Length / 1024, filePath);
    }

    /// <summary>
    /// 从指定槽位加载状态数据。若文件不存在则返回 null。
    /// </summary>
    /// <param name="romId">ROM 标识符</param>
    /// <param name="slotIndex">槽位编号（0-9）</param>
    /// <returns>状态数据字节数组，不存在时返回 null</returns>
    public byte[]? LoadFromSlot(string romId, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex > 9)
            return null;

        var filePath = GetSlotFilePath(romId, slotIndex);
        if (!File.Exists(filePath))
        {
            _logger.LogDebug("读档失败：{RomId} Slot#{Slot} 文件不存在", romId, slotIndex);
            return null;
        }

        try
        {
            var data = File.ReadAllBytes(filePath);
            _logger.LogDebug("读档成功：{RomId} Slot#{Slot}（{Size}KB）", romId, slotIndex, data.Length / 1024);
            return data;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读档失败：{RomId} Slot#{Slot}", romId, slotIndex);
            return null;
        }
    }

    /// <summary>
    /// 删除指定槽位的存档文件，并更新元数据。
    /// </summary>
    /// <param name="romId">ROM 标识符</param>
    /// <param name="slotIndex">槽位编号（0-9）</param>
    public void DeleteSlot(string romId, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex > 9)
            return;

        var filePath = GetSlotFilePath(romId, slotIndex);
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
                _logger.LogDebug("存档已删除：{RomId} Slot#{Slot}", romId, slotIndex);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除存档文件失败：{Path}", filePath);
        }

        // 从元数据中移除该槽位记录
        RemoveSlotFromMeta(romId, slotIndex);
    }

    /// <summary>
    /// 获取指定 ROM 的所有槽位信息。
    /// </summary>
    /// <param name="romId">ROM 标识符</param>
    /// <returns>槽位信息列表（仅包含已有存档的槽位）</returns>
    public List<SaveSlotInfo> GetSlotsForRom(string romId)
    {
        // 确保元数据反映了磁盘上的实际文件状态
        var slots = LoadSlotMeta(romId);

        // 过滤：只保留文件实际存在的槽位
        return slots
            .Where(s =>
            {
                var filePath = GetSlotFilePath(romId, s.SlotIndex);
                var exists = File.Exists(filePath);
                // 更新实际文件大小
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

    // === 导出 / 导入 ===

    /// <summary>
    /// 导出指定槽位的完整 .vns 文件字节。若文件不存在则返回 null。
    /// </summary>
    /// <param name="romId">ROM 标识符</param>
    /// <param name="slotIndex">槽位编号（0-9）</param>
    /// <returns>.vns 文件完整字节，不存在时返回 null</returns>
    public byte[]? ExportSlot(string romId, int slotIndex)
    {
        return LoadFromSlot(romId, slotIndex);
    }

    /// <summary>
    /// 将外部存档数据导入到指定槽位，覆盖已有存档。
    /// </summary>
    /// <param name="romId">ROM 标识符</param>
    /// <param name="slotIndex">槽位编号（0-9）</param>
    /// <param name="data">外部 .vns 文件字节</param>
    public void ImportSlot(string romId, int slotIndex, byte[] data)
    {
        SaveToSlot(romId, slotIndex, data);
    }

    // === SRAM 电池存档 ===

    /// <summary>
    /// 保存 SRAM 电池存档到 data/save/{romName}.sav。
    /// </summary>
    /// <param name="romName">ROM 名称（用作文件名）</param>
    /// <param name="sramData">SRAM 数据</param>
    public void SaveSRAM(string romName, byte[] sramData)
    {
        EnsureDirectoryExists(_saveDir);

        // 清理 ROM 名称中的非法文件名字符
        var safeName = SanitizeFileName(romName);
        var filePath = Path.Combine(_saveDir, $"{safeName}.sav");

        try
        {
            File.WriteAllBytes(filePath, sramData);
            _logger.LogDebug("SRAM 存档已保存：{RomName}（{Size} 字节）→ {Path}", romName, sramData.Length, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SRAM 存档保存失败：{RomName}", romName);
        }
    }

    /// <summary>
    /// 加载 SRAM 电池存档。若文件不存在则返回 null。
    /// </summary>
    /// <param name="romName">ROM 名称</param>
    /// <returns>SRAM 数据字节数组，不存在时返回 null</returns>
    public byte[]? LoadSRAM(string romName)
    {
        var safeName = SanitizeFileName(romName);
        var filePath = Path.Combine(_saveDir, $"{safeName}.sav");

        if (!File.Exists(filePath))
            return null;

        try
        {
            var data = File.ReadAllBytes(filePath);
            _logger.LogDebug("SRAM 存档已加载：{RomName}（{Size} 字节）", romName, data.Length);
            return data;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SRAM 存档加载失败：{RomName}", romName);
            return null;
        }
    }

    // === 私有方法 ===

    /// <summary>
    /// 获取指定 ROM 和槽位的 .vns 文件完整路径。
    /// </summary>
    private string GetSlotFilePath(string romId, int slotIndex)
    {
        return Path.Combine(_stateDir, $"{romId}_slot{slotIndex}.vns");
    }

    /// <summary>
    /// 获取指定 ROM 的槽位元数据文件路径。
    /// </summary>
    private string GetMetaFilePath(string romId)
    {
        return Path.Combine(_stateDir, $"{romId}_meta.json");
    }

    /// <summary>
    /// 更新指定槽位的元数据：先从内存缓存/磁盘加载现有元数据，
    /// 然后覆盖或新增目标槽位记录，最后持久化到磁盘。
    /// </summary>
    private void UpdateSlotMeta(string romId, int slotIndex, SaveSlotInfo info)
    {
        var slots = LoadSlotMeta(romId);

        // 对单个 romId 的列表加锁（多线程可能同时操作同一 ROM 的不同槽位）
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

        SaveSlotMeta(romId, slots);
    }

    /// <summary>
    /// 从元数据中移除指定槽位的记录。
    /// </summary>
    private void RemoveSlotFromMeta(string romId, int slotIndex)
    {
        var slots = LoadSlotMeta(romId);
        lock (slots)
        {
            slots.RemoveAll(s => s.SlotIndex == slotIndex);
        }
        SaveSlotMeta(romId, slots);
    }

    /// <summary>
    /// 加载指定 ROM 的槽位元数据。优先从内存缓存获取，
    /// 缓存未命中时从磁盘 JSON 文件读取。
    /// </summary>
    private List<SaveSlotInfo> LoadSlotMeta(string romId)
    {
        // 优先内存缓存
        if (_slotMetaCache.TryGetValue(romId, out var cached))
            return cached;

        // 从磁盘加载
        var metaPath = GetMetaFilePath(romId);
        if (!File.Exists(metaPath))
        {
            return _slotMetaCache.GetOrAdd(romId, _ => new List<SaveSlotInfo>());
        }

        try
        {
            var json = File.ReadAllText(metaPath);
            var slots = JsonSerializer.Deserialize<List<SaveSlotInfo>>(json, s_jsonOptions) ?? new List<SaveSlotInfo>();
            return _slotMetaCache.GetOrAdd(romId, slots);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "加载槽位元数据失败：{RomId}", romId);
            return _slotMetaCache.GetOrAdd(romId, _ => new List<SaveSlotInfo>());
        }
    }

    /// <summary>
    /// 将指定 ROM 的槽位元数据持久化到磁盘 JSON 文件。
    /// </summary>
    private void SaveSlotMeta(string romId, List<SaveSlotInfo> slots)
    {
        // 更新内存缓存（ConcurrentDictionary 索引器线程安全）
        _slotMetaCache[romId] = slots;

        var metaPath = GetMetaFilePath(romId);
        try
        {
            var json = JsonSerializer.Serialize(slots, s_jsonOptions);
            File.WriteAllText(metaPath, json);
        }
        catch (Exception ex)
        {
            // 尽力而为——内存缓存仍然有效
            _logger.LogWarning(ex, "保存槽位元数据失败：{RomId}", romId);
        }
    }

    /// <summary>
    /// 确保目标目录存在。
    /// </summary>
    private static void EnsureDirectoryExists(string path)
    {
        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);
    }

    /// <summary>
    /// 清理文件名中的非法路径字符。
    /// </summary>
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
