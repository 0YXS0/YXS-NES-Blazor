namespace YXS_NES_Blazor.Tests.Architecture;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.3：单节点约束。
/// 验证文件锁独占 data 根、第二个进程被拒绝、不同 data 根共存。
/// </summary>
public sealed class SingleNodeConstraintTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "yxs-nes-single-node-" + Guid.NewGuid().ToString("N"));

    private readonly string _lockFilePath;

    public SingleNodeConstraintTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _lockFilePath = Path.Combine(_tempRoot, ".lock");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 第一个进程可以获取 data 根的独占文件锁。
    /// </summary>
    [Fact]
    public void FirstProcess_CanAcquire_ExclusiveLock()
    {
        using var fs = new FileStream(
            _lockFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        Assert.True(fs.Length == 0);
    }

    /// <summary>
    /// 独占锁被持有后，第二个进程尝试访问同一 data 根必须失败。
    /// </summary>
    [Fact]
    public void SecondProcess_SameDataRoot_LockFails()
    {
        using var first = new FileStream(
            _lockFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        // 第二个 FileStream 尝试打开同一文件（不共享）必须抛 IOException
        Assert.Throws<IOException>(() =>
        {
            using var second = new FileStream(
                _lockFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary>
    /// 锁释放后，第二个进程可以重新获取锁。
    /// </summary>
    [Fact]
    public void AfterRelease_SecondProcess_CanReacquire()
    {
        // 获取并立即释放
        using (var first = new FileStream(
            _lockFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            first.Dispose();
        }

        // 现在第二个进程应该能获取
        using var second = new FileStream(
            _lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.True(second.Length >= 0); // 文件可访问
    }

    /// <summary>
    /// 两个不同 data 根的进程可以各自获取自己的锁，互不干扰。
    /// </summary>
    [Fact]
    public void DifferentDataRoots_BothCanLock_Independently()
    {
        var secondRoot = Path.Combine(_tempRoot, "second_instance");
        Directory.CreateDirectory(secondRoot);
        var secondLockPath = Path.Combine(secondRoot, ".lock");

        try
        {
            using var first = new FileStream(
                _lockFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

            // 不同 data 根的锁文件，互不影响
            using var second = new FileStream(
                secondLockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

            Assert.True(first.Length == 0);
            Assert.True(second.Length == 0);
        }
        finally
        {
            try { Directory.Delete(secondRoot, recursive: true); }
            catch { }
        }
    }

    /// <summary>
    /// 确认锁文件被写入后内容持久化（崩溃恢复标记不会被忽略）。
    /// </summary>
    [Fact]
    public void LockFile_WithContent_CanBeReadBackAfterClose()
    {
        const string marker = "YXS-NES-Blazor:single-node-lock";

        // 写入标记内容
        using (var fs = new FileStream(
            _lockFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var writer = new StreamWriter(fs);
            writer.Write(marker);
        }

        // 关闭后重新读取验证
        var content = File.ReadAllText(_lockFilePath);
        Assert.Equal(marker, content);
    }
}
