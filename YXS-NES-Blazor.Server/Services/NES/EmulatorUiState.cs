namespace YXS_NES_Blazor.Server.Services.NES;

/// <summary>
/// 模拟器页面的跨导航 UI 偏好（Scoped：同一 Blazor 电路内保持，页面重建后恢复）。
/// 音量/速度的权威值分别在客户端 localStorage 与 <see cref="INESHostService"/>，
/// 这里只保存需要由页面恢复的展示状态。
/// </summary>
public class EmulatorUiState
{
    /// <summary>存档槽位号范围（UI 固定 0-9 共 10 个槽位）</summary>
    private const int MaxSlotIndex = 9;

    private readonly Dictionary<string, int> _slots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>画面缩放倍数（0 = 适应容器）</summary>
    public int CanvasScale { get; set; }

    /// <summary>获取指定 ROM 上次选中的存档槽位（默认 0）</summary>
    public int GetSlot(string? romId)
        => !string.IsNullOrEmpty(romId) && _slots.TryGetValue(romId, out var slot) ? slot : 0;

    /// <summary>记录指定 ROM 选中的存档槽位</summary>
    public void SetSlot(string? romId, int slot)
    {
        if (string.IsNullOrEmpty(romId)) return;
        _slots[romId] = Math.Clamp(slot, 0, MaxSlotIndex);
    }
}
