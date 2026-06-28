namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// 文件日志提供器。
/// 管理日志文件的创建、按日期轮转和线程安全写入。
/// 所有 <see cref="FileLogger"/> 实例共享同一个 <see cref="StreamWriter"/>。
/// </summary>
public class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logDir;
    private readonly LogLevel _minLevel;
    private readonly object _lock = new();

    private StreamWriter? _writer;
    private string? _currentFileDate;
    private bool _disposed;

    /// <summary>
    /// 日志文件最小级别，低于此级别的日志不写入文件。
    /// </summary>
    public LogLevel MinLevel => _minLevel;

    /// <summary>
    /// 当前日志文件完整路径。
    /// </summary>
    public string? CurrentLogFilePath { get; private set; }

    /// <summary>
    /// 创建文件日志提供器。
    /// </summary>
    /// <param name="logDir">日志文件目录</param>
    /// <param name="minLevel">最低记录级别，默认 Debug</param>
    public FileLoggerProvider(string logDir, LogLevel minLevel = LogLevel.Debug)
    {
        _logDir = logDir;
        _minLevel = minLevel;

        if (!Directory.Exists(_logDir))
            Directory.CreateDirectory(_logDir);
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(FileLoggerProvider));

        return new FileLogger(this, categoryName);
    }

    /// <summary>
    /// 写入一条日志到文件。由 <see cref="FileLogger"/> 调用。
    /// </summary>
    /// <param name="categoryName">日志类别名称</param>
    /// <param name="logLevel">日志级别</param>
    /// <param name="message">已格式化的日志消息</param>
    internal void Write(string categoryName, LogLevel logLevel, string message)
    {
        if (_disposed || logLevel < _minLevel)
            return;

        var now = DateTime.Now;
        var dateKey = now.ToString("yyyy-MM-dd");

        lock (_lock)
        {
            if (_disposed)
                return;

            // 按日期轮转：日期变更时关闭旧文件，打开新文件
            if (dateKey != _currentFileDate)
            {
                _writer?.Dispose();
                _currentFileDate = dateKey;
                CurrentLogFilePath = Path.Combine(_logDir, $"nes-{dateKey}.log");
                _writer = new StreamWriter(CurrentLogFilePath, append: true)
                {
                    AutoFlush = true
                };
            }

            var levelStr = FormatLogLevel(logLevel);
            var timestamp = now.ToString("HH:mm:ss.fff");
            _writer?.WriteLine($"{dateKey} {timestamp} [{levelStr}] {categoryName}: {message}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            _writer?.Dispose();
            _writer = null;
            _currentFileDate = null;
            CurrentLogFilePath = null;
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 将 <see cref="LogLevel"/> 格式化为固定的 4 字符缩写。
    /// </summary>
    private static string FormatLogLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "trce",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "erro",
        LogLevel.Critical => "crit",
        _ => "????"
    };
}
