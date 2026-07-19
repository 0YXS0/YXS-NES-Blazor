using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.2：帧循环定时器服务。
/// 使用 <see cref="ManualTimeProvider"/> 替代真实时钟。
/// 测试焦点：Start/Stop/Dispose 幂等性、ROM未加载/暂停守卫。
/// 周期性 Tick 行为通过 FakeNesHostService 信号观测。
/// </summary>
public sealed class FrameTimerServiceTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeNesHostService _fakeHost = new();
    private readonly FrameTimerService _sut;

    public FrameTimerServiceTests()
    {
        _sut = new FrameTimerService(
            NullLogger<FrameTimerService>.Instance, _fakeHost, _time);
    }

    public void Dispose()
    {
        _sut.Dispose();
    }

    // === Start / Stop 幂等性 ===

    [Fact]
    public async Task Start_Idempotent()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Start();
        _sut.Start(); // 不会被重复执行
        await _sut.StopAsync();
    }

    [Fact]
    public async Task StopAsync_Idempotent()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Start();
        await _sut.StopAsync();
        await _sut.StopAsync(); // 安全无操作
    }

    [Fact]
    public async Task Dispose_ThenStart_IsNoOp()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Dispose();
        _sut.Start(); // _disposed 守卫，不应启动循环
        await Task.Delay(50);
        // 无异常即可
    }

    // === Start → Stop → Restart（覆盖联机退出后切回单机场景） ===

    [Fact]
    public async Task Start_Stop_Restart_ProducesTicksAfterRestart()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetSpeed(1.0);

        // 第一轮
        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        for (int i = 0; i < 3; i++)
            _time.Advance(FrameTimerService.NtscFrameInterval);
        await _fakeHost.Ticked.WaitUntilAsync(3, TestTimeouts.Hang);
        var firstRoundFrames = _fakeHost.FrameCount;
        await _sut.StopAsync();

        // 停止后重置帧计数
        _fakeHost.SetFrameCount(0);

        // 第二轮（模拟 LeaveRoom 后重新加载 ROM）
        _sut.Start();
        await _time.WaitForTimerCountAsync(2, TimeSpan.FromSeconds(5));
        for (int i = 0; i < 2; i++)
            _time.Advance(FrameTimerService.NtscFrameInterval);
        await _fakeHost.Ticked.WaitUntilAsync(5, TestTimeouts.Hang);

        Assert.True(firstRoundFrames >= 3,
            $"第一轮应 ≥3 帧，实际 {firstRoundFrames}");
        Assert.True(_fakeHost.FrameCount >= 2,
            $"第二轮重启后应 ≥2 帧，实际 {_fakeHost.FrameCount}");
        await _sut.StopAsync();
    }

    // === Start 创建后台循环 ===

    [Fact]
    public async Task Start_CreatesTimerLoop()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Start();

        // 等待后台循环创建 PeriodicTimer
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));

        Assert.True(_time.CreatedTimerPeriods.Length >= 1,
            "应至少创建一个 PeriodicTimer");
        await _sut.StopAsync();
    }

    // === ROM 未加载 / 暂停 ===

    [Fact]
    public async Task RomNotLoaded_StartAndAdvance_NoTickCalled()
    {
        _fakeHost.SetRomLoaded(false);
        _sut.Start();

        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(FrameTimerService.NtscFrameInterval);

        // 推进时间后帧计数仍为 0（ROM 未加载时跳过）
        Assert.Equal(0u, _fakeHost.FrameCount);
        await _sut.StopAsync();
    }

    [Fact]
    public async Task Paused_NoTicks()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetPaused(true);
        _sut.Start();

        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(FrameTimerService.NtscFrameInterval);

        Assert.Equal(0u, _fakeHost.FrameCount);
        await _sut.StopAsync();
    }

    // === 正常运行 ===

    [Fact]
    public async Task RomLoadedAndRunning_Advance_ProducesTicks()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetSpeed(1.0);
        _sut.Start();

        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));

        // 推进 3 个帧周期，1x 倍速每周期 1 帧 → 预期 3 帧
        for (int i = 0; i < 3; i++)
            _time.Advance(FrameTimerService.NtscFrameInterval);

        await _fakeHost.Ticked.WaitUntilAsync(3, TestTimeouts.Hang);

        Assert.True(_fakeHost.FrameCount >= 3u,
            $"1x 倍速 × 3 周期 预期 ≥3 帧，实际 {_fakeHost.FrameCount}");
        await _sut.StopAsync();
    }
}
