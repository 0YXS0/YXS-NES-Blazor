namespace YXS_NES_Blazor.Web.Models;

/// <summary>
/// 模拟器页面运行模式。
/// </summary>
public enum EmulatorMode
{
    /// <summary>尚未确定模式（初始状态）</summary>
    None,
    /// <summary>单机模式</summary>
    Single,
    /// <summary>联机房间模式</summary>
    Multiplayer
}
