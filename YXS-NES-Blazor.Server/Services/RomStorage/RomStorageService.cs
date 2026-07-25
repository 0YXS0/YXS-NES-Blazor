using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.RomStorage;

/// <summary>
/// ROM 文件存储服务。
/// 负责 ROM 导入（通过 roms/ 目录 FSW 扫描）、内存缓存、磁盘持久化及元数据索引管理。
/// ROM 文件存储于 {ContentRoot}/data/roms/，元数据索引存储于 roms_metadata.json。
/// </summary>
public class RomStorageService : IRomStorageService
{
    private readonly ILogger<RomStorageService> _logger;
    private readonly string _romsDir;       // {ContentRoot}/data/roms/ — 已入库 ROM 存储目录
    private readonly string _romsWatchDir;  // {ContentRoot}/roms/ — 外部文件监控目录
    private readonly string _metadataPath;
    private readonly string _rootPath;

    /// <summary>ROM 字节内存缓存（romId → 字节数组），避免每次访问读取磁盘</summary>
    private readonly ConcurrentDictionary<string, byte[]> _romCache = new();

    /// <summary>ROM 元数据索引（romId → RomFileInfo），内存镜像 of roms_metadata.json</summary>
    private readonly ConcurrentDictionary<string, RomFileInfo> _romIndex = new();

    /// <summary>缓存总字节数（用于 LRU 淘汰决策）</summary>
    private long _cachedBytes;

    // === 文件系统监控 ===

    /// <summary>SHA-256 哈希 → romId 去重索引</summary>
    private readonly ConcurrentDictionary<string, string> _hashIndex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>源文件绝对路径 → romId 索引</summary>
    private readonly ConcurrentDictionary<string, string> _sourcePathIndex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>文件系统监控器</summary>
    private FileSystemWatcher? _watcher;

    /// <summary>120s 保底轮询定时器</summary>
    private Timer? _fallbackTimer;

    /// <summary>扫描进行中标记（Interlocked 防止并发扫描）</summary>
    private volatile int _isScanning;

    /// <summary>ROM 库变更事件（文件扫描完成后触发）</summary>
    public event Action? OnRomLibraryChanged;

    /// <summary>触发库变更通知（供内部扫描器调用）</summary>
    public void NotifyRomLibraryChanged() => OnRomLibraryChanged?.Invoke();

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
        _romsWatchDir = Path.Combine(_rootPath, "roms");
        _metadataPath = Path.Combine(_romsDir, "roms_metadata.json");

        // 确保 ROM 存储目录存在
        if (!Directory.Exists(_romsDir))
            Directory.CreateDirectory(_romsDir);

        // 从磁盘恢复元数据索引（支持应用重启后 ROM 列表不丢失）
        LoadMetadata();

        // 构建哈希索引（已有文件哈希条目）
        RebuildHashIndex();
    }

    /// <summary>从现有索引重建哈希索引（重启后恢复去重表）</summary>
    private void RebuildHashIndex()
    {
        foreach (var (romId, info) in _romIndex)
        {
            if (!string.IsNullOrEmpty(info.FileHash))
                _hashIndex[info.FileHash] = romId;
            if (!string.IsNullOrEmpty(info.SourceFilePath))
                _sourcePathIndex[info.SourceFilePath] = romId;
        }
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
    /// 删除 ROM：检查使用计数 → 清除内存缓存 → 删除磁盘文件（先移除只读属性） → 更新索引。
    /// 正在运行的 ROM 标记 IsLoadable=false 而不删除文件。
    /// </summary>
    public Task DeleteRomAsync(string romId)
    {
        _logger.LogInformation("删除 ROM：{RomId}", romId);

        // 使用中保护：标记不可加载但不删除文件
        if (_usageCounts.TryGetValue(romId, out var count) && count > 0)
        {
            _logger.LogWarning("ROM 正在使用中（{Count} 个引用），标记为不可加载：{RomId}", count, romId);
            if (_romIndex.TryGetValue(romId, out var info))
                info.IsLoadable = false;
            SaveMetadata();
            return Task.CompletedTask;
        }

        // 清除内存缓存
        if (_romCache.TryRemove(romId, out var cachedBytes))
            Interlocked.Add(ref _cachedBytes, -cachedBytes.Length);
        _romIndex.TryRemove(romId, out var removedInfo);

        // 从哈希 / 路径索引中移除
        if (removedInfo?.FileHash != null)
            _hashIndex.TryRemove(removedInfo.FileHash, out _);
        if (removedInfo?.SourceFilePath != null)
            _sourcePathIndex.TryRemove(removedInfo.SourceFilePath, out _);

        // 删除磁盘文件（先移除只读属性）
        var filePath = Path.Combine(_romsDir, $"{romId}.nes");
        try
        {
            if (File.Exists(filePath))
            {
                File.SetAttributes(filePath, FileAttributes.Normal);
                File.Delete(filePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除 ROM 文件失败：{Path}", filePath);
        }

        // 更新元数据索引
        SaveMetadata();

        return Task.CompletedTask;
    }

    // === 文件系统监控 ===

    /// <summary>
    /// 启动文件系统监控。创建 roms/ 和 data/roms/ 目录，初始化 FSW + 120s 保底定时器。
    /// 首次扫描在后台执行，不阻塞启动。
    /// </summary>
    public Task StartMonitoringAsync()
    {
        // 确保目录存在
        if (!Directory.Exists(_romsWatchDir))
            Directory.CreateDirectory(_romsWatchDir);
        if (!Directory.Exists(_romsDir))
            Directory.CreateDirectory(_romsDir);

        _logger.LogInformation("ROM 文件系统监控启动：WatchDir={WatchDir}, StoreDir={StoreDir}",
            _romsWatchDir, _romsDir);

        // 后台首次全量扫描（不阻塞启动）
        _ = Task.Run(async () =>
        {
            try
            {
                await FullScanAsync();
                OnRomLibraryChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "首次 ROM 全量扫描异常");
            }
        });

        // 初始化 FileSystemWatcher
        try
        {
            _watcher = new FileSystemWatcher(_romsWatchDir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                Filter = "*.*",  // .NET FSW 不支持分号分隔多过滤器，用 "*.*" + 代码中 IsRomFile 检查
                IncludeSubdirectories = false,
                EnableRaisingEvents = false
            };

            _watcher.Created += OnFileCreated;
            _watcher.Deleted += OnFileDeleted;
            _watcher.Changed += OnFileChanged;
            _watcher.Renamed += OnFileRenamed;
            _watcher.Error += OnWatcherError;

            _watcher.EnableRaisingEvents = true;
            _logger.LogInformation("FileSystemWatcher 已启动：{Path}", _romsWatchDir);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FileSystemWatcher 初始化失败（不影响定时扫描回退）");
        }

        // 120s 保底定时器（async void 包裹避免阻塞 Timer 线程池）
        _fallbackTimer = new Timer(_ =>
        {
            if (Interlocked.CompareExchange(ref _isScanning, 1, 0) == 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await LightweightCheckAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "LightweightCheck 定时扫描异常");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _isScanning, 0);
                    }
                });
            }
        }, null, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(120));

        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止文件系统监控。释放 FSW 和定时器资源。
    /// </summary>
    public Task StopMonitoringAsync()
    {
        _logger.LogInformation("ROM 文件系统监控停止");

        // 停止并释放 FSW
        if (_watcher != null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFileCreated;
                _watcher.Deleted -= OnFileDeleted;
                _watcher.Changed -= OnFileChanged;
                _watcher.Renamed -= OnFileRenamed;
                _watcher.Error -= OnWatcherError;
                _watcher.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FileSystemWatcher 释放异常");
            }
            _watcher = null;
        }

        // 停止并释放定时器
        _fallbackTimer?.Dispose();
        _fallbackTimer = null;

        return Task.CompletedTask;
    }

    // === 全量扫描与轻量检查 ===

    /// <summary>
    /// 全量扫描 roms/ 目录：枚举所有文件 → SHA-256 去重 → 导入新 ROM。
    /// </summary>
    private async Task FullScanAsync()
    {
        if (Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0)
        {
            _logger.LogDebug("FullScanAsync 跳过：已有扫描进行中");
            return;
        }

        try
        {
            _logger.LogInformation("开始全量 ROM 扫描：{Dir}", _romsWatchDir);

            if (!Directory.Exists(_romsWatchDir))
            {
                Directory.CreateDirectory(_romsWatchDir);
                return;
            }

            var files = Directory.EnumerateFiles(_romsWatchDir, "*.*")
                .Where(f => f.EndsWith(".nes", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".fds", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".nsf", StringComparison.OrdinalIgnoreCase))
                .ToList();

            _logger.LogInformation("发现 {Count} 个候选文件", files.Count);

            int imported = 0, skipped = 0;
            foreach (var filePath in files)
            {
                try
                {
                    if (_sourcePathIndex.ContainsKey(filePath))
                    {
                        skipped++;
                        continue;
                    }

                    if (!await WaitForFileSettle(filePath))
                    {
                        _logger.LogWarning("文件未稳定，跳过：{Path}", filePath);
                        skipped++;
                        continue;
                    }

                    if (await ImportRomFromFileAsync(filePath))
                        imported++;
                    else
                        skipped++;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "导入文件异常：{Path}", filePath);
                    skipped++;
                }
            }

            _logger.LogInformation("全量扫描完成：导入 {Imported}，跳过 {Skipped}", imported, skipped);

            OnRomLibraryChanged?.Invoke();
        }
        finally
        {
            Interlocked.Exchange(ref _isScanning, 0);
        }
    }

    /// <summary>
    /// 轻量级检查：三级指纹验证（File.Exists → Size/Time → SHA-256）以检测现有条目变更，
    /// 然后扫描新文件。采用"先收集后批量处理"模式避免迭代中修改集合。
    /// </summary>
    private async Task LightweightCheckAsync()
    {
        _logger.LogDebug("开始 LightweightCheck 定时扫描");

        var toDelete = new List<string>();
        var toReimport = new List<string>();

        // 1. 验证现有条目（先收集，不修改集合）
        foreach (var (romId, info) in _romIndex)
        {
            try
            {
                if (string.IsNullOrEmpty(info.SourceFilePath))
                    continue;

                var srcPath = info.SourceFilePath;

                if (!File.Exists(srcPath))
                {
                    _logger.LogInformation("源文件已删除：{Path} → 移除 ROM {RomId}", srcPath, romId);
                    toDelete.Add(romId);
                    continue;
                }

                var fi = new FileInfo(srcPath);
                if (fi.Length == info.LastKnownSize &&
                    fi.LastWriteTimeUtc == info.LastKnownWriteTime)
                    continue;

                var hash = ComputeFileHash(srcPath);
                if (hash == info.FileHash)
                {
                    info.LastKnownSize = fi.Length;
                    info.LastKnownWriteTime = fi.LastWriteTimeUtc;
                    continue;
                }

                _logger.LogInformation("源文件已变更：{Path} → 重新导入 ROM {RomId}", srcPath, romId);
                toReimport.Add(srcPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LightweightCheck 检查 ROM {RomId} 异常", romId);
            }
        }

        // 批量处理删除
        foreach (var romId in toDelete)
        {
            try { await DeleteRomAsync(romId); }
            catch (Exception ex) { _logger.LogWarning(ex, "LightweightCheck 批量删除 ROM {RomId} 失败", romId); }
        }

        // 批量处理重新导入
        foreach (var srcPath in toReimport)
        {
            try { await ImportRomFromFileAsync(srcPath); }
            catch (Exception ex) { _logger.LogWarning(ex, "LightweightCheck 批量重新导入 {Path} 失败", srcPath); }
        }

        // 2. 扫描新文件
        if (!Directory.Exists(_romsWatchDir))
            return;

        var files = Directory.EnumerateFiles(_romsWatchDir, "*.*")
            .Where(f => f.EndsWith(".nes", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".fds", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".nsf", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var filePath in files)
        {
            if (_sourcePathIndex.ContainsKey(filePath))
                continue;
            try { await ImportRomFromFileAsync(filePath); }
            catch (Exception ex) { _logger.LogWarning(ex, "LightweightCheck 导入新文件 {Path} 失败", filePath); }
        }
    }

    /// <summary>
    /// SHA-256 流式计算（增量哈希，适合大文件，<500ms/文件）。
    /// </summary>
    private static string ComputeFileHash(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hashBytes = sha256.ComputeHash(stream);
        return Convert.ToHexStringLower(hashBytes);
    }

    /// <summary>
    /// 等待文件写入稳定。检查文件大小在 2s 间隔内不再变化，最多重试一次。
    /// </summary>
    private static async Task<bool> WaitForFileSettle(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return false;

            await Task.Delay(2000);
            if (!File.Exists(filePath)) return false;

            var size1 = new FileInfo(filePath).Length;
            await Task.Delay(500);
            var size2 = new FileInfo(filePath).Length;

            if (size1 == size2) return true;

            await Task.Delay(2000);
            if (!File.Exists(filePath)) return false;
            var size3 = new FileInfo(filePath).Length;
            await Task.Delay(500);
            var size4 = new FileInfo(filePath).Length;
            return size3 == size4;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 从源文件导入 ROM：SHA-256 去重 → ParseHeader 验证 → 复制到 data/roms/{romId}.nes
    /// → 设只读属性 → 更新索引。
    /// </summary>
    private async Task<bool> ImportRomFromFileAsync(string filePath)
    {
        try
        {
            var hash = ComputeFileHash(filePath);
            _logger.LogDebug("文件哈希：{Hash} ← {Path}", hash, filePath);

            // 去重检查
            if (_hashIndex.TryGetValue(hash, out var existingRomId))
            {
                _logger.LogInformation("SHA-256 去重：{Hash} 已存在（RomId={ExistingRomId}），跳过导入", hash, existingRomId);
                _sourcePathIndex[filePath] = existingRomId;
                if (_romIndex.TryGetValue(existingRomId, out var existingInfo))
                {
                    existingInfo.SourceFilePath = filePath;
                    existingInfo.LastKnownSize = new FileInfo(filePath).Length;
                    existingInfo.LastKnownWriteTime = File.GetLastWriteTimeUtc(filePath);
                    SaveMetadata();
                }
                return false;
            }

            var romBytes = await File.ReadAllBytesAsync(filePath);
            var headerInfo = RomParser.ParseHeader(romBytes);
            if (!headerInfo.IsValid)
            {
                _logger.LogWarning("导入被拒绝：格式无效（{Path}，{Size} 字节）", filePath, romBytes.Length);
                return false;
            }

            var romId = Guid.NewGuid().ToString("N")[..8];
            var fileName = Path.GetFileName(filePath);
            headerInfo.GameName ??= Path.GetFileNameWithoutExtension(fileName);
            headerInfo.Region = RomParser.DetectRegion(fileName);

            var fileSysInfo = new FileInfo(filePath);

            var romInfo = new RomFileInfo
            {
                RomId = romId,
                FileName = fileName,
                FileSize = romBytes.Length,
                GameName = headerInfo.GameName,
                UploadedAt = DateTime.Now,
                HeaderInfo = headerInfo,
                SourceFilePath = filePath,
                FileHash = hash,
                LastKnownSize = fileSysInfo.Length,
                LastKnownWriteTime = fileSysInfo.LastWriteTimeUtc
            };

            var destPath = Path.Combine(_romsDir, $"{romId}.nes");
            await File.WriteAllBytesAsync(destPath, romBytes);
            File.SetAttributes(destPath, FileAttributes.ReadOnly);

            EnsureCacheCapacity(romBytes.Length);

            _romCache[romId] = romBytes;
            _romIndex[romId] = romInfo;
            _hashIndex[hash] = romId;
            _sourcePathIndex[filePath] = romId;
            Interlocked.Add(ref _cachedBytes, romBytes.Length);

            SaveMetadata();

            _logger.LogInformation(
                "ROM 导入成功：{RomId}，{GameName}，Mapper #{Mapper}，{Size}KB ← {Path}",
                romId, headerInfo.GameName, headerInfo.MapperNo, romBytes.Length / 1024, filePath);

            OnRomLibraryChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "导入 ROM 文件失败：{Path}", filePath);
            return false;
        }
    }

    // === FSW 事件处理 ===

    private static bool IsRomFile(string path) =>
        path.EndsWith(".nes", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".fds", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".nsf", StringComparison.OrdinalIgnoreCase);

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        if (!IsRomFile(e.FullPath)) return;
        _logger.LogDebug("FSW Created：{Path}", e.FullPath);

        if (Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0)
        {
            _logger.LogDebug("FSW Created 跳过：扫描进行中");
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (!await WaitForFileSettle(e.FullPath))
                {
                    _logger.LogWarning("FSW Created 文件未稳定：{Path}", e.FullPath);
                    return;
                }

                if (!_sourcePathIndex.ContainsKey(e.FullPath))
                    await ImportRomFromFileAsync(e.FullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FSW Created 处理异常：{Path}", e.FullPath);
            }
            finally
            {
                Interlocked.Exchange(ref _isScanning, 0);
            }
        });
    }

    private void OnFileDeleted(object sender, FileSystemEventArgs e)
    {
        if (!IsRomFile(e.FullPath)) return;
        _logger.LogDebug("FSW Deleted：{Path}", e.FullPath);

        if (_sourcePathIndex.TryRemove(e.FullPath, out var romId))
        {
            if (_usageCounts.TryGetValue(romId, out var count) && count > 0)
            {
                _logger.LogWarning("正在运行的 ROM 源文件已删除，标记不可加载：{RomId}", romId);
                if (_romIndex.TryGetValue(romId, out var info))
                    info.IsLoadable = false;
                SaveMetadata();
            }
            else
            {
                _ = DeleteRomAsync(romId);
            }
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!IsRomFile(e.FullPath)) return;
        _logger.LogDebug("FSW Changed：{Path}", e.FullPath);

        if (Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!await WaitForFileSettle(e.FullPath))
                    return;

                if (!_sourcePathIndex.ContainsKey(e.FullPath))
                    await ImportRomFromFileAsync(e.FullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FSW Changed 处理异常：{Path}", e.FullPath);
            }
            finally
            {
                Interlocked.Exchange(ref _isScanning, 0);
            }
        });
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        if (!IsRomFile(e.OldFullPath) && !IsRomFile(e.FullPath)) return;
        _logger.LogDebug("FSW Renamed：{OldPath} → {NewPath}", e.OldFullPath, e.FullPath);

        _sourcePathIndex.TryRemove(e.OldFullPath, out _);

        if (Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!await WaitForFileSettle(e.FullPath))
                    return;

                if (!_sourcePathIndex.ContainsKey(e.FullPath))
                    await ImportRomFromFileAsync(e.FullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FSW Renamed 处理异常：{Path}", e.FullPath);
            }
            finally
            {
                Interlocked.Exchange(ref _isScanning, 0);
            }
        });
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        var ex = e.GetException();
        _logger.LogWarning(ex, "FileSystemWatcher 错误（内部缓冲溢出或 IO 错误）");

        if (Interlocked.CompareExchange(ref _isScanning, 1, 0) == 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await FullScanAsync();
                    OnRomLibraryChanged?.Invoke();
                }
                catch (Exception scanEx)
                {
                    _logger.LogError(scanEx, "FSW 错误后的补偿扫描异常");
                }
                finally
                {
                    Interlocked.Exchange(ref _isScanning, 0);
                }
            });
        }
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
    /// 将内存中的元数据索引序列化写入 roms_metadata.json（原子写入）。
    /// </summary>
    private void SaveMetadata()
    {
        try
        {
            var list = _romIndex.Values.ToList();
            var json = JsonSerializer.Serialize(list, s_jsonOptions);
            var tempPath = _metadataPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _metadataPath, overwrite: true); // 同卷原子替换
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "保存 ROM 元数据失败（内存缓存仍然有效）");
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

    // === 使用计数 ===

    /// <summary>当前 ROM 使用计数（roomId → count），用于防止正在运行的 ROM 被删除</summary>
    private readonly ConcurrentDictionary<string, int> _usageCounts = new();

    /// <summary>
    /// 增加 ROM 使用计数。由 NESRunner 在 CreateAsync 成功后调用。
    /// </summary>
    public void AddUsage(string romId)
    {
        _usageCounts.AddOrUpdate(romId, 1, (_, count) => count + 1);
        _logger.LogDebug("ROM 使用计数 +1：{RomId} → {Count}", romId, _usageCounts.TryGetValue(romId, out var c) ? c : 0);
    }

    /// <summary>
    /// 减少 ROM 使用计数。由 NESRunner 在 Dispose 时调用。
    /// 使用 CAS 循环保证原子性，避免并发 RemoveUsage 丢失递减。
    /// </summary>
    public void RemoveUsage(string romId)
    {
        while (true)
        {
            if (!_usageCounts.TryGetValue(romId, out var count))
                return; // 已归零或被移除

            if (count <= 1)
            {
                if (_usageCounts.TryRemove(romId, out _))
                {
                    _logger.LogDebug("ROM 使用计数归零：{RomId}", romId);
                    return;
                }
                // TryRemove 失败 → 其他线程可能重新 AddUsage → 重试
            }
            else
            {
                if (_usageCounts.TryUpdate(romId, count - 1, count))
                {
                    _logger.LogDebug("ROM 使用计数 -1：{RomId} → {Count}", romId, count - 1);
                    return;
                }
                // CAS 失败 → 其他线程并发修改 → 重试
            }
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
