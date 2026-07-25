using Microsoft.Extensions.Hosting;

namespace YXS_NES_Blazor.Server.Services.RomStorage;

/// <summary>
/// 托管服务，负责 ROM 文件夹扫描器的生命周期管理。
/// 随应用启动自动开始监控 roms/ 文件夹，应用停止时关闭监控。
/// </summary>
public sealed class RomFolderScannerHostedService : IHostedService, IDisposable
{
    private readonly IRomStorageService _romStorage;
    private readonly ILogger<RomFolderScannerHostedService> _logger;

    public RomFolderScannerHostedService(
        IRomStorageService romStorage,
        ILogger<RomFolderScannerHostedService> logger)
    {
        _romStorage = romStorage;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RomFolderScannerHostedService 启动");
        await _romStorage.StartMonitoringAsync();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RomFolderScannerHostedService 停止");
        await _romStorage.StopMonitoringAsync();
    }

    public void Dispose()
    {
        // RomStorageService 负责清理 FSW/Timer 资源
    }
}
