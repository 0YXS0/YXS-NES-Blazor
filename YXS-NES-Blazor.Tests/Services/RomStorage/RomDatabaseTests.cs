using System.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Data;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Utilities;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services.RomStorage;

/// <summary>
/// 对应《测试与验收策略》v3.0：RomDatabase CRUD/降级/去重/截断/Dispose 测试。
/// 每个测试通过临时目录完全隔离，使用 FakeWebHostEnvironment + NullLogger。
/// </summary>
public sealed class RomDatabaseTests : IDisposable
{
    private readonly string _tempRoot;

    public RomDatabaseTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-romdb-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>使用 TestRomFactory.Nrom 构建带真实 HeaderInfo 的 RomFileInfo。</summary>
    private static RomFileInfo CreateRomInfo(string romId, string? fileHash = null)
    {
        var romBytes = TestRomFactory.BuildNrom();
        var header = RomParser.ParseHeader(romBytes);
        return new RomFileInfo
        {
            RomId = romId,
            FileSize = romBytes.Length,
            UploadedAt = DateTime.UtcNow,
            HeaderInfo = header,
            IsLoadable = true,
            FileHash = fileHash ?? TestRomFactory.Sha256Hex(romBytes),
        };
    }

    // ================================================================
    // Test 1: 构造函数创建数据库文件与表
    // ================================================================

    [Fact]
    public void Constructor_CreatesDatabaseAndTables()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        Assert.True(db.IsAvailable);
        Assert.True(File.Exists(Path.Combine(_tempRoot, "data", "roms.db")));
    }

    // ================================================================
    // Test 2: 初始化失败时静默降级
    // ================================================================

    [Fact]
    public void Constructor_WhenInitFails_DegradesGracefully()
    {
        // 在 tempRoot/data 路径放一个文件，阻塞 Directory.CreateDirectory
        Directory.CreateDirectory(_tempRoot);
        var env = new FakeWebHostEnvironment(_tempRoot);
        var dataPath = Path.Combine(_tempRoot, "data");
        File.WriteAllText(dataPath, "blocker");

        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        Assert.False(db.IsAvailable);

        // 所有方法静默降级，返回默认值
        Assert.Empty(db.GetAllRoms());
        Assert.Null(db.GetRom("any-id"));
        Assert.Null(db.GetRomByHash("any-hash"));

        // 写入方法不抛异常
        var info = CreateRomInfo("test");
        db.InsertRom(info);
        db.UpdateRom(info);
        db.DeleteRom("test");

        // 收藏方法降级
        Assert.Empty(db.GetFavorites("user"));
        db.AddFavorite("user", "rom");
        db.RemoveFavorite("user", "rom");
        Assert.False(db.IsFavorite("user", "rom"));

        // 历史方法降级
        Assert.Empty(db.GetPlayHistory("user"));
        db.AddPlayHistory("user", "rom", 60);
    }

    // ================================================================
    // Test 3: InsertRom 后 GetAllRoms 可查
    // ================================================================

    [Fact]
    public void InsertRom_AddsRecord()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var info = CreateRomInfo("rom-001");
        db.InsertRom(info);

        var all = db.GetAllRoms();
        Assert.Single(all);
        Assert.Equal("rom-001", all[0].RomId);
    }

    // ================================================================
    // Test 4: 多记录按 UploadedAt DESC 排序
    // ================================================================

    [Fact]
    public void GetAllRoms_ReturnsAllRecordsSorted()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var r1 = CreateRomInfo("rom-001");
        r1.UploadedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var r2 = CreateRomInfo("rom-002");
        r2.UploadedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var r3 = CreateRomInfo("rom-003");
        r3.UploadedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        db.InsertRom(r1);
        db.InsertRom(r2);
        db.InsertRom(r3);

        var all = db.GetAllRoms();
        Assert.Equal(3, all.Count);
        Assert.Equal("rom-002", all[0].RomId); // 3月（最新）
        Assert.Equal("rom-003", all[1].RomId); // 2月
        Assert.Equal("rom-001", all[2].RomId); // 1月（最旧）
    }

    // ================================================================
    // Test 5: GetRom 按 ID 返回匹配记录
    // ================================================================

    [Fact]
    public void GetRom_ReturnsRecordById()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var info = CreateRomInfo("rom-001");
        db.InsertRom(info);

        var result = db.GetRom("rom-001");
        Assert.NotNull(result);
        Assert.Equal("rom-001", result.RomId);
        Assert.Equal(info.FileSize, result.FileSize);
        Assert.True(result.IsLoadable);
        Assert.NotNull(result.HeaderInfo);
        Assert.True(result.HeaderInfo.IsValid);
    }

    // ================================================================
    // Test 6: GetRom 返回 null — ID 不存在
    // ================================================================

    [Fact]
    public void GetRom_ReturnsNull_WhenRomIdNotFound()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        Assert.Null(db.GetRom("non-existent-id"));
    }

    // ================================================================
    // Test 7: GetRomByHash 按哈希查找
    // ================================================================

    [Fact]
    public void GetRomByHash_FindsRecordByHash()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var hash = TestRomFactory.Sha256Hex(TestRomFactory.BuildNrom());
        var info = CreateRomInfo("rom-001", fileHash: hash);
        db.InsertRom(info);

        var result = db.GetRomByHash(hash);
        Assert.NotNull(result);
        Assert.Equal("rom-001", result.RomId);
    }

    // ================================================================
    // Test 8: UpdateRom 修改已有记录
    // ================================================================

    [Fact]
    public void UpdateRom_ModifiesExistingRecord()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var info = CreateRomInfo("rom-001");
        info.IsLoadable = true;
        db.InsertRom(info);

        // 修改字段
        info.IsLoadable = false;
        info.GameName = "Updated Name";
        db.UpdateRom(info);

        var result = db.GetRom("rom-001");
        Assert.NotNull(result);
        Assert.Equal("Updated Name", result.GameName);
        Assert.False(result.IsLoadable);
    }

    // ================================================================
    // Test 10: DeleteRom 删除后 GetRom 返回 null
    // ================================================================

    [Fact]
    public void DeleteRom_RemovesRecord()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var info = CreateRomInfo("rom-001");
        db.InsertRom(info);
        Assert.NotNull(db.GetRom("rom-001"));

        db.DeleteRom("rom-001");
        Assert.Null(db.GetRom("rom-001"));
        Assert.Empty(db.GetAllRoms());
    }

    // ================================================================
    // Test 11: 收藏全周期 + 幂等
    // ================================================================

    [Fact]
    public void AddFavorite_RemoveFavorite_IsFavorite()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        const string userName = "test-user";
        const string romId = "rom-001";

        // 初始状态：未收藏
        Assert.False(db.IsFavorite(userName, romId));
        Assert.Empty(db.GetFavorites(userName));

        // 添加收藏（幂等：重复添加不报错）
        db.AddFavorite(userName, romId);
        Assert.True(db.IsFavorite(userName, romId));
        Assert.Single(db.GetFavorites(userName));
        Assert.Equal(romId, db.GetFavorites(userName)[0]);

        // 幂等：再次添加不影响
        db.AddFavorite(userName, romId);
        Assert.True(db.IsFavorite(userName, romId));
        Assert.Single(db.GetFavorites(userName));

        // 取消收藏
        db.RemoveFavorite(userName, romId);
        Assert.False(db.IsFavorite(userName, romId));
        Assert.Empty(db.GetFavorites(userName));
    }

    // ================================================================
    // Test 12: 游玩历史去重 + 截断 20 条
    // ================================================================

    [Fact]
    public void AddPlayHistory_DeduplicatesAndTrimsTo20()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        const string userName = "test-user";

        // Part 1: 同 ROM 去重——添加 3 次只保留最新一条
        db.AddPlayHistory(userName, "rom-dup", 10);
        db.AddPlayHistory(userName, "rom-dup", 20);
        db.AddPlayHistory(userName, "rom-dup", 30);

        var hist = db.GetPlayHistory(userName);
        Assert.Single(hist);
        Assert.Equal("rom-dup", hist[0].RomId);
        Assert.Equal(30, hist[0].DurationSeconds);

        // Part 2: 追加 24 条不同 ROM（累计 25 条），截断至 20
        for (int i = 0; i < 24; i++)
            db.AddPlayHistory(userName, $"unique-rom-{i:D2}", 10);

        hist = db.GetPlayHistory(userName);
        Assert.Equal(20, hist.Count);

        // 部分 3：重新添加 "rom-dup"（去重并确保它在截断范围内）
        db.AddPlayHistory(userName, "rom-dup", 40);
        hist = db.GetPlayHistory(userName);
        Assert.Equal(20, hist.Count);
        Assert.Contains(hist, h => h.RomId == "rom-dup" && h.DurationSeconds == 40);
    }

    // ================================================================
    // Test 13: 游玩历史按时间倒序
    // ================================================================

    [Fact]
    public void GetPlayHistory_ReturnsHistorySortedByPlayedAtDesc()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        const string userName = "test-user";

        // 因 AddPlayHistory 内部使用 DateTime.UtcNow，逐条添加会产生递增时间戳
        db.AddPlayHistory(userName, "rom-first", 10);
        Thread.Sleep(2); // 确保时间戳有足够间隔
        db.AddPlayHistory(userName, "rom-second", 20);
        Thread.Sleep(2);
        db.AddPlayHistory(userName, "rom-third", 30);

        var hist = db.GetPlayHistory(userName);
        Assert.Equal(3, hist.Count);

        // 最新添加的排在最前
        Assert.Equal("rom-third", hist[0].RomId);
        Assert.Equal("rom-second", hist[1].RomId);
        Assert.Equal("rom-first", hist[2].RomId);

        // 验证时间戳递增（确保排序有意义）
        Assert.True(hist[0].PlayedAt >= hist[1].PlayedAt);
        Assert.True(hist[1].PlayedAt >= hist[2].PlayedAt);
    }

    // ================================================================
    // Test 14: Dispose 后方法返回默认值
    // ================================================================

    // ================================================================
    // Test 14: ReadRomInfo 新列布局正确性验证
    // ================================================================

    [Fact]
    public void GetRom_ReadsAllFieldsWithNewColumnLayout()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var romBytes = TestRomFactory.BuildNrom(batteryBacked: true);
        var hash = TestRomFactory.Sha256Hex(romBytes);
        var header = RomParser.ParseHeader(romBytes);
        var info = new RomFileInfo
        {
            RomId = "col-test",
            FileSize = romBytes.Length,
            GameName = "Test Game",
            UploadedAt = new DateTime(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc),
            HeaderInfo = header,
            IsLoadable = true,
            FileHash = hash,
            PendingDelete = true,
        };
        db.InsertRom(info);

        var result = db.GetRom("col-test");
        Assert.NotNull(result);
        Assert.Equal("col-test", result.RomId);
        Assert.Equal(romBytes.Length, result.FileSize);
        Assert.Equal("Test Game", result.GameName);
        Assert.Equal(DateTimeKind.Utc, result.UploadedAt.Kind);
        Assert.True(result.IsLoadable);
        Assert.Equal(hash, result.FileHash);
        Assert.True(result.PendingDelete);
        Assert.NotNull(result.HeaderInfo);
        Assert.True(result.HeaderInfo.IsValid);
        Assert.Equal(0, result.HeaderInfo.MapperNo);
        Assert.True(result.HeaderInfo.HasSRAM);
    }

    // ================================================================
    // Test 15: GetRomByHash 在新列布局下仍然正常工作
    // ================================================================

    [Fact]
    public void GetRomByHash_WorksWithNewColumnLayout()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        using var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        var hash = TestRomFactory.Sha256Hex(TestRomFactory.BuildNrom());
        var info = CreateRomInfo("hash-test", fileHash: hash);
        info.GameName = "Hash Game";
        db.InsertRom(info);

        var result = db.GetRomByHash(hash);
        Assert.NotNull(result);
        Assert.Equal("hash-test", result.RomId);
        Assert.Equal("Hash Game", result.GameName);
    }

    // ================================================================
    // Test 16: RomDatabase 不包含已删除的方法
    // ================================================================

    [Fact]
    public void RomDatabase_DoesNotContainRemovedMethods()
    {
        var methodNames = typeof(RomDatabase).GetMethods(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(m => m.Name).ToList();

        Assert.DoesNotContain("GetRomBySourcePath", methodNames);
    }

    public void Dispose_ReleasesResources()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        var db = new RomDatabase(NullLogger<RomDatabase>.Instance, env);

        // 先插入一条记录确认数据库正常工作
        var info = CreateRomInfo("rom-001");
        db.InsertRom(info);
        Assert.Single(db.GetAllRoms());

        // Dispose 不抛异常
        db.Dispose();

        // Dispose 后 _connection 已关闭，SemaphoreSlim 已释放。
        // 对外方法因 _readLock/_writeLock 已释放而抛出 ObjectDisposedException
        // （锁获取在 try-catch 外部，故异常由调用方承担）
        Assert.Throws<ObjectDisposedException>(() => db.GetAllRoms());
        Assert.Throws<ObjectDisposedException>(() => db.GetRom("rom-001"));
        Assert.Throws<ObjectDisposedException>(() => db.GetRomByHash("hash"));
        Assert.Throws<ObjectDisposedException>(() => db.InsertRom(info));
        Assert.Throws<ObjectDisposedException>(() => db.UpdateRom(info));
        Assert.Throws<ObjectDisposedException>(() => db.DeleteRom("test"));
        Assert.Throws<ObjectDisposedException>(() => db.GetFavorites("user"));
        Assert.Throws<ObjectDisposedException>(() => db.AddFavorite("user", "rom"));
        Assert.Throws<ObjectDisposedException>(() => db.RemoveFavorite("user", "rom"));
        Assert.Throws<ObjectDisposedException>(() => db.IsFavorite("user", "rom"));
        Assert.Throws<ObjectDisposedException>(() => db.GetPlayHistory("user"));
        Assert.Throws<ObjectDisposedException>(() => db.AddPlayHistory("user", "rom", 60));
    }
}
