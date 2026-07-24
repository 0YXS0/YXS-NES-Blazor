using System.Collections.Concurrent;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 原子文件写入工具。使用"写临时文件 + 原子重命名"模式，
/// 防止写入中途崩溃导致文件损坏。
/// 通过 per-file 信号量序列化对同一目标文件的并发写入。
/// </summary>
public static class AtomicFileWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    /// <summary>原子写入文本文件：先写唯一 .tmp，再重命名</summary>
    public static void WriteAllText(string path, string content)
    {
        var sem = _locks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        sem.Wait();
        try
        {
            var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, path, overwrite: true);
        }
        finally { sem.Release(); }
    }

    /// <summary>原子写入二进制文件</summary>
    public static void WriteAllBytes(string path, byte[] data)
    {
        var sem = _locks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        sem.Wait();
        try
        {
            var tempPath = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllBytes(tempPath, data);
            File.Move(tempPath, path, overwrite: true);
        }
        finally { sem.Release(); }
    }
}
