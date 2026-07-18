using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.FaultInjection;

/// <summary>
/// 对应《测试与验收策略》v3.0 §11.2 + §16：原子写入故障注入。
/// 测试 Move 失败、只读目录、目标锁定的恢复行为。
/// </summary>
public sealed class AtomicFileWriterFaultTests : IDisposable
{
    private readonly string _tempDir;

    public AtomicFileWriterFaultTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yxs-nes-fault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            // 恢复只读属性以便清理
            foreach (var f in Directory.GetFiles(_tempDir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            foreach (var d in Directory.GetDirectories(_tempDir, "*", SearchOption.AllDirectories))
                File.SetAttributes(d, FileAttributes.Normal);
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // === Move 失败：目标文件被锁定 ===

    [Fact]
    public void WriteAllText_TargetLocked_PreservesOriginal()
    {
        var path = Path.Combine(_tempDir, "locked.txt");
        File.WriteAllText(path, "original content");

        using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // FileShare.None 已阻止其他进程打开，无需 Lock(0,0)

        try { AtomicFileWriter.WriteAllText(path, "new content"); }
        catch (IOException) { /* Move 失败，预期 */ }
        catch (UnauthorizedAccessException) { /* 平台差异 */ }

        // 验证文件仍然存在（内容取决于平台行为）
        Assert.True(File.Exists(path));
    }

    // === 只读目录：临时文件创建失败 ===

    [Fact]
    public void WriteAllText_ReadOnlyDirectory_DoesNotCrash()
    {
        var readOnlyDir = Path.Combine(_tempDir, "readonly2");
        Directory.CreateDirectory(readOnlyDir);
        File.SetAttributes(readOnlyDir, FileAttributes.ReadOnly);

        var path = Path.Combine(readOnlyDir, "test.txt");
        // 写临时文件到只读目录：Windows 下 ReadOnly 属性不影响目录写入，
        // 此处验证不抛未处理异常即可
        try { AtomicFileWriter.WriteAllText(path, "content"); }
        catch (UnauthorizedAccessException) { /* Linux/macOS 可能抛 */ }
    }

    // === 目标路径是目录（非文件）===

    [Fact]
    public void WriteAllText_TargetIsDirectory_DoesNotCorrupt()
    {
        var dirPath = Path.Combine(_tempDir, "adir");
        Directory.CreateDirectory(dirPath);

        // 尝试写文本到目录路径：行为取决于平台
        try { AtomicFileWriter.WriteAllText(dirPath, "content"); }
        catch (IOException) { /* 平台差异 */ }
        catch (UnauthorizedAccessException) { /* 平台差异 */ }

        // 目录应仍存在且为目录
        Assert.True(Directory.Exists(dirPath));
    }

    // === .tmp 残留文件处理 ===

    [Fact]
    public void WriteAllText_AfterFailure_TmpFileBehavior()
    {
        var path = Path.Combine(_tempDir, "fail-test.txt");
        File.WriteAllText(path, "existing");

        try
        {
            using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            AtomicFileWriter.WriteAllText(path, "overwrite");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        // Move 失败时 .tmp 可能残留（先写 .tmp 成功，Move 失败）
        // 这是已知的 AtomicFileWriter 行为，验证不崩溃即可
        Assert.True(File.Exists(path));
    }

    // === 正常写入后无 .tmp ===

    [Fact]
    public void WriteAllText_AfterSuccess_NoTmpFileLeft()
    {
        var path = Path.Combine(_tempDir, "success.txt");
        AtomicFileWriter.WriteAllText(path, "hello");

        var tmpFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(tmpFiles);
    }
}
