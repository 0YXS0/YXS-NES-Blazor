using System.Collections.Concurrent;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 内存 Fake <see cref="IRomStorageService"/>：ROM 由测试用 <see cref="AddRom"/> 注入，
/// 头信息通过真实 <see cref="RomParser"/> 解析。不触碰磁盘与真实仓储
/// （文件事务/迁移属阶段 003+ 范围）。
/// </summary>
internal sealed class FakeRomStorage : IRomStorageService
{
    private readonly ConcurrentDictionary<string, byte[]> _roms = new();
    private readonly ConcurrentDictionary<string, RomFileInfo> _metadatas = new();
    private readonly ConcurrentDictionary<string, List<string>> _favorites = new();
    private readonly ConcurrentDictionary<string, List<PlayHistoryEntry>> _histories = new();
    private readonly ConcurrentDictionary<string, int> _usageCounts = new();

    public event Action? OnRomLibraryChanged;

    public void AddRom(string romId, byte[] romBytes)
    {
        _roms[romId] = romBytes;
        _metadatas[romId] = new RomFileInfo
        {
            RomId = romId,
            FileName = $"{romId}.nes",
            FileSize = romBytes.Length,
            UploadedAt = DateTime.UtcNow,
            HeaderInfo = RomParser.ParseHeader(romBytes),
            IsLoadable = true,
        };
    }

    public byte[]? GetRomBytes(string romId)
        => _roms.TryGetValue(romId, out var bytes) ? bytes : null;

    public RomHeaderInfo? ParseRomHeader(string romId)
        => _roms.TryGetValue(romId, out var bytes) ? RomParser.ParseHeader(bytes) : null;

    public Task<Stream?> OpenRomStreamAsync(string romId)
        => Task.FromResult<Stream?>(_roms.TryGetValue(romId, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

    public List<RomFileInfo> GetRomList()
        => [.. _metadatas.Values.OrderByDescending(m => m.UploadedAt)];

    public RomFileInfo? GetRomInfo(string romId)
        => _metadatas.TryGetValue(romId, out var info) ? info : null;

    public Task DeleteRomAsync(string romId)
    {
        _metadatas.TryRemove(romId, out _);
        _roms.TryRemove(romId, out _);
        _usageCounts.TryRemove(romId, out _);
        return Task.CompletedTask;
    }

    public void MarkAsFailed(string romId)
    {
        if (_metadatas.TryGetValue(romId, out var info))
            info.IsLoadable = false;
    }

    // === 用户收藏 ===

    public List<string> GetFavorites(string userName)
        => _favorites.TryGetValue(userName, out var favs) ? [.. favs] : [];

    public void AddFavorite(string userName, string romId)
    {
        var favs = _favorites.GetOrAdd(userName, _ => []);
        lock (favs)
        {
            if (!favs.Contains(romId))
                favs.Add(romId);
        }
    }

    public void RemoveFavorite(string userName, string romId)
    {
        if (_favorites.TryGetValue(userName, out var favs))
        {
            lock (favs)
            {
                favs.Remove(romId);
            }
        }
    }

    public bool IsFavorite(string userName, string romId)
        => _favorites.TryGetValue(userName, out var favs) && favs.Contains(romId);

    // === 游玩历史 ===

    public List<PlayHistoryEntry> GetPlayHistory(string userName)
        => _histories.TryGetValue(userName, out var hist) ? [.. hist] : [];

    public void AddPlayHistory(string userName, string romId, int durationSeconds)
    {
        var hist = _histories.GetOrAdd(userName, _ => []);
        lock (hist)
        {
            // 去重：移除同 ROM 的旧记录
            hist.RemoveAll(h => h.RomId == romId);
            // 添加新记录
            hist.Add(new PlayHistoryEntry
            {
                RomId = romId,
                PlayedAt = DateTime.UtcNow,
                DurationSeconds = durationSeconds,
            });
            // 保留最近 20 条
            while (hist.Count > 20)
                hist.RemoveAt(0);
        }
    }

    // === 使用计数 ===

    public void AddUsage(string romId)
        => _usageCounts.AddOrUpdate(romId, 1, (_, count) => count + 1);

    public void RemoveUsage(string romId)
    {
        // CAS 循环保证减法原子性
        while (true)
        {
            if (!_usageCounts.TryGetValue(romId, out var count) || count <= 0)
                return;
            if (_usageCounts.TryUpdate(romId, count - 1, count))
                return;
        }
    }

    // === 使用计数查询 ===

    public int GetUsageCount(string romId)
        => _usageCounts.TryGetValue(romId, out var count) ? count : 0;

    // === 管理操作（Fake 简化实现） ===

    public Task<string?> ImportRomFromBytes(string fileName, byte[] romBytes)
    {
        var headerInfo = RomParser.ParseHeader(romBytes);
        if (!headerInfo.IsValid)
            return Task.FromResult<string?>(null);

        var romId = Guid.NewGuid().ToString("N")[..8];
        _roms[romId] = romBytes;
        _metadatas[romId] = new RomFileInfo
        {
            RomId = romId,
            FileName = fileName,
            FileSize = romBytes.Length,
            GameName = headerInfo.GameName ?? Path.GetFileNameWithoutExtension(fileName),
            UploadedAt = DateTime.UtcNow,
            HeaderInfo = headerInfo,
            IsLoadable = true,
        };
        OnRomLibraryChanged?.Invoke();
        return Task.FromResult<string?>(romId);
    }

    public Task<bool> RenameRom(string romId, string newGameName)
    {
        if (_metadatas.TryGetValue(romId, out var info))
        {
            info.GameName = newGameName;
            return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }

    public List<RomFileInfo> GetRomsWithPendingDelete()
        => [.. _metadatas.Values.Where(r => r.PendingDelete)];

    public Task CleanupPendingDeletes()
    {
        var toDelete = _metadatas.Values.Where(r => r.PendingDelete).ToList();
        foreach (var info in toDelete)
        {
            if (_usageCounts.TryGetValue(info.RomId, out var count) && count > 0)
                continue;
            _metadatas.TryRemove(info.RomId, out _);
            _roms.TryRemove(info.RomId, out _);
            _usageCounts.TryRemove(info.RomId, out _);
        }
        return Task.CompletedTask;
    }

    // === 文件系统监控（Fake 空实现） ===

    public Task StartMonitoringAsync() => Task.CompletedTask;

    public Task StopMonitoringAsync() => Task.CompletedTask;
}

/// <summary>
/// 内存 Fake <see cref="ISaveStateService"/>：记录 SaveToSlot/SaveSRAM 调用供断言，不写任何磁盘目录。
/// </summary>
internal sealed class FakeSaveStateService : ISaveStateService
{
    public ConcurrentQueue<(string UserName, string RomId, int Slot, int DataLength, long FrameCount)> SlotSaves { get; } = new();
    public ConcurrentQueue<(string UserName, string RomName, int DataLength)> SramSaves { get; } = new();
    public ConcurrentQueue<string> DeletedUserStates { get; } = new();
    public ConcurrentQueue<string> DeletedUserSrams { get; } = new();

    /// <summary>SaveToSlot 调用信号（自动存档循环的可观察副作用）</summary>
    public CountingSignal SlotSaved { get; } = new();

    /// <summary>设置后 SaveToSlot 抛出该异常一次（验证循环存活）</summary>
    public Exception? ThrowOnNextSave;

    public void SaveToSlot(string userName, string romId, int slotIndex, byte[] stateData,
        string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0)
    {
        var pending = Interlocked.Exchange(ref ThrowOnNextSave, null);
        if (pending != null)
        {
            SlotSaved.Pulse();
            throw pending;
        }

        SlotSaves.Enqueue((userName, romId, slotIndex, stateData.Length, frameCount));
        SlotSaved.Pulse();
    }

    public byte[]? LoadFromSlot(string userName, string romId, int slotIndex) => null;

    public void DeleteSlot(string userName, string romId, int slotIndex) { }

    public List<SaveSlotInfo> GetSlotsForRom(string userName, string romId) => [];

    public byte[]? ExportSlot(string userName, string romId, int slotIndex) => null;

    public void ImportSlot(string userName, string romId, int slotIndex, byte[] data) { }

    public void SaveSRAM(string userName, string romName, byte[] sramData)
        => SramSaves.Enqueue((userName, romName, sramData.Length));

    public byte[]? LoadSRAM(string userName, string romName) => null;

    public void SaveDISK(string userName, string romName, byte[] diskData) { }

    public void MigrateFromFlatFormat() { }

    public void SaveRoomState(string roomId, string romId, byte[] stateData) { }

    public byte[]? LoadRoomState(string roomId, string romId) => null;

    public void DeleteRoomState(string roomId) { }

    public void MigrateRoomSavesToUser(string roomId, string romId, string userName) { }

    public void DeleteUserStates(string userName) => DeletedUserStates.Enqueue(userName);

    public void DeleteUserSram(string userName) => DeletedUserSrams.Enqueue(userName);
}
