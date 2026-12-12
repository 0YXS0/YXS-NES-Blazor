using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// NESInstanceManager 测试：房间 → NESRunner 的注册表语义
/// （缺失 ROM 返回 null、按房间注册、同房间重复创建替换旧实例、销毁后移除）。
/// 此前该管理器的覆盖率为 0。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESInstanceManagerTests : IDisposable
{
    private const string RomId = "rom-instance-manager";

    private readonly string _tempRoot;
    private readonly FakeRomStorage _romStorage = new();
    private readonly NESInstanceManager _manager;

    public NESInstanceManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var supporter = new SupporterImpl(
            NullLogger<SupporterImpl>.Instance,
            _romStorage,
            new FakeConfigurationService(),
            new FakeSaveStateService(),
            new FakeWebHostEnvironment(_tempRoot));

        _romStorage.AddRom(RomId, TestRomFactory.BuildNrom(batteryBacked: false));
        _manager = new NESInstanceManager(
            _romStorage, supporter,
            NullLogger<NESInstanceManager>.Instance,
            NullLogger<NESRunner>.Instance);
    }

    public void Dispose()
    {
        _manager.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task CreateAsync_MissingRom_ReturnsNullAndRegistersNothing()
    {
        var runner = await _manager.CreateAsync("room-missing", "no-such-rom");

        Assert.Null(runner);
        Assert.Equal(0, _manager.ActiveCount);
    }

    [Fact]
    public async Task CreateAsync_ValidRom_RegistersRunnerForRoom()
    {
        var runner = await _manager.CreateAsync("room-1", RomId);

        Assert.NotNull(runner);
        Assert.Equal(1, _manager.ActiveCount);
        Assert.Same(runner, _manager.Get("room-1"));
        Assert.Null(_manager.Get("room-2"));
    }

    [Fact]
    public async Task CreateAsync_SameRoomTwice_ReplacesAndKeepsSingleRegistration()
    {
        var first = await _manager.CreateAsync("room-1", RomId);
        var second = await _manager.CreateAsync("room-1", RomId);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Same(second, _manager.Get("room-1"));
        Assert.Equal(1, _manager.ActiveCount);
    }

    [Fact]
    public async Task CreateAsync_DifferentRooms_TracksBoth()
    {
        await _manager.CreateAsync("room-a", RomId);
        await _manager.CreateAsync("room-b", RomId);

        Assert.Equal(2, _manager.ActiveCount);
    }

    [Fact]
    public async Task Destroy_RemovesAndReleasesRunner()
    {
        await _manager.CreateAsync("room-1", RomId);

        _manager.Destroy("room-1");

        Assert.Null(_manager.Get("room-1"));
        Assert.Equal(0, _manager.ActiveCount);
    }

    [Fact]
    public void Destroy_UnknownRoom_DoesNotThrow()
    {
        var ex = Record.Exception(() => _manager.Destroy("room-unknown"));

        Assert.Null(ex);
        Assert.Equal(0, _manager.ActiveCount);
    }
}
