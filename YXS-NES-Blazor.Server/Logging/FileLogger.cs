namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// 文件日志器。
/// 将 ASP.NET Core 日志系统的消息格式化后通过 <see cref="FileLoggerProvider"/> 写入磁盘文件。
/// </summary>
public class FileLogger : ILogger
{
    private readonly FileLoggerProvider _provider;
    private readonly string _categoryName;

    public FileLogger(FileLoggerProvider provider, string categoryName)
    {
        _provider = provider;
        _categoryName = categoryName;
    }

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        // 文件日志暂不支持 Scope（可在后续迭代中添加）
        return null;
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel)
    {
        return logLevel >= _provider.MinLevel;
    }

    /// <inheritdoc />
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        var message = formatter(state, exception);

        // 附加异常信息
        if (exception != null)
        {
            message += Environment.NewLine + exception;
        }

        _provider.Write(_categoryName, logLevel, message);
    }
}
