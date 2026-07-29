using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.1：NESHostService 单机会话。
/// 用 FakeRomStorage + FakeSupporter + 真实 UserService 构造，
/// 通过 NesCoreFixture 初始化 Core 静态状态。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESHostServiceTests : IDisposable
{
    private readonly NesCoreFixture _fixture;
    private readonly string _tempRoot;
    private readonly FakeRomStorage _romStorage;
    private readonly InputPollingService _inputPolling;
    private readonly UserService _userService;
    private readonly FakeConfigurationService _configService;

    public NESHostServiceTests(NesCoreFixture fixture)
    {
        _fixture = fixture;
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "users"));

        var env = new FakeWebHostEnvironment(_tempRoot);
        var cookieSigner = new CookieSigner(new EphemeralDataProtectionProvider());
        _configService = new FakeConfigurationService();
        _userService = new UserService(NullLogger<UserService>.Instance, env, cookieSigner,
            new FakeSaveStateService(), _configService);
        _romStorage = new FakeRomStorage();
        _inputPolling = new InputPollingService(NullLogger<InputPollingService>.Instance);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private NESHostService CreateService()
        => new(NullLogger<NESHostService>.Instance, NullLogger<NESRunner>.Instance,
            _romStorage, _fixture.Supporter, _inputPolling, _configService, _userService);

    private void AddTestRom(string romId)
    {
        var romBytes = TestRomFactory.BuildNrom();
        _fixture.WriteRomFile(romBytes, $"{romId}.nes");
        _romStorage.AddRom(romId, romBytes);
    }

    // === 初始状态 ===

    [Fact]
    public void Constructor_InitialState_NoRomLoaded()
    {
        using var svc = CreateService();
        Assert.False(svc.IsRomLoaded);
        Assert.False(svc.IsRunning);
        Assert.False(svc.IsPaused);
        Assert.Null(svc.CurrentRomId);
    }

    // === LoadRomAsync ===

    [Fact]
    public async Task LoadRomAsync_ValidRom_Succeeds()
    {
        using var svc = CreateService();
        AddTestRom("test-rom");
        var result = await svc.LoadRomAsync("test-rom");
        Assert.True(result);
        Assert.True(svc.IsRomLoaded);
        Assert.True(svc.IsRunning);
        Assert.Equal("test-rom", svc.CurrentRomId);
    }

    [Fact]
    public async Task LoadRomAsync_RomNotFound_ReturnsFalse()
    {
        using var svc = CreateService();
        var result = await svc.LoadRomAsync("nonexistent");
        Assert.False(result);
        Assert.False(svc.IsRomLoaded);
    }

    [Fact]
    public async Task LoadRomAsync_ReplaceLoadedRom_Succeeds()
    {
        using var svc = CreateService();
        AddTestRom("rom-a");
        AddTestRom("rom-b");
        await svc.LoadRomAsync("rom-a");
        var result = await svc.LoadRomAsync("rom-b");
        Assert.True(result);
        Assert.Equal("rom-b", svc.CurrentRomId);
    }

    // === UnloadRom ===

    [Fact]
    public async Task UnloadRom_ClearsState()
    {
        using var svc = CreateService();
        AddTestRom("rom-unload");
        await svc.LoadRomAsync("rom-unload");
        svc.UnloadRom();
        Assert.False(svc.IsRomLoaded);
        Assert.False(svc.IsRunning);
    }

    // === Pause / Resume ===

    [Fact]
    public async Task Pause_ThenResume_TogglesState()
    {
        using var svc = CreateService();
        AddTestRom("rom-pr");
        await svc.LoadRomAsync("rom-pr");
        svc.Pause();
        Assert.True(svc.IsPaused);
        Assert.False(svc.IsRunning);
        svc.Resume();
        Assert.False(svc.IsPaused);
        Assert.True(svc.IsRunning);
    }

    [Fact]
    public void Resume_WithoutRom_NoEffect()
    {
        using var svc = CreateService();
        svc.Resume();
        Assert.False(svc.IsRunning);
    }

    // === Tick ===

    [Fact]
    public async Task Tick_AdvancesFrameCount()
    {
        using var svc = CreateService();
        AddTestRom("rom-tick");
        await svc.LoadRomAsync("rom-tick");
        svc.Tick();
        svc.Tick();
        svc.Tick();
        Assert.Equal(3u, svc.FrameCount);
    }

    [Fact]
    public void Tick_WithoutRom_NoEffect()
    {
        using var svc = CreateService();
        svc.Tick();
        Assert.Equal(0u, svc.FrameCount);
    }

    // === 速度倍率 ===

    [Fact]
    public void SetSpeedMultiplier_ClampedToRange()
    {
        using var svc = CreateService();
        svc.SetSpeedMultiplier(10.0);
        Assert.Equal(4.0, svc.SpeedMultiplier);
        svc.SetSpeedMultiplier(0.01);
        Assert.Equal(0.25, svc.SpeedMultiplier);
    }

    // === 存档往返 ===

    [Fact]
    public async Task GetSaveState_AfterTick_ReturnsData()
    {
        using var svc = CreateService();
        AddTestRom("rom-save");
        await svc.LoadRomAsync("rom-save");
        svc.Tick();
        var state = svc.GetSaveState();
        Assert.NotNull(state);
        Assert.True(state!.Length > 0);
    }

    [Fact]
    public async Task SaveState_RoundTrip_PreservesFrameCount()
    {
        using var svc = CreateService();
        AddTestRom("rom-rt");
        await svc.LoadRomAsync("rom-rt");
        for (int i = 0; i < 5; i++) svc.Tick();
        var state = svc.GetSaveState()!;
        var frameCount = svc.FrameCount;
        svc.LoadSaveState(state);
        Assert.Equal(frameCount, svc.FrameCount);
    }

    // === Dispose ===

    [Fact]
    public async Task Dispose_ClearsState()
    {
        using var svc = CreateService();
        AddTestRom("rom-dispose");
        await svc.LoadRomAsync("rom-dispose");
        svc.Dispose();
        Assert.False(svc.IsRomLoaded);
        Assert.Null(svc.CurrentRomId);
    }

    // === 控制器输入 ===

    [Fact]
    public async Task SetControllerState_ThenTick_AggregatesInput()
    {
        using var svc = CreateService();
        AddTestRom("rom-input");
        await svc.LoadRomAsync("rom-input");
        var state = new ControllerState();
        state.raw0 = (uint)EnumButtonType.A;
        svc.SetControllerState(state);
        svc.Tick();
        // 不应抛异常，帧应推进
        Assert.True(svc.FrameCount > 0);
    }

    // === FourPlayer ===

    [Fact]
    public async Task LoadRomAsync_DefaultPortAssignment_FourPlayerFalse()
    {
        using var svc = CreateService();
        // 默认配置：PortProfileAssignment = {0, 0, 0, 0}，1 种方案 → fourPlayer=false
        // FakeConfigurationService 默认配置已满足此条件
        AddTestRom("rom-4p-def");
        var result = await svc.LoadRomAsync("rom-4p-def");
        Assert.True(result);
        Assert.False(svc.FourPlayer, "默认端口分配（全部相同方案）不应启用四人模式");
    }

    [Fact]
    public async Task LoadRomAsync_FourDistinctPortAssignments_FourPlayerTrue()
    {
        using var svc = CreateService();
        // 设置 4 种不同端口分配 → 4 个不同方案 → fourPlayer=true
        _configService.GetConfig().webKeyMap.Profiles = new List<CfgKeyProfile>
        {
            new CfgKeyProfile { Name = "P1", KeyMap = new Dictionary<string, string> { ["UP"] = "KeyW" } },
            new CfgKeyProfile { Name = "P2", KeyMap = new Dictionary<string, string> { ["UP"] = "ArrowUp" } },
            new CfgKeyProfile { Name = "P3", KeyMap = new Dictionary<string, string> { ["UP"] = "KeyI" } },
            new CfgKeyProfile { Name = "P4", KeyMap = new Dictionary<string, string> { ["UP"] = "Numpad8" } },
        };
        _configService.GetConfig().webKeyMap.PortProfileAssignment = new[] { 0, 1, 2, 3 };

        AddTestRom("rom-4p-true");
        var result = await svc.LoadRomAsync("rom-4p-true");
        Assert.True(result);
        Assert.True(svc.FourPlayer, "4 种不同端口分配应启用四人模式");
    }
}
