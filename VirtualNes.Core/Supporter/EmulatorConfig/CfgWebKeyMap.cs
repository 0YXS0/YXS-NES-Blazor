using System.Collections.Generic;

namespace VirtualNes.Core
{
    /// <summary>
    /// Web 运行时键位映射配置。
    /// 映射 NES 按钮名称 (UP/DOWN/LEFT/RIGHT/A/B/SELECT/START) → 浏览器 KeyboardEvent.code 字符串。
    /// 仅用于 Web 前端运行时，不影响 Core 层原生 Win32 键码逻辑。
    /// </summary>
    public class CfgWebKeyMap
    {
        /// <summary>玩家 1 的 NES 按钮名 → KeyboardEvent.code 映射</summary>
        public Dictionary<string, string> Player1 { get; set; } = new Dictionary<string, string>
        {
            ["UP"] = "KeyW",
            ["DOWN"] = "KeyS",
            ["LEFT"] = "KeyA",
            ["RIGHT"] = "KeyD",
            ["A"] = "KeyK",
            ["B"] = "KeyJ",
            ["SELECT"] = "ShiftLeft",
            ["START"] = "Enter",
        };
    }
}
