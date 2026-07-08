using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.SaveState;

/// <summary>
/// 存档管理服务接口（v2.0 — 用户隔离）。
/// 所有存档方法接受 userName 参数以实现按用户目录隔离存储。
/// </summary>
public interface ISaveStateService
{
    // === 即时存档 ===
    void SaveToSlot(string userName, string romId, int slotIndex, byte[] stateData, string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0);
    byte[]? LoadFromSlot(string userName, string romId, int slotIndex);
    void DeleteSlot(string userName, string romId, int slotIndex);
    List<SaveSlotInfo> GetSlotsForRom(string userName, string romId);
    byte[]? ExportSlot(string userName, string romId, int slotIndex);
    void ImportSlot(string userName, string romId, int slotIndex, byte[] data);

    // === SRAM 电池存档 ===
    void SaveSRAM(string userName, string romName, byte[] sramData);
    byte[]? LoadSRAM(string userName, string romName);

    // === FDS 磁盘存档 ===
    void SaveDISK(string userName, string romName, byte[] diskData);

    // === 旧格式迁移 ===
    /// <summary>将旧平铺格式存档迁移到 Default 用户目录（一次性操作）</summary>
    void MigrateFromFlatFormat();

    // === 联机房间存档 ===
    /// <summary>保存房间临时存档（房间存活期间）</summary>
    void SaveRoomState(string roomId, string romId, byte[] stateData);
    /// <summary>加载房间临时存档</summary>
    byte[]? LoadRoomState(string roomId, string romId);
    /// <summary>删除房间存档目录</summary>
    void DeleteRoomState(string roomId);
    /// <summary>将房间存档迁移到房主用户目录（房间关闭时调用）</summary>
    void MigrateRoomSavesToUser(string roomId, string romId, string userName);

    // === 用户数据清理 ===
    /// <summary>删除指定用户的所有即时存档目录</summary>
    void DeleteUserStates(string userName);
    /// <summary>删除指定用户的所有 SRAM 电池存档目录</summary>
    void DeleteUserSram(string userName);
}
