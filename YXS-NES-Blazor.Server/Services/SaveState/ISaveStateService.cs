using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Services.SaveState;

public interface ISaveStateService
{
    void SaveToSlot(string romId, int slotIndex, byte[] stateData, string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0);
    byte[]? LoadFromSlot(string romId, int slotIndex);
    void DeleteSlot(string romId, int slotIndex);
    List<SaveSlotInfo> GetSlotsForRom(string romId);
    byte[]? ExportSlot(string romId, int slotIndex);
    void ImportSlot(string romId, int slotIndex, byte[] data);
    void SaveSRAM(string romName, byte[] sramData);
    byte[]? LoadSRAM(string romName);
}
