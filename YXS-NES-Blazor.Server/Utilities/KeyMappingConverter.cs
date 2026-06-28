using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 浏览器键盘码到 NES 按钮的映射转换器。
/// 将浏览器 <c>KeyboardEvent.code</c> 字符串转换为 <see cref="EnumButtonType"/> 标志位。
/// 供 InputPollingService 和前端键盘事件处理使用。
/// </summary>
/// <remarks>
/// 默认映射提供 NES 经典键位布局（右手方向键，左手功能键）：
/// <list type="table">
///   <listheader>
///     <term>NES 按钮</term>
///     <description>键盘码</description>
///   </listheader>
///   <item><term>↑ UP</term><description>ArrowUp / KeyW</description></item>
///   <item><term>↓ DOWN</term><description>ArrowDown / KeyS</description></item>
///   <item><term>← LEFT</term><description>ArrowLeft / KeyA</description></item>
///   <item><term>→ RIGHT</term><description>ArrowRight / KeyD</description></item>
///   <item><term>A</term><description>KeyK / KeyX</description></item>
///   <item><term>B</term><description>KeyJ / KeyZ</description></item>
///   <item><term>START</term><description>Enter / ShiftRight</description></item>
///   <item><term>SELECT</term><description>ShiftLeft / Space</description></item>
/// </list>
/// 用户可通过 <c>InputConfigPanel.razor</c> 自定义映射，持久化到 <c>CfgController.nButton</c>。
/// </remarks>
public static class KeyMappingConverter
{
    /// <summary>
    /// 默认键盘映射：<c>KeyboardEvent.code</c> → <see cref="EnumButtonType"/>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, EnumButtonType> DefaultMapping =
        new Dictionary<string, EnumButtonType>
        {
            // === 方向键（主：方向键区） ===
            ["ArrowUp"] = EnumButtonType.UP,
            ["ArrowDown"] = EnumButtonType.DOWN,
            ["ArrowLeft"] = EnumButtonType.LEFT,
            ["ArrowRight"] = EnumButtonType.RIGHT,

            // === 方向键（副：WASD） ===
            ["KeyW"] = EnumButtonType.UP,
            ["KeyS"] = EnumButtonType.DOWN,
            ["KeyA"] = EnumButtonType.LEFT,
            ["KeyD"] = EnumButtonType.RIGHT,

            // === 动作按钮 ===
            // A 键（跳跃/攻击主键）
            ["KeyK"] = EnumButtonType.A,
            ["KeyX"] = EnumButtonType.A,
            // B 键（攻击/取消）
            ["KeyJ"] = EnumButtonType.B,
            ["KeyZ"] = EnumButtonType.B,

            // === 功能按钮 ===
            ["Enter"] = EnumButtonType.START,
            ["ShiftRight"] = EnumButtonType.START,
            ["ShiftLeft"] = EnumButtonType.SELECT,
            ["Space"] = EnumButtonType.SELECT,
        };

    /// <summary>
    /// 所有被映射的按键码集合（去重）。
    /// </summary>
    private static readonly HashSet<string> KnownKeyCodes =
        new(DefaultMapping.Keys);

    /// <summary>
    /// 反向映射：NES 按钮 → 首选键盘码（用于 UI 显示）。
    /// </summary>
    private static readonly Dictionary<EnumButtonType, string> ButtonToPreferredKey = new()
    {
        [EnumButtonType.UP] = "ArrowUp",
        [EnumButtonType.DOWN] = "ArrowDown",
        [EnumButtonType.LEFT] = "ArrowLeft",
        [EnumButtonType.RIGHT] = "ArrowRight",
        [EnumButtonType.A] = "KeyK",
        [EnumButtonType.B] = "KeyJ",
        [EnumButtonType.START] = "Enter",
        [EnumButtonType.SELECT] = "ShiftLeft",
    };

    // === 公共转换方法 ===

    /// <summary>
    /// 将键盘码转换为 NES 按钮（使用默认映射）。
    /// </summary>
    /// <param name="keyboardCode">浏览器 <c>KeyboardEvent.code</c> 字符串，如 "ArrowUp"、"KeyK"</param>
    /// <returns>对应的 <see cref="EnumButtonType"/> 标志，未映射时返回 <see cref="EnumButtonType.NONE"/></returns>
    public static EnumButtonType ConvertKeyToButton(string keyboardCode)
    {
        return ConvertKeyToButton(keyboardCode, DefaultMapping);
    }

    /// <summary>
    /// 将键盘码转换为 NES 按钮（使用自定义映射）。
    /// </summary>
    /// <param name="keyboardCode">浏览器 <c>KeyboardEvent.code</c> 字符串</param>
    /// <param name="mapping">自定义键位映射表</param>
    /// <returns>对应的 <see cref="EnumButtonType"/> 标志，未映射时返回 <see cref="EnumButtonType.NONE"/></returns>
    public static EnumButtonType ConvertKeyToButton(
        string keyboardCode,
        IReadOnlyDictionary<string, EnumButtonType> mapping)
    {
        if (string.IsNullOrEmpty(keyboardCode))
            return EnumButtonType.NONE;

        return mapping.TryGetValue(keyboardCode, out var button) ? button : EnumButtonType.NONE;
    }

    /// <summary>
    /// 尝试将键盘码转换为 NES 按钮。
    /// </summary>
    /// <param name="keyboardCode">浏览器 <c>KeyboardEvent.code</c> 字符串</param>
    /// <param name="button">输出：对应的 NES 按钮</param>
    /// <param name="mapping">自定义映射表，为 null 时使用默认映射</param>
    /// <returns>是否成功转换</returns>
    public static bool TryConvertKeyToButton(
        string keyboardCode,
        out EnumButtonType button,
        IReadOnlyDictionary<string, EnumButtonType>? mapping = null)
    {
        mapping ??= DefaultMapping;

        if (string.IsNullOrEmpty(keyboardCode))
        {
            button = EnumButtonType.NONE;
            return false;
        }

        return mapping.TryGetValue(keyboardCode, out button);
    }

    /// <summary>
    /// 批量将多个键盘码合并为一个 NES 按钮标志位组合。
    /// 用于同时按下多个键时合并各按钮状态。
    /// </summary>
    /// <param name="keyboardCodes">当前按下的键盘码集合</param>
    /// <param name="mapping">自定义映射表，为 null 时使用默认映射</param>
    /// <returns>合并后的 <see cref="EnumButtonType"/> 标志位</returns>
    public static EnumButtonType MergeKeysToButtons(
        IEnumerable<string> keyboardCodes,
        IReadOnlyDictionary<string, EnumButtonType>? mapping = null)
    {
        mapping ??= DefaultMapping;

        uint merged = 0;
        foreach (var code in keyboardCodes)
        {
            if (mapping.TryGetValue(code, out var button))
            {
                merged |= (uint)button;
            }
        }
        return (EnumButtonType)merged;
    }

    // === 查询方法 ===

    /// <summary>
    /// 获取指定 NES 按钮的首选键盘码（用于 UI 显示）。
    /// </summary>
    /// <param name="button">NES 按钮</param>
    /// <returns>首选键盘码字符串，如 "ArrowUp"，未映射时返回空字符串</returns>
    public static string GetPreferredKeyForButton(EnumButtonType button)
    {
        return ButtonToPreferredKey.TryGetValue(button, out var key) ? key : string.Empty;
    }

    /// <summary>
    /// 获取所有按键映射到指定 NES 按钮的键盘码列表。
    /// </summary>
    /// <param name="button">NES 按钮</param>
    /// <param name="mapping">自定义映射表，为 null 时使用默认映射</param>
    /// <returns>映射到该按钮的所有键盘码</returns>
    public static IEnumerable<string> GetKeysForButton(
        EnumButtonType button,
        IReadOnlyDictionary<string, EnumButtonType>? mapping = null)
    {
        mapping ??= DefaultMapping;
        return mapping.Where(kv => kv.Value == button).Select(kv => kv.Key);
    }

    /// <summary>
    /// 获取默认映射中所有被映射的键盘码。
    /// </summary>
    /// <returns>所有可用的键盘码</returns>
    public static IEnumerable<string> GetMappedKeys()
    {
        return KnownKeyCodes;
    }

    /// <summary>
    /// 检查指定键盘码在默认映射中是否存在。
    /// </summary>
    /// <param name="keyboardCode">浏览器 <c>KeyboardEvent.code</c> 字符串</param>
    /// <returns>是否存在映射</returns>
    public static bool IsKeyMapped(string keyboardCode)
    {
        return !string.IsNullOrEmpty(keyboardCode) && KnownKeyCodes.Contains(keyboardCode);
    }

    // === 批量聚合方法 ===

    /// <summary>
    /// 将多个键盘码数组按玩家索引聚合为 <see cref="ControllerState"/>。
    /// </summary>
    /// <param name="pressedKeys">当前按下的键盘码集合</param>
    /// <param name="playerIndex">目标玩家索引（0-3）</param>
    /// <param name="mapping">自定义映射表，为 null 时使用默认映射</param>
    /// <returns>单个玩家的按钮标志位组合</returns>
    public static EnumButtonType AggregatePlayerInput(
        IEnumerable<string> pressedKeys,
        int playerIndex = 0,
        IReadOnlyDictionary<string, EnumButtonType>? mapping = null)
    {
        return MergeKeysToButtons(pressedKeys, mapping);
    }
}
