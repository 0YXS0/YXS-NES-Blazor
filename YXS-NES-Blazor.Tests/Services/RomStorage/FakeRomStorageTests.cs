using System.Linq;
using System.Reflection;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services.RomStorage;

/// <summary>
/// FakeRomStorage 接口契约测试，覆盖 13 项场景。
/// 使用 TestRomFactory 生成确定性 NROM，不依赖磁盘或 Core 静态状态。
/// </summary>
public sealed class FakeRomStorageTests
{
    private const string DefaultRomId = "rom-001";
    private static byte[] DefaultRom => TestRomFactory.BuildNrom();

    // =============================================
    // 1. 构造初始状态
    // =============================================

    [Fact]
    public void Constructor_InitialState_HasNoRoms()
    {
        var storage = new FakeRomStorage();

        Assert.Empty(storage.GetRomList());
        Assert.Null(storage.GetRomBytes("any"));
        Assert.Null(storage.GetRomInfo("any"));
        Assert.Null(storage.ParseRomHeader("any"));
    }

    // =============================================
    // 2. AddRom 存储与元数据
    // =============================================

    [Fact]
    public void AddRom_StoresRomBytesAndCreatesMetadata()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        storage.AddRom(DefaultRomId, rom);

        // 字节存储
        var bytes = storage.GetRomBytes(DefaultRomId);
        Assert.NotNull(bytes);
        Assert.Equal(rom, bytes);

        // 元数据字段
        var info = storage.GetRomInfo(DefaultRomId);
        Assert.NotNull(info);
        Assert.Equal(DefaultRomId, info.RomId);
        Assert.Equal(DefaultRomId, info.RomId);
        Assert.Equal(rom.Length, info.FileSize);
        Assert.True(info.IsLoadable);
        Assert.NotNull(info.HeaderInfo);
    }

    // =============================================
    // 3. 头部信息解析
    // =============================================

    [Fact]
    public void AddRom_ParsesRomHeaderCorrectly()
    {
        var storage = new FakeRomStorage();
        var rom = TestRomFactory.BuildNrom(batteryBacked: true);

        storage.AddRom(DefaultRomId, rom);

        // 通过 ParseRomHeader 方法
        var header = storage.ParseRomHeader(DefaultRomId);
        Assert.NotNull(header);
        Assert.True(header!.IsValid);
        Assert.Equal(0, header.MapperNo);
        Assert.Equal(16, header.PrgRomSize);  // 1 page × 16KB
        Assert.Equal(8, header.ChrRomSize);   // 1 page × 8KB
        Assert.True(header.HasSRAM);          // batteryBacked=true → control1 bit1=1
        Assert.Equal("Horizontal", header.Mirroring);

        // 通过 GetRomInfo 的缓存 HeaderInfo 路径也应一致
        var info = storage.GetRomInfo(DefaultRomId);
        Assert.NotNull(info);
        Assert.NotNull(info!.HeaderInfo);
        Assert.Equal(0, info.HeaderInfo.MapperNo);
        Assert.Equal(16, info.HeaderInfo.PrgRomSize);
    }

    // =============================================
    // 4. GetRomBytes 返回原引用
    // =============================================

    [Fact]
    public void GetRomBytes_ReturnsStoredBytes()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        storage.AddRom(DefaultRomId, rom);

        var result = storage.GetRomBytes(DefaultRomId);
        Assert.Same(rom, result); // 同一引用（Fake 直接存引用）
    }

    // =============================================
    // 5. GetRomBytes 缺失时返回 null
    // =============================================

    [Fact]
    public void GetRomBytes_ReturnsNull_WhenRomIdNotFound()
    {
        var storage = new FakeRomStorage();
        Assert.Null(storage.GetRomBytes("nonexistent"));
    }

    // =============================================
    // 6. GetRomList 倒序排序
    // =============================================

    [Fact]
    public void GetRomList_ReturnsAllRomsSortedByUploadedAtDesc()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        // 按序添加 3 个 ROM，UploadedAt 依次递增
        storage.AddRom("rom-001", rom);
        storage.AddRom("rom-002", rom);
        storage.AddRom("rom-003", rom);

        var list = storage.GetRomList();

        Assert.Equal(3, list.Count);
        Assert.Equal("rom-003", list[0].RomId);
        Assert.Equal("rom-002", list[1].RomId);
        Assert.Equal("rom-001", list[2].RomId);
    }

    // =============================================
    // 7. GetRomInfo 返回正确字段
    // =============================================

    [Fact]
    public void GetRomInfo_ReturnsCorrectRomInfo()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        storage.AddRom(DefaultRomId, rom);

        var info = storage.GetRomInfo(DefaultRomId);
        Assert.NotNull(info);
        Assert.Equal(DefaultRomId, info!.RomId);
        Assert.Equal(DefaultRomId, info.RomId);
        Assert.Equal(rom.Length, info.FileSize);
        Assert.True(info.IsLoadable);
        Assert.InRange(info.UploadedAt, DateTime.UtcNow.AddSeconds(-5), DateTime.UtcNow.AddSeconds(5));
    }

    // =============================================
    // 8. GetRomInfo 缺失时返回 null
    // =============================================

    [Fact]
    public void GetRomInfo_ReturnsNull_WhenRomIdNotFound()
    {
        var storage = new FakeRomStorage();
        Assert.Null(storage.GetRomInfo("nonexistent"));
    }

    // =============================================
    // 9. DeleteRom 清理所有集合
    // =============================================

    [Fact]
    public async Task DeleteRom_RemovesFromAllCollections()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        storage.AddRom(DefaultRomId, rom);
        // 预置使用计数
        storage.AddUsage(DefaultRomId);

        // 前置条件：所有读写路径正常
        Assert.NotNull(storage.GetRomBytes(DefaultRomId));
        Assert.NotNull(storage.GetRomInfo(DefaultRomId));
        Assert.NotNull(storage.ParseRomHeader(DefaultRomId));

        await storage.DeleteRomAsync(DefaultRomId);

        // 清除后所有路径返回 null
        Assert.Null(storage.GetRomBytes(DefaultRomId));
        Assert.Null(storage.GetRomInfo(DefaultRomId));
        Assert.Null(storage.ParseRomHeader(DefaultRomId));

        // _usageCounts 清理后 RemoveUsage 不抛异常
        storage.RemoveUsage(DefaultRomId);
    }

    // =============================================
    // 10. MarkAsFailed 设置 IsLoadable=false
    // =============================================

    [Fact]
    public void MarkAsFailed_SetsIsLoadableFalse()
    {
        var storage = new FakeRomStorage();

        storage.AddRom(DefaultRomId, DefaultRom);

        // 前置条件：可加载
        var info = storage.GetRomInfo(DefaultRomId);
        Assert.True(info!.IsLoadable);

        storage.MarkAsFailed(DefaultRomId);

        // 标记后不可加载
        Assert.False(info.IsLoadable);
        // 通过 GetRomInfo 重新获取也应一致
        var info2 = storage.GetRomInfo(DefaultRomId);
        Assert.False(info2!.IsLoadable);
    }

    // =============================================
    // 11. 收藏完整生命周期
    // =============================================

    [Fact]
    public void AddFavorite_RemoveFavorite_IsFavorite_FullCycle()
    {
        const string userName = "testUser";
        var storage = new FakeRomStorage();

        storage.AddRom(DefaultRomId, DefaultRom);

        // 初始空
        Assert.Empty(storage.GetFavorites(userName));
        Assert.False(storage.IsFavorite(userName, DefaultRomId));

        // 添加收藏
        storage.AddFavorite(userName, DefaultRomId);
        Assert.Single(storage.GetFavorites(userName));
        Assert.True(storage.IsFavorite(userName, DefaultRomId));

        // 幂等：重复添加同一 ROM → 仍然 1 条
        storage.AddFavorite(userName, DefaultRomId);
        Assert.Single(storage.GetFavorites(userName));

        // 取消收藏
        storage.RemoveFavorite(userName, DefaultRomId);
        Assert.Empty(storage.GetFavorites(userName));
        Assert.False(storage.IsFavorite(userName, DefaultRomId));

        // 二次取消不抛异常
        storage.RemoveFavorite(userName, DefaultRomId);
    }

    // =============================================
    // 12. 游玩历史去重与截断
    // =============================================

    [Fact]
    public void AddPlayHistory_DeduplicatesAndTrimsTo20()
    {
        const string userName = "testUser";
        var storage = new FakeRomStorage();
        var rom = DefaultRom;
        const string romA = "rom-A";
        const string romB = "rom-B";

        storage.AddRom(romA, rom);
        storage.AddRom(romB, rom);

        // 同 ROM 添加两次 → 去重保留最新
        storage.AddPlayHistory(userName, romA, 10);
        storage.AddPlayHistory(userName, romA, 20);

        var hist = storage.GetPlayHistory(userName);
        Assert.Single(hist);
        Assert.Equal(romA, hist[0].RomId);
        Assert.Equal(20, hist[0].DurationSeconds);

        // 添加 25 条 → 截断为 20
        for (int i = 0; i < 25; i++)
            storage.AddPlayHistory(userName, $"rom-{i:D3}", 1);

        hist = storage.GetPlayHistory(userName);
        Assert.Equal(20, hist.Count);
        // 保留最近 20 条，最后一条为 rom-024
        Assert.Equal("rom-024", hist[^1].RomId);
    }

    // =============================================
    // 13. ImportRomFromBytes 创建正确的 RomFileInfo（不含遗留字段）
    // =============================================

    [Fact]
    public async Task ImportRomFromBytes_CreatesRomFileInfoWithoutLegacyFields()
    {
        var storage = new FakeRomStorage();
        var rom = DefaultRom;

        var romId = await storage.ImportRomFromBytes("test-game.nes", rom);
        Assert.NotNull(romId);

        var info = storage.GetRomInfo(romId!);
        Assert.NotNull(info);
        Assert.Equal(romId, info!.RomId);
        Assert.Equal(rom.Length, info.FileSize);
        Assert.NotNull(info.GameName);
        Assert.True(info.IsLoadable);
        Assert.NotNull(info.HeaderInfo);
    }

    // =============================================
    // 13.5 RomFileInfo 不包含已删除的遗留属性
    // =============================================

    [Fact]
    public void RomFileInfo_DoesNotContainRemovedProperties()
    {
        var propNames = typeof(RomFileInfo).GetProperties()
            .Select(p => p.Name).ToList();

        Assert.DoesNotContain("FileName", propNames);
        Assert.DoesNotContain("SourceFilePath", propNames);
        Assert.DoesNotContain("LastKnownSize", propNames);
        Assert.DoesNotContain("LastKnownWriteTime", propNames);
    }

    // =============================================
    // 14. 使用计数引用计数
    // =============================================

    [Fact]
    public void AddUsage_RemoveUsage_ReferenceCounting()
    {
        var storage = new FakeRomStorage();

        storage.AddRom(DefaultRomId, DefaultRom);

        // AddUsage 3 次 → 计数 3
        storage.AddUsage(DefaultRomId);
        storage.AddUsage(DefaultRomId);
        storage.AddUsage(DefaultRomId);

        // RemoveUsage 3 次 → 归零，不抛异常
        storage.RemoveUsage(DefaultRomId);
        storage.RemoveUsage(DefaultRomId);
        storage.RemoveUsage(DefaultRomId);

        // 已归零后再 RemoveUsage 不抛异常（CAS 循环安全退出）
        storage.RemoveUsage(DefaultRomId);
    }
}
