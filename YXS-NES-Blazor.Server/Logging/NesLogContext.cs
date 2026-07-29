namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// NES 日志上下文管理。在作用域内设置 LogCategory 和 InstanceTag，
/// 作用域结束时自动恢复之前的上下文。
/// </summary>
/// <remarks>
/// ⚠️ 已弃用：LogContext.PushProperty 依赖 AsyncLocal，在 Blazor Server 中不可靠。
/// 请改用 <c>Serilog.Log.Logger.ForContext("LogCategory", ...).ForContext("InstanceTag", ...)</c>。
/// </remarks>
[Obsolete("LogContext.PushProperty (AsyncLocal) is unreliable in Blazor Server. Use ForContext instead.")]
public static class NesLogContext
{
    /// <summary>
    /// 开始一个 NES 日志作用域。在 <see cref="IDisposable.Dispose"/> 时恢复前的上下文。
    /// </summary>
    /// <param name="category">日志分类</param>
    /// <param name="instanceTag">实例标签（如 "Single 0001"、"Room 000001"）</param>
    /// <returns>用于退出作用域的 IDisposable</returns>
    public static IDisposable Begin(NesLogCategory category, string? instanceTag)
    {
        var d1 = LogContext.PushProperty("LogCategory", category.ToString());
        var d2 = instanceTag != null
            ? LogContext.PushProperty("InstanceTag", instanceTag)
            : null;

        return new DisposableScope(d1, d2);
    }

    private sealed class DisposableScope : IDisposable
    {
        private readonly IDisposable _d1;
        private readonly IDisposable? _d2;

        public DisposableScope(IDisposable d1, IDisposable? d2)
        {
            _d1 = d1;
            _d2 = d2;
        }

        public void Dispose()
        {
            _d2?.Dispose();
            _d1.Dispose();
        }
    }
}
