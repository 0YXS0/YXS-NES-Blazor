using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// HTML5 Gamepad API 状态到 NES 按钮的映射转换器。
/// 将浏览器 Gamepad API 的按钮索引和轴值转换为 NES 手柄按钮标志。
/// </summary>
/// <remarks>
/// 标准游戏手柄布局映射（Xbox/PlayStation 风格）：
/// <list type="bullet">
///   <item>按钮 0-3: A/B/X/Y（对应 NES 的 A/B + 快速连发）</item>
///   <item>按钮 8-9: Select/Start</item>
///   <item>轴 0: 左摇杆水平（左右）</item>
///   <item>轴 1: 左摇杆垂直（上下）</item>
///   <item>十字键: 按钮 12-15（上/下/左/右）</item>
/// </list>
/// </remarks>
public static class GamepadStateConverter
{
    /// <summary>轴死区阈值（低于此值视为无输入）</summary>
    public const double AxisDeadZone = 0.3;

    /// <summary>
    /// 将 Gamepad API 按钮索引转换为 NES 按钮类型。
    /// 标准映射：0=A, 1=B, 8=Select, 9=Start。
    /// </summary>
    /// <param name="buttonIndex">Gamepad API 按钮索引</param>
    /// <returns>对应的 NES 按钮类型，未映射的返回 NONE</returns>
    public static EnumButtonType FromButtonIndex(int buttonIndex) => buttonIndex switch
    {
        0 => EnumButtonType.A,       // 十字键下方 / A 键
        1 => EnumButtonType.B,       // 十字键右方 / B 键
        8 => EnumButtonType.SELECT,  // Select / 视图键
        9 => EnumButtonType.START,   // Start / 菜单键
        12 => EnumButtonType.UP,     // 十字键上
        13 => EnumButtonType.DOWN,   // 十字键下
        14 => EnumButtonType.LEFT,   // 十字键左
        15 => EnumButtonType.RIGHT,  // 十字键右
        _ => EnumButtonType.NONE
    };

    /// <summary>
    /// 将 Gamepad API 轴值（-1.0 ~ 1.0）转换为方向按钮标志。
    /// 轴 0 = 水平（负=左, 正=右），轴 1 = 垂直（负=上, 正=下）。
    /// </summary>
    /// <param name="axisIndex">轴索引（0=水平, 1=垂直）</param>
    /// <param name="value">轴值（-1.0 ~ 1.0）</param>
    /// <returns>方向按钮标志，死区内返回 NONE</returns>
    public static EnumButtonType FromAxis(int axisIndex, double value)
    {
        if (Math.Abs(value) < AxisDeadZone)
            return EnumButtonType.NONE;

        return axisIndex switch
        {
            0 => value < 0 ? EnumButtonType.LEFT : EnumButtonType.RIGHT,
            1 => value < 0 ? EnumButtonType.UP : EnumButtonType.DOWN,
            _ => EnumButtonType.NONE
        };
    }
}
