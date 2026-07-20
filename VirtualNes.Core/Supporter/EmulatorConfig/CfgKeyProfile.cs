using System.Collections.Generic;

namespace VirtualNes.Core
{
    /// <summary>
    /// 命名按键方案，包含方案名称和 NES 按钮 → 浏览器 KeyboardEvent.code 映射。
    /// 用于多按键方案系统，支持端口自由分配。
    /// </summary>
    public class CfgKeyProfile
    {
        /// <summary>方案名称（如 "默认"、"Player 2"、"格斗配置" 等）</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>NES 按钮名 → KeyboardEvent.code 映射</summary>
        public Dictionary<string, string> KeyMap { get; set; } = new Dictionary<string, string>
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
