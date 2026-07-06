using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// 日志目录清理服务。启动时立即清理一次，之后每 6 小时扫描一次。
/// </summary>
public class LogCleanupHostedService : IHostedService, IDisposable
{
    private readonly string _logsPath;
    private readonly ILogger<LogCleanupHostedService> _logger;
    private Timer? _timer;

    private static readonly TimeSpan RoomMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan SingleMaxAge = TimeSpan.FromDays(3);

    public LogCleanupHostedService(IWebHostEnvironment env, ILogger<LogCleanupHostedService> logger)
    {
        _logsPath = Path.Combine(env.ContentRootPath, "data", "logs");
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 启动时立即执行一次
        CleanupOldLogDirectories();
        // 每 6 小时执行一次
        _timer = new Timer(_ => CleanupOldLogDirectories(), null,
            TimeSpan.FromHours(6), TimeSpan.FromHours(6));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    private void CleanupOldLogDirectories()
    {
        var now = DateTime.UtcNow;

        CleanupDir(Path.Combine(_logsPath, "rooms"), RoomMaxAge, now);
        CleanupDir(Path.Combine(_logsPath, "single"), SingleMaxAge, now);
    }

    private void CleanupDir(string dirPath, TimeSpan maxAge, DateTime now)
    {
        if (!Directory.Exists(dirPath)) return;

        try
        {
            foreach (var subDir in Directory.GetDirectories(dirPath))
            {
                try
                {
                    var lastWrite = Directory.GetLastWriteTimeUtc(subDir);
                    if (now - lastWrite > maxAge)
                    {
                        Directory.Delete(subDir, recursive: true);
                        _logger.LogInformation("已清理过期日志目录：{Dir}", subDir);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "清理日志目录失败：{Dir}", subDir);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "扫描日志目录失败：{Dir}", dirPath);
        }
    }
}
