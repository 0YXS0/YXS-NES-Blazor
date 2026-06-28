namespace YXS_NES_Blazor.Server.Impl;

/// <summary>
/// NES 核心调试日志桥接实现。
/// 将 NES 核心的 <see cref="VirtualNes.Core.Debug.Debuger"/> 日志调用
/// 桥接到 ASP.NET Core 的 <see cref="Microsoft.Extensions.Logging.ILogger"/> 基础设施。
/// </summary>
public class DebugerImpl : VirtualNes.Core.Debug.IDebugerImpl
{
    private readonly ILogger<DebugerImpl> _logger;

    public DebugerImpl(ILogger<DebugerImpl> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 记录常规调试日志。使用结构化日志模板避免字符串插值开销。
    /// </summary>
    /// <param name="message">NES 核心输出的日志消息</param>
    public void Log(string message)
    {
        _logger.LogInformation("{Msg}", message);
    }

    /// <summary>
    /// 记录错误日志。使用结构化日志模板避免字符串插值开销。
    /// </summary>
    /// <param name="message">NES 核心输出的错误消息</param>
    public void LogError(string message)
    {
        _logger.LogError("{Msg}", message);
    }
}
