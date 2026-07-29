using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Data;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Utilities;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services.RomStorage;

/// <summary>
/// RomStorageService 管理操作集成测试：真实 RomDatabase + 临时目录。
/// 覆盖 LightweightCheckAsync 文件变更处理、PendingDelete 持久化、UploadedAt UtcNow 格式等场景。
/// </summary>
public sealed class RomStorageAdminTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FakeWebHostEnvironment _env;
    private readonly RomDatabase _db;
    private readonly RomStorageService _service;
    private readonly string _romsDir;

    public RomStorageAdminTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-romadmin-" + Guid.NewGuid().ToString("N"));
        _env = new FakeWebHostEnvironment(_tempRoot);
        _romsDir = Path.Combine(_tempRoot, "roms");
        Directory.CreateDirectory(_romsDir);
        // data/roms/ 由 RomStorageService 构造时创建
        _db = new RomDatabase(NullLogger<RomDatabase>.Instance, _env);
        _service = new RomStorageService(NullLogger<RomStorageService>.Instance, _env, _db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ==================== 反射辅助 ====================

    /// <summary>通过反射调用 RomStorageService 的私有 LightweightCheckAsync 方法。</summary>
    private async Task InvokeLightweightCheckAsync()
    {
        var method = typeof(RomStorageService).GetMethod("LightweightCheckAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        var task = (Task)method!.Invoke(_service, null)!;
        await task;
    }

    /// <summary>通过反射调用 RomStorageService 的私有 ImportRomFromFileAsync 方法。</summary>
    private async Task<bool> InvokeImportRomFromFileAsync(string filePath)
    {
        var method = typeof(RomStorageService).GetMethod("ImportRomFromFileAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        var task = (Task<bool>)method!.Invoke(_service, [filePath])!;
        return await task;
    }

    // ==================== 测试用例 ====================

    // ---------------------------------------------------------------
    // 1. 构造函数初始化
    // ---------------------------------------------------------------

    [Fact]
    public void Constructor_InitializesWithDatabase()
    {
        var list = _service.GetRomList();
        Assert.NotNull(list);
        Assert.Empty(list);
    }

    // ---------------------------------------------------------------
    // 2. ImportRomFromBytes 成功
    // ---------------------------------------------------------------

    [Fact]
    public async Task ImportRomFromBytes_Success()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("test-rom.nes", romBytes);

        Assert.NotNull(romId);
        Assert.NotEmpty(romId);

        var info = _service.GetRomInfo(romId);
        Assert.NotNull(info);
        Assert.Equal(romId, info.RomId);
        Assert.Equal("test-rom.nes", info.FileName);
        Assert.Equal(romBytes.Length, info.FileSize);
        Assert.True(info.IsLoadable);

        // UploadedAt 应为 UtcNow（C3 修复验证）
        Assert.Equal(DateTimeKind.Utc, info.UploadedAt.Kind);
        Assert.True((DateTime.UtcNow - info.UploadedAt).TotalMinutes < 1,
            "UploadedAt 应接近当前 UTC 时间");

        // 磁盘文件存在且只读
        var filePath = Path.Combine(_tempRoot, "data", "roms", $"{romId}.nes");
        Assert.True(File.Exists(filePath));
        Assert.True((File.GetAttributes(filePath) & FileAttributes.ReadOnly) != 0,
            "导入的 ROM 文件应标记为只读");

        // 内存缓存可读
        var cached = _service.GetRomBytes(romId);
        Assert.NotNull(cached);
        Assert.Equal(romBytes, cached);
    }

    // ---------------------------------------------------------------
    // 3. GetRomList 按 UploadedAt DESC 排序
    // ---------------------------------------------------------------

    [Fact]
    public async Task GetRomList_ReturnsAllRomsSorted()
    {
        var id1 = await _service.ImportRomFromBytes("rom-a.nes", TestRomFactory.BuildNrom(backgroundColor: 0x00));
        var id2 = await _service.ImportRomFromBytes("rom-b.nes", TestRomFactory.BuildNrom(backgroundColor: 0x10));
        var id3 = await _service.ImportRomFromBytes("rom-c.nes", TestRomFactory.BuildNrom(backgroundColor: 0x20));

        var list = _service.GetRomList();
        Assert.Equal(3, list.Count);
        Assert.Equal(id3, list[0].RomId); // 最新在前
        Assert.Equal(id2, list[1].RomId);
        Assert.Equal(id1, list[2].RomId);
    }

    // ---------------------------------------------------------------
    // 4. GetRomInfo 按 ID 返回记录
    // ---------------------------------------------------------------

    [Fact]
    public async Task GetRomInfo_ReturnsRecordById()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("my-rom.nes", romBytes);
        Assert.NotNull(romId);

        var info = _service.GetRomInfo(romId);
        Assert.NotNull(info);
        Assert.Equal(romId, info.RomId);
        Assert.Equal("my-rom.nes", info.FileName);
        Assert.Equal(romBytes.Length, info.FileSize);
        Assert.NotNull(info.HeaderInfo);
        Assert.True(info.HeaderInfo.IsValid);
    }

    // ---------------------------------------------------------------
    // 5. RenameRom 更新 GameName
    // ---------------------------------------------------------------

    [Fact]
    public async Task RenameRom_UpdatesGameName()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("rename-test.nes", romBytes);
        Assert.NotNull(romId);

        var renamed = await _service.RenameRom(romId, "New Game Name");
        Assert.True(renamed);

        var info = _service.GetRomInfo(romId);
        Assert.NotNull(info);
        Assert.Equal("New Game Name", info.GameName);
    }

    // ---------------------------------------------------------------
    // 6. 无使用计数时直接删除
    // ---------------------------------------------------------------

    [Fact]
    public async Task DeleteRomAsync_WithNoUsage_RemovesRecord()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("delete-test.nes", romBytes);
        Assert.NotNull(romId);

        var filePath = Path.Combine(_tempRoot, "data", "roms", $"{romId}.nes");
        Assert.True(File.Exists(filePath));

        Assert.Equal(0, _service.GetUsageCount(romId));
        await _service.DeleteRomAsync(romId);

        // 数据库记录删除
        Assert.Null(_service.GetRomInfo(romId));
        Assert.Empty(_service.GetRomList());

        // 磁盘文件删除
        Assert.False(File.Exists(filePath), "无引用时删除应同时移除磁盘文件");
    }

    // ---------------------------------------------------------------
    // 7. 有使用计数时标记 PendingDelete
    // ---------------------------------------------------------------

    [Fact]
    public async Task DeleteRomAsync_WithUsage_MarksPendingDelete()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("pending-test.nes", romBytes);
        Assert.NotNull(romId);

        var filePath = Path.Combine(_tempRoot, "data", "roms", $"{romId}.nes");
        _service.AddUsage(romId);
        Assert.Equal(1, _service.GetUsageCount(romId));

        await _service.DeleteRomAsync(romId);

        // 标记 PendingDelete，磁盘文件保留
        var info = _service.GetRomInfo(romId);
        Assert.NotNull(info);
        Assert.False(info.IsLoadable, "使用中删除应标记为不可加载");
        Assert.True(info.PendingDelete, "使用中删除应标记 PendingDelete");
        Assert.True(File.Exists(filePath), "使用中删除应保留磁盘文件");
    }

    // ---------------------------------------------------------------
    // 8. PendingDelete 重启后恢复（C4 修复验证）
    // ---------------------------------------------------------------

    [Fact]
    public async Task GetRomsWithPendingDelete_SurvivesDatabaseRestart()
    {
        var romBytes = TestRomFactory.BuildNrom();
        var romId = await _service.ImportRomFromBytes("survive-test.nes", romBytes);
        Assert.NotNull(romId);

        // 模拟正在使用 → 标记 PendingDelete
        _service.AddUsage(romId);
        await _service.DeleteRomAsync(romId);

        // 重启前列表中应有 PendingDelete 条目
        var pendingList = _service.GetRomsWithPendingDelete();
        Assert.Contains(pendingList, r => r.RomId == romId);

        // 重启数据库（模拟应用重启）
        _db.Dispose();
        using var db2 = new RomDatabase(NullLogger<RomDatabase>.Instance, _env);
        var service2 = new RomStorageService(NullLogger<RomStorageService>.Instance, _env, db2);

        // 重启后 PendingDelete 仍可读（C4：列持久化到 SQLite）
        pendingList = service2.GetRomsWithPendingDelete();
        Assert.Contains(pendingList, r => r.RomId == romId && r.PendingDelete);
    }

    // ---------------------------------------------------------------
    // 9. LightweightCheckAsync 源文件变更 → 旧 RomId 删除 + 重新导入
    // ---------------------------------------------------------------

    [Fact]
    public async Task LightweightCheckAsync_FileChange_ReimportsWithNewRomId()
    {
        // Arrange: 创建源文件并通过 ImportRomFromFileAsync 导入
        var initialRom = TestRomFactory.BuildNrom();
        var srcPath = Path.Combine(_romsDir, "change-test.nes");
        await File.WriteAllBytesAsync(srcPath, initialRom);

        var imported = await InvokeImportRomFromFileAsync(srcPath);
        Assert.True(imported);

        var allRoms = _service.GetRomList();
        var oldRom = Assert.Single(allRoms);
        var oldRomId = oldRom.RomId;
        Assert.NotNull(oldRom.SourceFilePath);

        var oldStorePath = Path.Combine(_tempRoot, "data", "roms", $"{oldRomId}.nes");
        Assert.True(File.Exists(oldStorePath));

        // Act: 修改源文件内容 → 触发 LightweightCheckAsync
        var modifiedRom = TestRomFactory.BuildNrom(backgroundColor: 0x10);
        await File.WriteAllBytesAsync(srcPath, modifiedRom);

        await InvokeLightweightCheckAsync();

        // Assert: 旧记录被删除，新记录被创建（C1 修复验证）
        allRoms = _service.GetRomList();
        Assert.DoesNotContain(allRoms, r => r.RomId == oldRomId);
        Assert.False(File.Exists(oldStorePath), "旧 ROM 磁盘文件应被删除");

        var newRom = Assert.Single(allRoms);
        Assert.NotEqual(oldRomId, newRom.RomId);
        Assert.Equal("change-test.nes", newRom.FileName);

        // UploadedAt 验证（C3 修复验证）
        Assert.Equal(DateTimeKind.Utc, newRom.UploadedAt.Kind);
        Assert.True((DateTime.UtcNow - newRom.UploadedAt).TotalMinutes < 1,
            "重新导入的 ROM 其 UploadedAt 应为 UtcNow");
    }
}
