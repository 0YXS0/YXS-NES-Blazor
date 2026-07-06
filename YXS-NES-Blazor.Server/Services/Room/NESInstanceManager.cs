using System.Collections.Concurrent;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.RomStorage;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// NES 实例管理器（Singleton）。管理联机房间的 NESRunner 实例生命周期。
/// 不持有帧缓冲字典——帧缓冲由 NESRunner 内部管理。
/// </summary>
public class NESInstanceManager : INESInstanceManager
{
    private readonly ConcurrentDictionary<string, NESRunner> _runners = new();
    private readonly IRomStorageService _romStorage;
    private readonly SupporterImpl _supporter;
    private readonly ILogger<NESInstanceManager> _logger;

    public NESInstanceManager(
        IRomStorageService romStorage,
        SupporterImpl supporter,
        ILogger<NESInstanceManager> logger)
    {
        _romStorage = romStorage;
        _supporter = supporter;
        _logger = logger;
    }

    /// <inheritdoc />
    public int ActiveCount => _runners.Count;

    /// <inheritdoc />
    public async Task<NESRunner?> CreateAsync(string roomId, string romId, bool fourPlayer = true)
    {
        var romBytes = _romStorage.GetRomBytes(romId);
        if (romBytes == null || romBytes.Length == 0)
        {
            _logger.LogError("NESInstanceManager.CreateAsync：ROM 未找到 {RomId}", romId);
            return null;
        }

        var romInfo = _romStorage.ParseRomHeader(romId);

        var runner = new NESRunner(null, _supporter);
        // CurrentRomId 由 NESRunner.CreateAsync 在 _createLock 内原子设置，此处无需重复
        var (success, error) = await runner.CreateAsync(romBytes, fourPlayer, romInfo, romId);
        if (!success)
        {
            _logger.LogError("NESInstanceManager.CreateAsync：NESRunner 创建失败 {RoomId}：{Error}", roomId, error);
            _supporter.CurrentRomId = null;
            return null;
        }

        _runners[roomId] = runner;
        _logger.LogInformation("NESInstanceManager：为房间 {RoomId} 创建 NESRunner（Mapper #{Mapper}，FourPlayer={FourPlayer}）",
            roomId, romInfo?.MapperNo, fourPlayer);

        return runner;
    }

    /// <inheritdoc />
    public NESRunner? Get(string roomId)
        => _runners.TryGetValue(roomId, out var runner) ? runner : null;

    /// <inheritdoc />
    public void Destroy(string roomId)
    {
        if (_runners.TryRemove(roomId, out var runner))
        {
            try
            {
                // 超时保护：最多等待 3 秒完成释放
                var disposeTask = Task.Run(() => runner.Dispose());
                if (!disposeTask.Wait(TimeSpan.FromSeconds(3)))
                    _logger.LogWarning("NESInstanceManager.Destroy：释放 NESRunner 超时 {RoomId}", roomId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NESInstanceManager.Destroy：释放 NESRunner 失败 {RoomId}", roomId);
            }

            _logger.LogInformation("NESInstanceManager：房间 {RoomId} 的 NESRunner 已销毁", roomId);
        }
    }
}
