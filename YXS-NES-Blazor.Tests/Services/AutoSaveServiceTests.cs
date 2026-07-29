using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.2：自动存档服务。
/// 使用 <see cref="ManualTimeProvider"/> 替代真实时钟，
/// 通过 <see cref="FakeNesHostService"/> 和 <see cref="FakeSaveStateService"/> 观测副作用。
/// </summary>
public sealed class AutoSaveServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly ManualTimeProvider _time = new();
    private readonly FakeNesHostService _fakeHost = new();
    private readonly FakeSaveStateService _fakeSave = new();
    private readonly UserService _userService;
    private readonly AutoSaveService _sut;

    public AutoSaveServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-autosave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "users"));

        var env = new FakeWebHostEnvironment(_tempRoot);
        var cookieSigner = new CookieSigner(new EphemeralDataProtectionProvider());
        _userService = new UserService(NullLogger<UserService>.Instance, env, cookieSigner,
            _fakeSave, new FakeConfigurationService());

        _sut = new AutoSaveService(
            NullLogger<AutoSaveService>.Instance, _fakeHost, _fakeSave, _userService, _time);
    }

    public void Dispose()
    {
        _sut.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // === Start / Stop 幂等性 ===

    [Fact]
    public async Task Start_Idempotent()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(10);
        _fakeHost.SetCurrentRomId("test-rom-1");
        _fakeHost.SaveStateData = [0x01, 0x02, 0x03];

        _sut.Start();
        _sut.Start(); // _started 守卫忽略
        await _sut.StopAsync();
    }

    [Fact]
    public async Task StopAsync_Idempotent()
    {
        _sut.Start();
        await _sut.StopAsync();
        await _sut.StopAsync(); // 安全
    }

    // === Start → Stop → Restart（覆盖联机退出后切回单机场景） ===

    [Fact]
    public async Task Start_Stop_Restart_PerformsSaveAfterRestart()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(100);
        _fakeHost.SetCurrentRomId("test-rom");
        _fakeHost.SaveStateData = [0x01, 0x02, 0x03];

        // 第一轮
        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(1, TestTimeouts.Hang);
        Assert.Single(_fakeSave.SlotSaves);
        await _sut.StopAsync();

        // 第二轮（模拟 LeaveRoom 后重新加载 ROM）
        _fakeHost.SetFrameCount(200);
        _sut.Start();
        await _time.WaitForTimerCountAsync(2, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(2, TestTimeouts.Hang);

        var saves = _fakeSave.SlotSaves.ToList();
        Assert.Equal(2, saves.Count);
        Assert.Equal(100, saves[0].FrameCount);
        Assert.Equal(200, saves[1].FrameCount);
        await _sut.StopAsync();
    }

    // === 自动存档触发条件 ===

    [Fact]
    public async Task RomLoaded_AndFrameProgress_PerformsSave()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(100);
        _fakeHost.SetCurrentRomId("test-rom");
        _fakeHost.SaveStateData = [0x01, 0x02, 0x03];

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(1, TestTimeouts.Hang);

        Assert.Single(_fakeSave.SlotSaves);
        var (userName, romId, slot, dataLen, frame) = _fakeSave.SlotSaves.First();
        Assert.Equal("Default", userName);
        Assert.Equal("test-rom", romId);
        Assert.Equal(AutoSaveService.DefaultAutoSaveSlot, slot);
        Assert.Equal(3, dataLen);
        Assert.Equal(100, frame);
        await _sut.StopAsync();
    }

    [Fact]
    public async Task RomNotLoaded_SkipsSave()
    {
        _fakeHost.SetRomLoaded(false);

        _sut.Start();
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await Task.Delay(50); // 给一点时间确保循环至少跑了一次

        Assert.Empty(_fakeSave.SlotSaves);
        await _sut.StopAsync();
    }

    [Fact]
    public async Task Paused_SkipsSave()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetPaused(true);
        _fakeHost.SetFrameCount(100);

        _sut.Start();
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await Task.Delay(50);

        Assert.Empty(_fakeSave.SlotSaves);
        await _sut.StopAsync();
    }

    [Fact]
    public async Task FrameCountUnchanged_SkipsSave()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(0); // 帧计数为 0 → 无进展
        _fakeHost.SetCurrentRomId("test-rom");

        _sut.Start();
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await Task.Delay(50);

        Assert.Empty(_fakeSave.SlotSaves);
        await _sut.StopAsync();
    }

    // === ROM 切换 ===

    [Fact]
    public async Task RomChange_ResetsFrameBaseline()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(50);
        _fakeHost.SetCurrentRomId("rom-A");
        _fakeHost.SaveStateData = [0x01];

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(1, TestTimeouts.Hang);

        // 切换 ROM：帧计数重置
        _fakeHost.SetFrameCount(10);
        _fakeHost.SetCurrentRomId("rom-B");
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(2, TestTimeouts.Hang);

        var saves = _fakeSave.SlotSaves.ToList();
        Assert.Equal(2, saves.Count);
        Assert.Equal("rom-A", saves[0].RomId);
        Assert.Equal("rom-B", saves[1].RomId);
        Assert.Equal(10L, saves[1].FrameCount);
        await _sut.StopAsync();
    }

    // === 异常韧性 ===

    [Fact]
    public async Task SaveThrows_LoopContinues()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetFrameCount(10);
        _fakeHost.SetCurrentRomId("test-rom");
        _fakeHost.SaveStateData = [0x01];

        _fakeSave.ThrowOnNextSave = new InvalidOperationException("模拟存档失败");

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(1, TestTimeouts.Hang);

        // 第一次抛异常被捕获，循环继续
        // 第二次应该成功
        _time.Advance(TimeSpan.FromSeconds(AutoSaveService.DefaultIntervalSeconds));
        await _fakeSave.SlotSaved.WaitUntilAsync(2, TestTimeouts.Hang);

        Assert.True(_fakeSave.SlotSaves.Count >= 1,
            $"预期 ≥1 次存档（第一次失败后第二次应成功），实际 {_fakeSave.SlotSaves.Count}");
        await _sut.StopAsync();
    }

    // === 间隔和槽位变更 ===

    [Fact]
    public async Task IntervalChange_TakesEffect()
    {
        _sut.AutoSaveInterval = 60; // 改为 60s
        Assert.Equal(60, _sut.AutoSaveInterval);

        // MinIntervalSeconds 下限
        _sut.AutoSaveInterval = 5;
        Assert.Equal(AutoSaveService.MinIntervalSeconds, _sut.AutoSaveInterval);

        await _sut.StopAsync();
    }

    [Fact]
    public async Task SlotChange_ClampsCorrectly()
    {
        _sut.AutoSaveSlot = 5;
        Assert.Equal(5, _sut.AutoSaveSlot);

        _sut.AutoSaveSlot = 15; // 超出上限
        Assert.Equal(9, _sut.AutoSaveSlot);

        _sut.AutoSaveSlot = -1; // 低于下限
        Assert.Equal(0, _sut.AutoSaveSlot);

        await _sut.StopAsync();
    }
}
