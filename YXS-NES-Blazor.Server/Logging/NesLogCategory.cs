namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// NES 日志分类枚举，用于 SQLite 结构化日志分类存储与查询。
/// </summary>
public enum NesLogCategory
{
    System = 0,
    Single = 1,
    Multiplayer = 2,
    Other = 3
}
