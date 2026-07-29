using System.Collections.Concurrent;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.RomStorage;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// NES 实例管理器（Singleton）。管理联机房间的 NESRunner 实例生命周期。
/// 不持有帧缓冲字典——帧缓冲由 NESRunner 内部管理。
/// </summary>
public class NESInstanceManager : INESInstanceManager, IDisposable
{
    private readonly ConcurrentDictionary<string, NESRunner> _runners = new();
    private readonly IRomStorageService _romStorage;
    private readonly SupporterImpl _supporter;
    private readonly ILogger<NESInstanceManager> _logger;
    private readonly ILogger<NESRunner> _nesRunnerLogger;

    public NESInstanceManager(
        IRomStorageService romStorage,
        SupporterImpl supporter,
        ILogger<NESInstanceManager> logger,
        ILogger<NESRunner> nesRunnerLogger)
    {
        _romStorage = romStorage;
        _supporter = supporter;
        _logger = logger;
        _nesRunnerLogger = nesRunnerLogger;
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

        var runner = new NESRunner(_nesRunnerLogger, _supporter, _romStorage, $"Room {roomId}", "Multiplayer");
        var (success, error) = await runner.CreateAsync(romBytes, fourPlayer, romInfo, romId);
        if (!success)
        {
            _logger.LogError("NESInstanceManager.CreateAsync：NESRunner 创建失败 {RoomId}：{Error}", roomId, error);
            _supporter.CurrentRomId = null;
            runner.SoundBuffer.ResetBuffer(); // 释放 Channel 资源
            runner.Dispose();                 // ★ 修复：创建失败时释放 NESRunner（SemaphoreSlim + 临时文件等）
            return null;
        }

        // ★ 原子操作：AddOrUpdate 避免并发竞争导致 Runner 泄漏
        _runners.AddOrUpdate(roomId,
            _ => runner,
            (_, existing) =>
            {
                _logger.LogWarning("NESInstanceManager：房间 {RoomId} 已有 NESRunner，先释放旧实例", roomId);
                try { existing.Dispose(); }
                catch (Exception ex) { _logger.LogWarning(ex, "释放旧 NESRunner 失败"); }
                return runner;
            });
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
                // ★ 直接同步释放（NESRunner.Dispose 内部已有 3s 超时保护）
                runner.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NESInstanceManager.Destroy：释放 NESRunner 失败 {RoomId}", roomId);
            }

            _logger.LogInformation("NESInstanceManager：房间 {RoomId} 的 NESRunner 已销毁", roomId);
        }
    }

    private volatile bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var (roomId, runner) in _runners)
        {
            try { runner.Dispose(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Dispose NESRunner 失败：{RoomId}", roomId); }
        }
        _runners.Clear();
        GC.SuppressFinalize(this);
    }
}
