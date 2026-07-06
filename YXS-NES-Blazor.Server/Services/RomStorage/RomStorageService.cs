using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.RomStorage;

/// <summary>
/// ROM 文件存储服务。
/// 负责 ROM 上传、内存缓存、磁盘持久化及元数据索引管理。
/// ROM 文件存储于 {ContentRoot}/data/roms/，元数据索引存储于 roms_metadata.json。
/// </summary>
public class RomStorageService : IRomStorageService
{
    private readonly ILogger<RomStorageService> _logger;
    private readonly string _romsDir;
    private readonly string _metadataPath;
    private readonly string _rootPath;

    /// <summary>ROM 字节内存缓存（romId → 字节数组），避免每次访问读取磁盘</summary>
    private readonly ConcurrentDictionary<string, byte[]> _romCache = new();

    /// <summary>ROM 元数据索引（romId → RomFileInfo），内存镜像 of roms_metadata.json</summary>
    private readonly ConcurrentDictionary<string, RomFileInfo> _romIndex = new();

    /// <summary>缓存总字节数（用于 LRU 淘汰决策）</summary>
    private long _cachedBytes;

    /// <summary>ROM 缓存上限（100MB），超出时淘汰最旧条目</summary>
    private const long MaxCachedBytes = 100 * 1024 * 1024;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public RomStorageService(ILogger<RomStorageService> logger, IWebHostEnvironment env)
    {
        _logger = logger;
        _rootPath = env.ContentRootPath;
        _romsDir = Path.Combine(_rootPath, "data", "roms");
        _metadataPath = Path.Combine(_romsDir, "roms_metadata.json");

        // 确保 ROM 存储目录存在
        if (!Directory.Exists(_romsDir))
            Directory.CreateDirectory(_romsDir);

        // 从磁盘恢复元数据索引（支持应用重启后 ROM 列表不丢失）
        LoadMetadata();
    }

    // === 公共接口 ===

    /// <summary>
    /// 上传 ROM 文件。验证头部格式 → 写入磁盘 → 内存缓存 → 更新元数据索引。
    /// </summary>
    public async Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream)
    {
        // 1. 读取全部字节
        byte[] romBytes;
        using (var ms = new MemoryStream())
        {
            await fileStream.CopyToAsync(ms);
            romBytes = ms.ToArray();
        }

        // 2. 验证 ROM 头部（支持 iNES、FDS、NSF 三种格式）
        var headerInfo = RomParser.ParseHeader(romBytes);
        if (!headerInfo.IsValid)
        {
            _logger.LogWarning("ROM 上传被拒绝：格式无效（{FileName}，{Size} 字节）", fileName, romBytes.Length);
            return new RomUploadResult
            {
                Success = false,
                ErrorMessage = "不支持的 ROM 格式。仅支持 iNES (.nes)、FDS (.fds) 和 NSF (.nsf) 格式。"
            };
        }

        // 3. 生成 romId（GUID 前 8 位）
        var romId = Guid.NewGuid().ToString("N")[..8];

        // 4. 写入磁盘
        var filePath = Path.Combine(_romsDir, $"{romId}.nes");
        await File.WriteAllBytesAsync(filePath, romBytes);

        // 5. 补充头部信息
        headerInfo.GameName ??= Path.GetFileNameWithoutExtension(fileName);
        headerInfo.Region = RomParser.DetectRegion(fileName);

        // 6. 创建 RomFileInfo 并更新缓存
        var romInfo = new RomFileInfo
        {
            RomId = romId,
            FileName = fileName,
            FileSize = romBytes.Length,
            GameName = headerInfo.GameName,
            UploadedAt = DateTime.Now,
            HeaderInfo = headerInfo
        };

        // 5.5 检查缓存上限，必要时淘汰最旧条目
        EnsureCacheCapacity(romBytes.Length);

        _romCache[romId] = romBytes;
        _romIndex[romId] = romInfo;
        Interlocked.Add(ref _cachedBytes, romBytes.Length);

        // 7. 持久化元数据索引
        SaveMetadata();

        _logger.LogInformation(
            "ROM 上传成功：{RomId}，{GameName}，Mapper #{Mapper}，{Size}KB",
            romId, headerInfo.GameName, headerInfo.MapperNo, romBytes.Length / 1024);

        return new RomUploadResult
        {
            Success = true,
            RomId = romId,
            HeaderInfo = headerInfo
        };
    }

    /// <summary>
    /// 打开 ROM 数据流（从内存缓存读取，重启后回退到磁盘加载）。
    /// </summary>
    /// <returns>ROM 字节的只读 MemoryStream，若未找到则返回 null</returns>
    public Task<Stream?> OpenRomStreamAsync(string romId)
    {
        var bytes = GetOrLoadRomBytes(romId);
        if (bytes == null)
            return Task.FromResult<Stream?>(null);

        // 返回不可写的 MemoryStream（避免调用方修改缓存内容）
        return Task.FromResult<Stream?>(new MemoryStream(bytes, writable: false));
    }

    /// <summary>
    /// 获取 ROM 列表，按上传时间倒序排列。
    /// </summary>
    public List<RomFileInfo> GetRomList()
    {
        return _romIndex.Values
            .OrderByDescending(r => r.UploadedAt)
            .ToList();
    }

    /// <summary>
    /// 获取指定 ROM 的元数据信息。
    /// </summary>
    public RomFileInfo? GetRomInfo(string romId)
    {
        _romIndex.TryGetValue(romId, out var info);
        return info;
    }

    /// <summary>
    /// 标记 ROM 为加载失败（不兼容的 Mapper 或损坏的文件）。
    /// 失败 ROM 保留在库中但显示错误标识，用户可手动删除。
    /// </summary>
    public void MarkAsFailed(string romId)
    {
        if (_romIndex.TryGetValue(romId, out var info))
        {
            info.IsLoadable = false;
            SaveMetadata();
            _logger.LogWarning("ROM 已标记为不兼容：{RomId}，{GameName}", romId, info.GameName);
        }
    }

    /// <summary>
    /// 删除 ROM：清除内存缓存 → 删除磁盘文件 → 更新元数据索引。
    /// </summary>
    public Task DeleteRomAsync(string romId)
    {
        _logger.LogInformation("删除 ROM：{RomId}", romId);

        // 清除内存缓存
        if (_romCache.TryRemove(romId, out var cachedBytes))
            Interlocked.Add(ref _cachedBytes, -cachedBytes.Length);
        _romIndex.TryRemove(romId, out _);

        // 删除磁盘文件
        var filePath = Path.Combine(_romsDir, $"{romId}.nes");
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除 ROM 文件失败：{Path}", filePath);
        }

        // 更新元数据索引
        SaveMetadata();

        return Task.CompletedTask;
    }

    /// <summary>
    /// 解析 ROM 头部信息。优先从元数据缓存获取，其次从内存缓存/磁盘加载后解析。
    /// </summary>
    public RomHeaderInfo? ParseRomHeader(string romId)
    {
        // 优先从元数据索引获取
        if (_romIndex.TryGetValue(romId, out var info) && info.HeaderInfo?.IsValid == true)
            return info.HeaderInfo;

        // 回退：从 ROM 字节重新解析
        var bytes = GetOrLoadRomBytes(romId);
        if (bytes == null)
            return null;

        var headerInfo = RomParser.ParseHeader(bytes);
        return headerInfo.IsValid ? headerInfo : null;
    }

    /// <summary>
    /// 获取 ROM 原始字节数组。优先从内存缓存获取，缓存未命中时从磁盘加载。
    /// </summary>
    public byte[]? GetRomBytes(string romId)
    {
        return GetOrLoadRomBytes(romId);
    }

    // === 私有方法 ===

    /// <summary>
    /// 从 roms_metadata.json 恢复元数据索引（应用重启后）。
    /// </summary>
    private void LoadMetadata()
    {
        if (!File.Exists(_metadataPath))
            return;

        try
        {
            var json = File.ReadAllText(_metadataPath);
            var list = JsonSerializer.Deserialize<List<RomFileInfo>>(json, s_jsonOptions);
            if (list != null)
            {
                foreach (var item in list)
                {
                    if (!string.IsNullOrEmpty(item.RomId))
                        _romIndex[item.RomId] = item;
                }
                _logger.LogInformation("从磁盘恢复 ROM 元数据：{Count} 个 ROM", list.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ROM 元数据文件损坏，从空索引开始：{Path}", _metadataPath);
        }
    }

    /// <summary>
    /// 将内存中的元数据索引序列化写入 roms_metadata.json。
    /// </summary>
    private void SaveMetadata()
    {
        try
        {
            var list = _romIndex.Values.ToList();
            var json = JsonSerializer.Serialize(list, s_jsonOptions);
            File.WriteAllText(_metadataPath, json);
        }
        catch
        {
            // 尽力而为——服务内存缓存仍然有效
        }
    }

    /// <summary>
    /// 获取 ROM 字节：先查内存缓存，未命中时从磁盘加载（并回写缓存）。
    /// </summary>
    private byte[]? GetOrLoadRomBytes(string romId)
    {
        if (_romCache.TryGetValue(romId, out var bytes))
            return bytes;

        // 缓存未命中，尝试从磁盘加载（应用重启后首次访问）
        var filePath = Path.Combine(_romsDir, $"{romId}.nes");
        if (!File.Exists(filePath))
            return null;

        try
        {
            bytes = File.ReadAllBytes(filePath);
            EnsureCacheCapacity(bytes.Length);
            _romCache[romId] = bytes;
            Interlocked.Add(ref _cachedBytes, bytes.Length);
            _logger.LogDebug("ROM 从磁盘加载到缓存：{RomId}（{Size}KB）", romId, bytes.Length / 1024);
            return bytes;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "从磁盘加载 ROM 失败：{Path}", filePath);
            return null;
        }
    }

    /// <summary>
    /// 确保缓存有足够空间容纳新 ROM。若超出上限则淘汰最旧条目（FIFO）。
    /// </summary>
    private void EnsureCacheCapacity(long incomingSize)
    {
        while (_cachedBytes + incomingSize > MaxCachedBytes && !_romCache.IsEmpty)
        {
            // 淘汰最早加入缓存的条目（ConcurrentDictionary 迭代顺序近似插入顺序）
            string? oldestKey = null;
            foreach (var kv in _romCache)
            {
                oldestKey = kv.Key;
                break;
            }
            if (oldestKey != null && _romCache.TryRemove(oldestKey, out var evicted))
            {
                Interlocked.Add(ref _cachedBytes, -evicted.Length);
                _logger.LogDebug("ROM 缓存淘汰：{RomId}（{Size}KB）→ 释放空间", oldestKey, evicted.Length / 1024);
            }
            else break; // 安全防护：无法移除任何条目时退出
        }
    }

    // === 用户收藏 ===

    private static readonly JsonSerializerOptions s_favJsonOptions = new() { WriteIndented = true };

    private string GetFavoritesPath(string userName)
        => Path.Combine(_rootPath, "data", "users", userName, "rom_favorites.json");

    public List<string> GetFavorites(string userName)
    {
        var path = GetFavoritesPath(userName);
        if (!File.Exists(path)) return [];

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void AddFavorite(string userName, string romId)
    {
        var favs = GetFavorites(userName);
        if (!favs.Contains(romId))
        {
            favs.Add(romId);
            WriteFavorites(userName, favs);
        }
    }

    public void RemoveFavorite(string userName, string romId)
    {
        var favs = GetFavorites(userName);
        if (favs.Remove(romId))
            WriteFavorites(userName, favs);
    }

    public bool IsFavorite(string userName, string romId)
        => GetFavorites(userName).Contains(romId);

    private void WriteFavorites(string userName, List<string> favs)
    {
        var path = GetFavoritesPath(userName);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(favs, s_favJsonOptions);
        File.WriteAllText(path, json);
    }

    // === 游玩历史 ===

    private string GetHistoryPath(string userName)
        => Path.Combine(_rootPath, "data", "users", userName, "rom_history.json");

    public List<PlayHistoryEntry> GetPlayHistory(string userName)
    {
        var path = GetHistoryPath(userName);
        if (!File.Exists(path)) return [];

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<PlayHistoryEntry>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void AddPlayHistory(string userName, string romId, int durationSeconds)
    {
        var history = GetPlayHistory(userName);

        // 去重：同一 romId 只保留最新一条
        history.RemoveAll(h => h.RomId == romId);
        history.Insert(0, new PlayHistoryEntry
        {
            RomId = romId,
            PlayedAt = DateTime.UtcNow,
            DurationSeconds = durationSeconds
        });

        // 上限 20 条
        if (history.Count > 20)
            history = history.Take(20).ToList();

        var path = GetHistoryPath(userName);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(history, s_favJsonOptions);
        File.WriteAllText(path, json);
    }
}
