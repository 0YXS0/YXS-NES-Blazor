using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.FaultInjection;

/// <summary>
/// 对应《测试与验收策略》v3.0 §16：服务关闭后行为。
/// 验证后台服务在 Dispose/StopAsync 后的安全无操作行为。
/// </summary>
public sealed class ServiceClosedBehaviorTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeNesHostService _fakeHost = new();
    private readonly FakeSaveStateService _fakeSave = new();
    private readonly FakeAudioService _fakeAudio = new();

    public void Dispose() { }

    // === FrameTimerService ===

    [Fact]
    public void FrameTimerService_Dispose_ThenStart_DoesNotCrash()
    {
        var service = new FrameTimerService(
            NullLogger<FrameTimerService>.Instance, _fakeHost, _time);
        _fakeHost.SetRomLoaded(true);

        service.Dispose();
        // Start() 检查 _started（非 _disposed），全新实例 Dispose 后 Start 仍创建定时器
        service.Start();
        service.Dispose(); // 不应崩溃
    }

    [Fact]
    public async Task FrameTimerService_StopAsync_ThenLoopNoLongerTicks()
    {
        var service = new FrameTimerService(
            NullLogger<FrameTimerService>.Instance, _fakeHost, _time);
        _fakeHost.SetRomLoaded(true);
        service.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));

        await service.StopAsync();

        var frameCountBefore = _fakeHost.FrameCount;
        _time.Advance(FrameTimerService.NtscFrameInterval);
        // 停止后帧计数不变
        Assert.Equal(frameCountBefore, _fakeHost.FrameCount);

        service.Dispose();
    }

    // === AudioLoopService ===

    [Fact]
    public void AudioLoopService_Dispose_ThenStart_DoesNotCrash()
    {
        var service = new AudioLoopService(
            NullLogger<AudioLoopService>.Instance, _fakeHost, _fakeAudio, _time);
        _fakeHost.SetRomLoaded(true);

        service.Dispose();
        // Start() 检查 _started（非 _disposed），对全新实例 Dispose 后 Start 仍创建定时器
        service.Start();
        service.Dispose(); // 不应崩溃
    }

    [Fact]
    public async Task AudioLoopService_StopAsync_ThenNoAudioEvents()
    {
        var service = new AudioLoopService(
            NullLogger<AudioLoopService>.Instance, _fakeHost, _fakeAudio, _time);
        var received = new List<byte[]>();
        service.OnAudioData += data => received.Add(data);

        _fakeHost.SetRomLoaded(true);
        service.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));

        await service.StopAsync();

        _fakeAudio.PendingResults.Enqueue([0x80, 0x81]);
        _time.Advance(TimeSpan.FromMilliseconds(50));

        // 停止后不应有新事件
        Assert.Empty(received);
        service.OnAudioData -= data => received.Add(data);
        service.Dispose();
    }

    // === AutoSaveService ===

    [Fact]
    public void AutoSaveService_Dispose_ThenStart_DoesNotCrash()
    {
        var service = new AutoSaveService(
            NullLogger<AutoSaveService>.Instance, _fakeHost, _fakeSave,
            null!,
            _time);
        _fakeHost.SetRomLoaded(true);

        service.Dispose();
        // Start() 检查 _started（非 _disposed），全新实例 Dispose 后 Start 仍创建定时器
        service.Start();
        service.Dispose(); // 不应崩溃
    }
}
