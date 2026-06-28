using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 浏览器 Gamepad API 状态到 NES 按钮标志位的转换器。
/// 将手柄轴值和按钮按压状态映射为 <see cref="EnumButtonType"/>。
/// 支持标准 Xbox / PlayStation 手柄布局。
/// </summary>
/// <remarks>
/// <para>标准手柄布局参考：</para>
/// <list type="table">
///   <listheader>
///     <term>NES 按钮</term><term>Xbox</term><term>PlayStation</term><term>输入源</term>
///   </listheader>
///   <item><term>↑ UP</term><term>D-Pad ↑ / LS ↑</term><term>D-Pad ↑ / LS ↑</term>
///         <term>buttons[12] / axes[1] &lt; -0.5</term></item>
///   <item><term>↓ DOWN</term><term>D-Pad ↓ / LS ↓</term><term>D-Pad ↓ / LS ↓</term>
///         <term>buttons[13] / axes[1] &gt; 0.5</term></item>
///   <item><term>← LEFT</term><term>D-Pad ← / LS ←</term><term>D-Pad ← / LS ←</term>
///         <term>buttons[14] / axes[0] &lt; -0.5</term></item>
///   <item><term>→ RIGHT</term><term>D-Pad → / LS →</term><term>D-Pad → / LS →</term>
///         <term>buttons[15] / axes[0] &gt; 0.5</term></item>
///   <item><term>A</term><term>A</term><term>✕ (Cross)</term><term>buttons[0]</term></item>
///   <item><term>B</term><term>B</term><term>○ (Circle)</term><term>buttons[1]</term></item>
///   <item><term>SELECT</term><term>View</term><term>Share</term><term>buttons[8]</term></item>
///   <item><term>START</term><term>Menu</term><term>Options</term><term>buttons[9]</term></item>
/// </list>
/// <para>实际映射可通过 InputConfigPanel 自定义。</para>
/// </remarks>
public static class GamepadStateConverter
{
    /// <summary>手柄轴死区阈值（绝对值超过此值视为有效方向输入）</summary>
    public const float DefaultAxisDeadzone = 0.5f;

    /// <summary>手柄按钮按压阈值（按钮 value 超过此值视为按下）</summary>
    public const float DefaultButtonThreshold = 0.5f;

    /// <summary>左摇杆 X 轴索引</summary>
    public const int AxisLeftStickX = 0;
    /// <summary>左摇杆 Y 轴索引</summary>
    public const int AxisLeftStickY = 1;
    /// <summary>右摇杆 X 轴索引</summary>
    public const int AxisRightStickX = 2;
    /// <summary>右摇杆 Y 轴索引</summary>
    public const int AxisRightStickY = 3;

    /// <summary>D-Pad ↑ 按钮索引</summary>
    public const int ButtonDpadUp = 12;
    /// <summary>D-Pad ↓ 按钮索引</summary>
    public const int ButtonDpadDown = 13;
    /// <summary>D-Pad ← 按钮索引</summary>
    public const int ButtonDpadLeft = 14;
    /// <summary>D-Pad → 按钮索引</summary>
    public const int ButtonDpadRight = 15;
    /// <summary>A 按钮索引（Xbox A / PS Cross）</summary>
    public const int ButtonA = 0;
    /// <summary>B 按钮索引（Xbox B / PS Circle）</summary>
    public const int ButtonB = 1;
    /// <summary>SELECT 按钮索引（Xbox View / PS Share）</summary>
    public const int ButtonSelect = 8;
    /// <summary>START 按钮索引（Xbox Menu / PS Options）</summary>
    public const int ButtonStart = 9;

    // === 摇杆转换 ===

    /// <summary>
    /// 将单个摇杆轴的浮点值转换为方向标志位。
    /// </summary>
    /// <param name="axisValue">轴值（-1.0 到 1.0）</param>
    /// <param name="negativeButton">负方向对应的 NES 按钮（如 LEFT、UP）</param>
    /// <param name="positiveButton">正方向对应的 NES 按钮（如 RIGHT、DOWN）</param>
    /// <param name="deadzone">死区阈值，绝对值小于此值时忽略</param>
    /// <returns>方向标志位，若在死区内则返回 <see cref="EnumButtonType.NONE"/></returns>
    public static EnumButtonType ConvertAxis(
        float axisValue,
        EnumButtonType negativeButton,
        EnumButtonType positiveButton,
        float deadzone = DefaultAxisDeadzone)
    {
        if (axisValue < -deadzone)
            return negativeButton;
        if (axisValue > deadzone)
            return positiveButton;
        return EnumButtonType.NONE;
    }

    /// <summary>
    /// 将左摇杆 (X, Y) 轴值转换为方向标志位组合。
    /// </summary>
    /// <param name="x">左摇杆 X 轴值（-1.0=左, +1.0=右）</param>
    /// <param name="y">左摇杆 Y 轴值（-1.0=上, +1.0=下）</param>
    /// <param name="deadzone">死区阈值</param>
    /// <returns>方向按钮标志位组合（可同时包含水平和垂直方向）</returns>
    public static EnumButtonType ConvertLeftStick(
        float x, float y, float deadzone = DefaultAxisDeadzone)
    {
        uint result = 0;
        result |= (uint)ConvertAxis(x, EnumButtonType.LEFT, EnumButtonType.RIGHT, deadzone);
        result |= (uint)ConvertAxis(y, EnumButtonType.UP, EnumButtonType.DOWN, deadzone);
        return (EnumButtonType)result;
    }

    /// <summary>
    /// 将右摇杆 (X, Y) 轴值转换为方向标志位组合（部分游戏使用右摇杆控制方向）。
    /// </summary>
    /// <param name="x">右摇杆 X 轴值</param>
    /// <param name="y">右摇杆 Y 轴值</param>
    /// <param name="deadzone">死区阈值</param>
    /// <returns>方向按钮标志位组合</returns>
    public static EnumButtonType ConvertRightStick(
        float x, float y, float deadzone = DefaultAxisDeadzone)
    {
        return ConvertLeftStick(x, y, deadzone);
    }

    // === 按钮转换 ===

    /// <summary>
    /// 将单个手柄按钮索引转换为 NES 按钮。
    /// 使用标准 Xbox/PS 手柄布局映射。
    /// </summary>
    /// <param name="buttonIndex">按钮索引（0-17，标准手柄）</param>
    /// <returns>对应的 <see cref="EnumButtonType"/>，未映射时返回 <see cref="EnumButtonType.NONE"/></returns>
    public static EnumButtonType ConvertButton(int buttonIndex)
    {
        return buttonIndex switch
        {
            ButtonA => EnumButtonType.A,
            ButtonB => EnumButtonType.B,
            ButtonSelect => EnumButtonType.SELECT,
            ButtonStart => EnumButtonType.START,
            ButtonDpadUp => EnumButtonType.UP,
            ButtonDpadDown => EnumButtonType.DOWN,
            ButtonDpadLeft => EnumButtonType.LEFT,
            ButtonDpadRight => EnumButtonType.RIGHT,
            _ => EnumButtonType.NONE,
        };
    }

    /// <summary>
    /// 批量将手柄按钮按下状态转换为 NES 按钮标志位。
    /// </summary>
    /// <param name="pressedButtons">被按下的按钮索引集合</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType ConvertButtons(IEnumerable<int> pressedButtons)
    {
        uint result = 0;
        foreach (var index in pressedButtons)
        {
            result |= (uint)ConvertButton(index);
        }
        return (EnumButtonType)result;
    }

    /// <summary>
    /// 批量将手柄按钮状态（Gamepad API <c>buttons[]</c> 的 <c>.value</c> 数组）转换为 NES 按钮标志位。
    /// </summary>
    /// <param name="buttonValues">手柄所有按钮的按压值（0.0 到 1.0）</param>
    /// <param name="threshold">按压阈值，超过此值视为按下</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType ConvertButtonValues(
        IReadOnlyList<float> buttonValues,
        float threshold = DefaultButtonThreshold)
    {
        uint result = 0;
        int count = Math.Min(buttonValues.Count, 18); // 标准手柄最多 18 个按钮
        for (int i = 0; i < count; i++)
        {
            if (buttonValues[i] >= threshold)
            {
                result |= (uint)ConvertButton(i);
            }
        }
        return (EnumButtonType)result;
    }

    /// <summary>
    /// 批量将手柄按钮按下状态（布尔数组）转换为 NES 按钮标志位。
    /// </summary>
    /// <param name="pressedStates">手柄所有按钮的按下状态</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType ConvertButtonPressedStates(IReadOnlyList<bool> pressedStates)
    {
        uint result = 0;
        int count = Math.Min(pressedStates.Count, 18);
        for (int i = 0; i < count; i++)
        {
            if (pressedStates[i])
            {
                result |= (uint)ConvertButton(i);
            }
        }
        return (EnumButtonType)result;
    }

    // === D-Pad 转换 ===

    /// <summary>
    /// 将 D-Pad 按钮状态转换为方向标志位。
    /// 仅处理 D-Pad 按钮（索引 12-15），不包含面部按钮。
    /// </summary>
    /// <param name="pressedStates">手柄所有按钮的按下状态</param>
    /// <returns>方向按钮标志位组合</returns>
    public static EnumButtonType ConvertDpad(IReadOnlyList<bool> pressedStates)
    {
        uint result = 0;
        if (pressedStates.Count > ButtonDpadUp && pressedStates[ButtonDpadUp])
            result |= (uint)EnumButtonType.UP;
        if (pressedStates.Count > ButtonDpadDown && pressedStates[ButtonDpadDown])
            result |= (uint)EnumButtonType.DOWN;
        if (pressedStates.Count > ButtonDpadLeft && pressedStates[ButtonDpadLeft])
            result |= (uint)EnumButtonType.LEFT;
        if (pressedStates.Count > ButtonDpadRight && pressedStates[ButtonDpadRight])
            result |= (uint)EnumButtonType.RIGHT;
        return (EnumButtonType)result;
    }

    // === 完整状态转换 ===

    /// <summary>
    /// 将完整的 Gamepad API 状态（轴 + 按钮）转换为 NES 按钮标志位。
    /// 方向输入同时来自左摇杆和 D-Pad，取并集。
    /// </summary>
    /// <param name="axes">手柄轴值数组（至少 2 个元素：索引 0=X, 1=Y）</param>
    /// <param name="buttonValues">手柄按钮按压值数组</param>
    /// <param name="axisDeadzone">摇杆死区阈值</param>
    /// <param name="buttonThreshold">按钮按压阈值</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType ConvertGamepadState(
        IReadOnlyList<float> axes,
        IReadOnlyList<float> buttonValues,
        float axisDeadzone = DefaultAxisDeadzone,
        float buttonThreshold = DefaultButtonThreshold)
    {
        uint result = 0;

        // 左摇杆方向
        if (axes.Count > 1)
        {
            result |= (uint)ConvertLeftStick(axes[0], axes[1], axisDeadzone);
        }

        // D-Pad 方向（和摇杆取并集）
        if (buttonValues.Count > ButtonDpadRight)
        {
            if (buttonValues[ButtonDpadUp] >= buttonThreshold)
                result |= (uint)EnumButtonType.UP;
            if (buttonValues[ButtonDpadDown] >= buttonThreshold)
                result |= (uint)EnumButtonType.DOWN;
            if (buttonValues[ButtonDpadLeft] >= buttonThreshold)
                result |= (uint)EnumButtonType.LEFT;
            if (buttonValues[ButtonDpadRight] >= buttonThreshold)
                result |= (uint)EnumButtonType.RIGHT;
        }

        // 面部按钮和功能按钮
        result |= (uint)ConvertButtonValues(buttonValues, buttonThreshold);

        return (EnumButtonType)result;
    }

    /// <summary>
    /// 将完整的 Gamepad API 状态转换为 NES 按钮标志位（按钮状态为布尔数组）。
    /// </summary>
    /// <param name="axes">手柄轴值数组</param>
    /// <param name="pressedStates">手柄按钮按下状态（布尔数组）</param>
    /// <param name="axisDeadzone">摇杆死区阈值</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType ConvertGamepadState(
        IReadOnlyList<float> axes,
        IReadOnlyList<bool> pressedStates,
        float axisDeadzone = DefaultAxisDeadzone)
    {
        uint result = 0;

        // 左摇杆方向
        if (axes.Count > 1)
        {
            result |= (uint)ConvertLeftStick(axes[0], axes[1], axisDeadzone);
        }

        // D-Pad + 按钮
        result |= (uint)ConvertButtonPressedStates(pressedStates);

        return (EnumButtonType)result;
    }

    /// <summary>
    /// 将多个手柄的状态合并为多玩家 <see cref="ControllerState"/>。
    /// </summary>
    /// <param name="gamepadStates">每个已连接手柄的 <see cref="EnumButtonType"/> 状态</param>
    /// <param name="maxPlayers">最大玩家数（1-4）</param>
    /// <returns>
    /// 合并后的 <see cref="ControllerState"/>，手柄 0→player0(raw0)，手柄 1→player1(raw1)，以此类推。
    /// </returns>
    public static ControllerState MergeMultiGamepad(
        IEnumerable<EnumButtonType> gamepadStates,
        int maxPlayers = 4)
    {
        var raw = new uint[4];
        int index = 0;
        foreach (var state in gamepadStates)
        {
            if (index >= maxPlayers || index >= 4)
                break;
            raw[index] = (uint)state;
            index++;
        }
        return new ControllerState
        {
            raw0 = raw[0],
            raw1 = raw[1],
            raw2 = raw[2],
            raw3 = raw[3],
            valid = true,
        };
    }

    // === 查询方法 ===

    /// <summary>
    /// 获取标准手柄按钮索引到 NES 按钮的映射表。
    /// </summary>
    /// <returns>按钮索引 → NES 按钮的字典</returns>
    public static IReadOnlyDictionary<int, EnumButtonType> GetButtonMapping()
    {
        return new Dictionary<int, EnumButtonType>
        {
            [ButtonA] = EnumButtonType.A,
            [ButtonB] = EnumButtonType.B,
            [ButtonSelect] = EnumButtonType.SELECT,
            [ButtonStart] = EnumButtonType.START,
            [ButtonDpadUp] = EnumButtonType.UP,
            [ButtonDpadDown] = EnumButtonType.DOWN,
            [ButtonDpadLeft] = EnumButtonType.LEFT,
            [ButtonDpadRight] = EnumButtonType.RIGHT,
        };
    }

    /// <summary>
    /// 获取指定 NES 按钮对应的首选手柄按钮索引。
    /// </summary>
    /// <param name="button">NES 按钮</param>
    /// <returns>手柄按钮索引，未映射时返回 -1</returns>
    public static int GetPreferredButtonIndex(EnumButtonType button)
    {
        return button switch
        {
            EnumButtonType.A => ButtonA,
            EnumButtonType.B => ButtonB,
            EnumButtonType.SELECT => ButtonSelect,
            EnumButtonType.START => ButtonStart,
            EnumButtonType.UP => ButtonDpadUp,
            EnumButtonType.DOWN => ButtonDpadDown,
            EnumButtonType.LEFT => ButtonDpadLeft,
            EnumButtonType.RIGHT => ButtonDpadRight,
            _ => -1,
        };
    }
}
