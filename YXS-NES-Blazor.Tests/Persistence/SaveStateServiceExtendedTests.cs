using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Persistence;

/// <summary>
/// 对应《测试与验收策略》v3.0 §11：持久化扩展。
/// 补充 MigrateRoomSavesToUser、ExportSlot/ImportSlot、meta.json 恢复。
/// </summary>
public sealed class SaveStateServiceExtendedTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SaveStateService _svc;

    public SaveStateServiceExtendedTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-save-ext-" + Guid.NewGuid().ToString("N"));
        var env = new FakeWebHostEnvironment(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "state"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "save"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "rooms"));
        _svc = new SaveStateService(NullLogger<SaveStateService>.Instance, env);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // === ExportSlot / ImportSlot ===

    [Fact]
    public void ExportSlot_ThenImportSlot_RoundTrip()
    {
        var data = new byte[] { 0xAA, 0xBB, 0xCC };
        _svc.SaveToSlot("UserX", "rom-exp", 3, data);

        var exported = _svc.ExportSlot("UserX", "rom-exp", 3);
        Assert.NotNull(exported);
        Assert.Equal(data, exported);

        _svc.ImportSlot("UserX", "rom-exp", 7, exported!);
        var imported = _svc.LoadFromSlot("UserX", "rom-exp", 7);
        Assert.NotNull(imported);
        Assert.Equal(data, imported);
    }

    // === MigrateRoomSavesToUser ===

    [Fact]
    public void MigrateRoomSavesToUser_CopiesStateToUserSlot()
    {
        // 创建房间状态文件
        var roomStateDir = Path.Combine(_tempRoot, "data", "rooms", "room-99", "state", "rom-m");
        Directory.CreateDirectory(roomStateDir);
        File.WriteAllText(Path.Combine(roomStateDir, "state.vns"), "room state data");

        _svc.MigrateRoomSavesToUser("room-99", "rom-m", "TargetUser");

        // 验证已迁移到用户存档 slot 9
        var loaded = _svc.LoadFromSlot("TargetUser", "rom-m", 9);
        Assert.NotNull(loaded);

        // 验证原房间目录已删除
        Assert.False(Directory.Exists(roomStateDir));
    }

    [Fact]
    public void MigrateRoomSavesToUser_NoRoomState_NoException()
    {
        // 不存在的房间状态目录 → 不应抛异常
        _svc.MigrateRoomSavesToUser("ghost-room", "rom-x", "UserZ");
    }

    // === meta.json 损坏恢复 ===

    [Fact]
    public void MetaJson_Corrupt_StillDiscoversSlotsFromFiles()
    {
        _svc.SaveToSlot("UserM", "rom-meta", 0, [0x01], frameCount: 10);

        // 破坏 meta.json
        var metaPath = Path.Combine(_tempRoot, "data", "state", "UserM", "rom-meta", "meta.json");
        File.WriteAllText(metaPath, "{{{ bad json");

        // GetSlotsForRom 应从文件系统恢复元数据
        var slots = _svc.GetSlotsForRom("UserM", "rom-meta");
        Assert.True(slots.Count >= 1, "即使 meta.json 损坏，也应从磁盘文件发现槽位");
    }

    // === 并发写入不同 romId 不丢数据 ===

    [Fact]
    public async Task ConcurrentSaves_DifferentRomIds_AllPersisted()
    {
        var tasks = new List<Task>();
        for (int i = 0; i < 10; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(() =>
                _svc.SaveToSlot("UserC", $"rom-{idx}", 0, [(byte)idx])));
        }

        await Task.WhenAll(tasks);

        for (int i = 0; i < 10; i++)
        {
            var loaded = _svc.LoadFromSlot("UserC", $"rom-{i}", 0);
            Assert.NotNull(loaded);
            Assert.Equal(i, loaded![0]);
        }
    }
}
