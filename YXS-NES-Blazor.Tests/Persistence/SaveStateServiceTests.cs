using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Persistence;

/// <summary>
/// 对应《测试与验收策略》v3.0 §11.1-11.3：存档持久化服务。
/// 使用临时目录 + FakeWebHostEnvironment 测试真实文件系统行为。
/// </summary>
public sealed class SaveStateServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SaveStateService _svc;

    public SaveStateServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-savestate-" + Guid.NewGuid().ToString("N"));
        var env = new FakeWebHostEnvironment(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "state"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "save"));
        _svc = new SaveStateService(NullLogger<SaveStateService>.Instance, env);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // === SaveToSlot / LoadFromSlot 往返 ===

    [Fact]
    public void SaveToSlot_ThenLoadFromSlot_RoundTrip()
    {
        var data = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        _svc.SaveToSlot("TestUser", "rom-123", 0, data, frameCount: 100);

        var loaded = _svc.LoadFromSlot("TestUser", "rom-123", 0);
        Assert.NotNull(loaded);
        Assert.Equal(data, loaded);
    }

    [Fact]
    public void SaveToSlot_AllValidSlots_Work()
    {
        var data = new byte[] { 0xAA };
        for (int i = 0; i <= 9; i++)
        {
            _svc.SaveToSlot("TestUser", "rom-all", i, data);
            var loaded = _svc.LoadFromSlot("TestUser", "rom-all", i);
            Assert.NotNull(loaded);
        }
    }

    // === 槽位边界 ===

    [Fact]
    public void SaveToSlot_NegativeIndex_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _svc.SaveToSlot("TestUser", "rom-1", -1, [0x01]));
    }

    [Fact]
    public void SaveToSlot_IndexOutOfRange_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _svc.SaveToSlot("TestUser", "rom-1", 10, [0x01]));
    }

    [Fact]
    public void LoadFromSlot_NonExistent_ReturnsNull()
    {
        var result = _svc.LoadFromSlot("TestUser", "rom-nope", 0);
        Assert.Null(result);
    }

    [Fact]
    public void LoadFromSlot_OutOfRange_ReturnsNull()
    {
        // Load 静默返回 null（与 Save 抛异常不同）
        var result = _svc.LoadFromSlot("TestUser", "rom-1", -1);
        Assert.Null(result);
    }

    // === DeleteSlot + GetSlotsForRom ===

    [Fact]
    public void DeleteSlot_RemovesFile()
    {
        _svc.SaveToSlot("TestUser", "rom-del", 5, [0x01]);
        _svc.DeleteSlot("TestUser", "rom-del", 5);

        Assert.Null(_svc.LoadFromSlot("TestUser", "rom-del", 5));
    }

    [Fact]
    public void GetSlotsForRom_ReturnsSavedSlots()
    {
        _svc.SaveToSlot("TestUser", "rom-meta", 0, [0x01], gameName: "Game A", frameCount: 10);
        _svc.SaveToSlot("TestUser", "rom-meta", 3, [0x02], gameName: "Game B", frameCount: 20);

        var slots = _svc.GetSlotsForRom("TestUser", "rom-meta");
        Assert.Equal(2, slots.Count);
        Assert.Contains(slots, s => s.SlotIndex == 0);
        Assert.Contains(slots, s => s.SlotIndex == 3);
    }

    /// <summary>
    /// 联机房间直接使用房主存档：不同用户在同一 ROM、同一槽位互不可见、互不覆盖。
    /// 「非房主操作不会污染房主存档」的底层保障。
    /// </summary>
    [Fact]
    public void GetSlotsForRom_IsolatesUsers()
    {
        _svc.SaveToSlot("UserA", "rom-shared", 0, [0xAA], gameName: "Host Game");

        // 另一个用户看不到 UserA 的槽位
        Assert.Empty(_svc.GetSlotsForRom("UserB", "rom-shared"));

        // 同槽位写入不覆盖 UserA
        _svc.SaveToSlot("UserB", "rom-shared", 0, [0xBB], gameName: "Guest Game");

        Assert.Equal(new byte[] { 0xAA }, _svc.LoadFromSlot("UserA", "rom-shared", 0));
        Assert.Equal(new byte[] { 0xBB }, _svc.LoadFromSlot("UserB", "rom-shared", 0));

        var slotsA = _svc.GetSlotsForRom("UserA", "rom-shared");
        var slotsB = _svc.GetSlotsForRom("UserB", "rom-shared");
        Assert.Single(slotsA);
        Assert.Single(slotsB);
        Assert.Equal("Host Game", slotsA[0].GameName);
        Assert.Equal("Guest Game", slotsB[0].GameName);
    }

    // === SRAM ===

    [Fact]
    public void SaveSRAM_ThenLoadSRAM_RoundTrip()
    {
        var sram = new byte[] { 0x10, 0x20, 0x30 };
        _svc.SaveSRAM("TestUser", "MyGame.sav", sram);

        var loaded = _svc.LoadSRAM("TestUser", "MyGame.sav");
        Assert.NotNull(loaded);
        Assert.Equal(sram, loaded);
    }

    [Fact]
    public void LoadSRAM_NonExistent_ReturnsNull()
    {
        Assert.Null(_svc.LoadSRAM("TestUser", "NoSuchGame.sav"));
    }

    // === DeleteUserStates / DeleteUserSram ===

    [Fact]
    public void DeleteUserStates_RemovesDirectory()
    {
        _svc.SaveToSlot("DeleteMe", "rom-x", 0, [0x01]);
        Assert.NotNull(_svc.LoadFromSlot("DeleteMe", "rom-x", 0));

        _svc.DeleteUserStates("DeleteMe");
        Assert.Null(_svc.LoadFromSlot("DeleteMe", "rom-x", 0));
    }

    [Fact]
    public void DeleteUserSram_RemovesFile()
    {
        _svc.SaveSRAM("DeleteMe", "Game.sav", [0x01]);
        Assert.NotNull(_svc.LoadSRAM("DeleteMe", "Game.sav"));

        _svc.DeleteUserSram("DeleteMe");
        Assert.Null(_svc.LoadSRAM("DeleteMe", "Game.sav"));
    }

    // === MigrateFromFlatFormat ===

    [Fact]
    public void MigrateFromFlatFormat_CreatesMarkerFile()
    {
        // 创建旧格式文件
        var oldStatePath = Path.Combine(_tempRoot, "data", "state", "oldrom_slot0.vns");
        Directory.CreateDirectory(Path.GetDirectoryName(oldStatePath)!);
        File.WriteAllText(oldStatePath, "old state data");

        _svc.MigrateFromFlatFormat();

        // 迁移后标记文件应存在
        var markerPath = Path.Combine(_tempRoot, "data", "state", ".migrated_v2");
        Assert.True(File.Exists(markerPath));

        // 状态文件已迁移到新路径
        var newPath = Path.Combine(_tempRoot, "data", "state", "Default", "oldrom", "slot_0.vns");
        Assert.True(File.Exists(newPath));
    }

    [Fact]
    public void MigrateFromFlatFormat_SecondRun_IsIdempotent()
    {
        var oldStatePath = Path.Combine(_tempRoot, "data", "state", "idem_slot0.vns");
        File.WriteAllText(oldStatePath, "data");

        _svc.MigrateFromFlatFormat();
        _svc.MigrateFromFlatFormat(); // 第二次执行被标记文件阻止
        // 不应抛异常或破坏数据
    }
}
