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

    public event Action? OnRomLibraryChanged;

    public void AddRom(string romId, byte[] romBytes) => _roms[romId] = romBytes;

    public byte[]? GetRomBytes(string romId)
        => _roms.TryGetValue(romId, out var bytes) ? bytes : null;

    public RomHeaderInfo? ParseRomHeader(string romId)
        => _roms.TryGetValue(romId, out var bytes) ? RomParser.ParseHeader(bytes) : null;

    public Task<Stream?> OpenRomStreamAsync(string romId)
        => Task.FromResult<Stream?>(_roms.TryGetValue(romId, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

    // === 本阶段范围外的成员：安全空实现 ===

    public Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream)
        => throw new NotSupportedException("FakeRomStorage 不支持上传（阶段 003+ 范围）");

    public List<RomFileInfo> GetRomList() => [];

    public RomFileInfo? GetRomInfo(string romId) => null;

    public Task DeleteRomAsync(string romId) => Task.CompletedTask;

    public void MarkAsFailed(string romId) { }

    public List<string> GetFavorites(string userName) => [];

    public void AddFavorite(string userName, string romId) { }

    public void RemoveFavorite(string userName, string romId) { }

    public bool IsFavorite(string userName, string romId) => false;

    public List<PlayHistoryEntry> GetPlayHistory(string userName) => [];

    public void AddPlayHistory(string userName, string romId, int durationSeconds) { }

    // === 使用计数 ===

    public void AddUsage(string romId) { }

    public void RemoveUsage(string romId) { }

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

    public void DeleteUserStates(string userName) { }

    public void DeleteUserSram(string userName) { }
}
