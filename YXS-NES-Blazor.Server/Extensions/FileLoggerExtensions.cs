using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YXS_NES_Blazor.Server.Logging;

namespace YXS_NES_Blazor.Server.Extensions;

/// <summary>
/// 文件日志扩展方法。
/// </summary>
public static class FileLoggerExtensions
{
    /// <summary>
    /// 添加文件日志提供器，将所有日志同时写入磁盘文件。
    /// </summary>
    /// <param name="builder">日志构建器</param>
    /// <param name="logDir">日志文件目录路径</param>
    /// <param name="minLevel">最低记录级别，默认 Debug</param>
    /// <returns>日志构建器（支持链式调用）</returns>
    public static ILoggingBuilder AddFileLogger(
        this ILoggingBuilder builder,
        string logDir,
        LogLevel minLevel = LogLevel.Debug)
    {
        var provider = new FileLoggerProvider(logDir, minLevel);
        builder.AddProvider(provider);
        return builder;
    }

    /// <summary>
    /// 添加文件日志提供器——从 <see cref="IWebHostEnvironment.ContentRootPath"/> 下的
    /// <c>data/logs/</c> 目录写入。
    /// </summary>
    /// <param name="builder">日志构建器</param>
    /// <param name="env">宿主环境（用于获取 ContentRootPath）</param>
    /// <param name="minLevel">最低记录级别，默认 Debug</param>
    /// <returns>日志构建器（支持链式调用）</returns>
    public static ILoggingBuilder AddFileLogger(
        this ILoggingBuilder builder,
        IWebHostEnvironment env,
        LogLevel minLevel = LogLevel.Debug)
    {
        var logDir = Path.Combine(env.ContentRootPath, "data", "logs");
        return builder.AddFileLogger(logDir, minLevel);
    }
}
