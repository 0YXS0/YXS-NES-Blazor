using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应《测试与验收策略》v3.0 §11.2：原子文件写入工具。
/// 测试成功/覆盖/并发/.tmp 清理。
/// </summary>
public sealed class AtomicFileWriterTests : IDisposable
{
    private readonly string _tempDir;

    public AtomicFileWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yxs-nes-atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void WriteAllText_WritesContent()
    {
        var path = Path.Combine(_tempDir, "test.txt");
        AtomicFileWriter.WriteAllText(path, "hello world");

        Assert.Equal("hello world", File.ReadAllText(path));
        // 验证 .tmp 文件已被 Move 清理
        var tmpFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public void WriteAllText_OverwritesExistingFile()
    {
        var path = Path.Combine(_tempDir, "overwrite.txt");
        File.WriteAllText(path, "old content");
        AtomicFileWriter.WriteAllText(path, "new content");

        Assert.Equal("new content", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllBytes_WritesBinaryData()
    {
        var path = Path.Combine(_tempDir, "data.bin");
        var data = new byte[] { 0x01, 0x02, 0x03, 0xFF };
        AtomicFileWriter.WriteAllBytes(path, data);

        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void WriteAllText_NonExistentDirectory_Throws()
    {
        var path = Path.Combine(_tempDir, "missing", "test.txt");
        Assert.Throws<DirectoryNotFoundException>(() =>
            AtomicFileWriter.WriteAllText(path, "content"));
    }

    [Fact]
    public async Task ConcurrentWrites_ToSameFile_DoesNotCorrupt()
    {
        var path = Path.Combine(_tempDir, "concurrent.txt");
        var tasks = new List<Task>();

        for (int i = 0; i < 10; i++)
        {
            var content = $"writer-{i}";
            tasks.Add(Task.Run(() =>
            {
                try { AtomicFileWriter.WriteAllText(path, content); }
                catch (IOException) { /* Move 可能因并发冲突失败，预期行为 */ }
            }));
        }

        await Task.WhenAll(tasks);
        // 文件必须存在且包含有效内容（不应为空或损坏）
        Assert.True(File.Exists(path));
        var fileContent = File.ReadAllText(path);
        Assert.NotEmpty(fileContent);
        Assert.StartsWith("writer-", fileContent);
    }
}
