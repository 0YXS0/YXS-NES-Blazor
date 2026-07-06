using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 浏览器 KeyboardEvent.code 到 NES 按钮的映射转换器。
/// 供 Blazor 前端键盘事件处理使用——将标准键盘码转换为 NES 手柄按钮标志。
/// </summary>
public static class KeyMappingConverter
{
    /// <summary>
    /// 将浏览器 KeyboardEvent.code 字符串转换为 NES 按钮类型。
    /// 未识别的 code 返回 NONE。
    /// </summary>
    public static EnumButtonType FromKeyboardCode(string code) => code switch
    {
        "ArrowUp" or "KeyW" => EnumButtonType.UP,
        "ArrowDown" or "KeyS" => EnumButtonType.DOWN,
        "ArrowLeft" or "KeyA" => EnumButtonType.LEFT,
        "ArrowRight" or "KeyD" => EnumButtonType.RIGHT,
        "KeyJ" or "KeyZ" => EnumButtonType.A,
        "KeyK" or "KeyX" => EnumButtonType.B,
        "Space" or "Enter" or "KeyF" => EnumButtonType.START,
        "ShiftLeft" or "ShiftRight" or "KeyG" => EnumButtonType.SELECT,
        _ => EnumButtonType.NONE
    };

    /// <summary>
    /// 获取常用按键的说明文本（中文）。
    /// </summary>
    public static string GetKeyLabel(EnumButtonType button) => button switch
    {
        EnumButtonType.UP => "↑ (W)",
        EnumButtonType.DOWN => "↓ (S)",
        EnumButtonType.LEFT => "← (A)",
        EnumButtonType.RIGHT => "→ (D)",
        EnumButtonType.A => "A (J/Z)",
        EnumButtonType.B => "B (K/X)",
        EnumButtonType.START => "Start (Enter)",
        EnumButtonType.SELECT => "Select (Shift)",
        _ => ""
    };
}
