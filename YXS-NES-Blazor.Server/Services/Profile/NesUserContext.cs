namespace YXS_NES_Blazor.Server.Services.Profile;

/// <summary>
/// 异步用户上下文。使用 <see cref="AsyncLocal{T}"/> 在异步调用链中隐式传递当前用户名，
/// 解决 Singleton 服务（如 SupporterImpl）需要知道当前用户的问题。
/// </summary>
/// <remarks>
/// <para>设置端（NESRunner.Tick / Reset / LoadState / Dispose）：在操作 NES 前设置，finally 中清理。</para>
/// <para>读取端（SupporterImpl.SaveSRAMToFile / SaveDISKToFile）：读取并回退到 "Default"。</para>
/// </remarks>
public static class NesUserContext
{
    /// <summary>
    /// 当前正在执行的 NES 操作所属的用户名。
    /// AsyncLocal 在异步调用链中自动传播（包括 await、Task.Run）。
    /// null 表示上下文未设置（回退到 "Default"）。
    /// </summary>
    public static readonly AsyncLocal<string?> Current = new();
}
