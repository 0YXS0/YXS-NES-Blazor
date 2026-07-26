// Large file: ~280 lines
using Serilog.Core;
using Serilog.Events;
using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// Serilog sink that writes log events to a local SQLite database.
/// Uses WAL mode for concurrent performance, batch inserts within transactions,
/// and a timer-based flush mechanism to minimize write contention.
/// </summary>
/// <remarks>
/// <para><b>批量写入机制：</b>
/// <see cref="ConcurrentQueue{T}"/> 缓冲事件；<see cref="Timer"/> 每 100 ms 或队列达到 100 条时
/// 触发批量插入。批量插入走事务（BEGIN → 参数化 INSERT → COMMIT）。
/// <see cref="SemaphoreSlim"/> 保护刷盘操作避免并发。</para>
///
/// <para><b>错误处理：</b>
/// 所有 SQLite 操作包裹 try-catch，异常仅写入 <see cref="Debug.WriteLine"/>，
/// 不会向 Serilog 管道传播。刷盘失败时已出队事件丢弃，保证应用不崩溃。</para>
/// </remarks>
public class SqliteLogSink : ILogEventSink, IDisposable
{
    private readonly ConcurrentQueue<LogEvent> _queue = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly SqliteConnection? _connection;
    private readonly Timer? _timer;
    private volatile bool _disposed;

    private const int BatchSize = 100;
    private const int MaxQueueSize = 10000;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

    private int _droppedCount;
    private int _queueCount;

    /// <summary>
    /// 初始化 SQLite 日志写入器。
    /// 首次连接自动启用 WAL 模式并创建 Logs 表（如不存在）。
    /// 初始化失败时静默降级（<see cref="Emit"/> 成为空操作）。
    /// </summary>
    /// <param name="dbPath">SQLite 数据库文件路径</param>
    public SqliteLogSink(string dbPath)
    {
        SqliteConnection? conn = null;
        try
        {
            // 标准化路径并确保日志目录存在
            var fullPath = Path.GetFullPath(dbPath);
            var logsDir = Path.GetDirectoryName(fullPath);
            if (logsDir is not null) Directory.CreateDirectory(logsDir);

            // 清理上次初始化失败残留的 0 字节文件
            if (File.Exists(fullPath) && new FileInfo(fullPath).Length == 0)
            {
                try { File.Delete(fullPath); }
                catch { /* 删除失败则让 Open 报错 */ }
            }

            var connStr = $"Data Source={fullPath}";
            conn = new SqliteConnection(connStr);
            conn.Open();

            // 启用 WAL 模式——允许并发读，写入序列化由 SQLite 自动保证
            using (var walCmd = conn.CreateCommand())
            {
                walCmd.CommandText = "PRAGMA journal_mode=WAL;";
                walCmd.ExecuteNonQuery();
            }

            // FIX-4: 启用增量真空——允许后续 incremental_vacuum 回收空间
            using (var vacCmd = conn.CreateCommand())
            {
                vacCmd.CommandText = "PRAGMA auto_vacuum=INCREMENTAL;";
                vacCmd.ExecuteNonQuery();
            }

            // 创建表与索引（幂等）
            using (var schemaCmd = conn.CreateCommand())
            {
                schemaCmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS Logs (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Timestamp TEXT NOT NULL,
                        Level TEXT NOT NULL,
                        LogCategory TEXT NOT NULL DEFAULT 'System',
                        InstanceTag TEXT,
                        SourceContext TEXT,
                        ThreadId INTEGER,
                        Message TEXT NOT NULL,
                        Exception TEXT,
                        Properties TEXT
                    );
                    CREATE INDEX IF NOT EXISTS IX_Logs_Timestamp ON Logs(Timestamp);
                    CREATE INDEX IF NOT EXISTS IX_Logs_LogCategory ON Logs(LogCategory);
                    CREATE INDEX IF NOT EXISTS IX_Logs_InstanceTag ON Logs(InstanceTag);
                    CREATE INDEX IF NOT EXISTS IX_Logs_Level_Timestamp ON Logs(Level, Timestamp);";
                schemaCmd.ExecuteNonQuery();
            }

            _connection = conn;
            conn = null; // 所有权转移，防止 finally 释放

            // 启动定时刷盘
            _timer = new Timer(_ => FlushBatch(), null, FlushInterval, FlushInterval);
        }
        catch (Exception ex)
        {
            // 写入降级错误日志文件，确保初始化失败可见
            try
            {
                var fullPath = Path.GetFullPath(dbPath);
                var errorLogDir = Path.GetDirectoryName(fullPath);
                if (errorLogDir is not null)
                {
                    Directory.CreateDirectory(errorLogDir);
                    File.WriteAllText(
                        Path.Combine(errorLogDir, "sink-error.log"),
                        $"[{DateTime.Now:O}] SqliteLogSink 初始化失败: {ex}");
                }
            }
            catch { /* 写降级日志失败也无法挽救 */ }

            Debug.WriteLine($"[SqliteLogSink] 初始化失败（静默降级）: {ex}");
            conn?.Dispose();
            // _connection 保持 null → Emit 为空操作
        }
    }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        if (_disposed || _connection is null) return;

        // 有界队列保护：队列满时静默丢弃，不阻塞调用者（帧循环线程）
        if (Interlocked.Increment(ref _queueCount) > MaxQueueSize)
        {
            Interlocked.Decrement(ref _queueCount);
            Interlocked.Increment(ref _droppedCount);
            return;
        }

        _queue.Enqueue(logEvent);

        // 队列达到批大小上限时尝试立即刷盘
        if (_queue.Count >= BatchSize)
        {
            FlushBatch();
        }
    }

    /// <summary>
    /// 批量刷盘：出队最多 <see cref="BatchSize"/> 条事件并写入数据库。
    /// 使用 <see cref="SemaphoreSlim.Wait(0)"/> 防止并发刷盘。
    /// </summary>
    private void FlushBatch()
    {
        // 非阻塞尝试——正在刷盘时新事件继续排队
        if (!_flushLock.Wait(0)) return;

        try
        {
            var events = new List<LogEvent>(BatchSize);
            while (_queue.TryDequeue(out var logEvent) && events.Count < BatchSize)
            {
                events.Add(logEvent);
                Interlocked.Decrement(ref _queueCount);
            }

            if (events.Count == 0) return;

            InsertBatch(events);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SqliteLogSink] 刷盘失败（事件已丢弃）: {ex.Message}");
        }
        finally
        {
            _flushLock.Release();
        }
    }

    /// <summary>
    /// 执行参数化批量 INSERT。
    /// 所有操作在单事务内完成，失败时整个批次回滚。
    /// </summary>
    private void InsertBatch(List<LogEvent> events)
    {
        Debug.Assert(_connection is not null, "InsertBatch called when _connection is null");

        var sb = new StringBuilder();
        sb.Append("INSERT INTO Logs (Timestamp, Level, LogCategory, InstanceTag, SourceContext, ThreadId, Message, Exception, Properties) VALUES ");

        var parameters = new List<SqliteParameter>();

        for (int i = 0; i < events.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"(@ts{i},@lv{i},@lc{i},@it{i},@sc{i},@tid{i},@msg{i},@ex{i},@prop{i})");

            var evt = events[i];

            // 提取已知属性到独立列
            var logCategory = ExtractString(evt, "LogCategory") ?? "System";
            var instanceTag = ExtractString(evt, "InstanceTag");
            var sourceContext = ExtractString(evt, "SourceContext");
            var threadId = ExtractInt(evt, "ThreadId");

            // 其余属性序列化为 JSON
            var propertiesJson = SerializeRemainingProperties(evt);

            parameters.Add(new SqliteParameter($"@ts{i}", evt.Timestamp.UtcDateTime.ToString("O")));
            parameters.Add(new SqliteParameter($"@lv{i}", evt.Level.ToString()));
            parameters.Add(new SqliteParameter($"@lc{i}", logCategory));
            parameters.Add(new SqliteParameter($"@it{i}", (object?)instanceTag ?? DBNull.Value));
            parameters.Add(new SqliteParameter($"@sc{i}", (object?)sourceContext ?? DBNull.Value));
            parameters.Add(new SqliteParameter($"@tid{i}", (object?)threadId ?? DBNull.Value));
            parameters.Add(new SqliteParameter($"@msg{i}", evt.RenderMessage()));
            parameters.Add(new SqliteParameter($"@ex{i}", (object?)(evt.Exception?.ToString()) ?? DBNull.Value));
            parameters.Add(new SqliteParameter($"@prop{i}", propertiesJson));
        }

        var conn = _connection!;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sb.ToString();
        cmd.Parameters.AddRange(parameters.ToArray());

        using var tx = conn.BeginTransaction();
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// 从日志事件属性中提取字符串值。
    /// </summary>
    private static string? ExtractString(LogEvent evt, string key)
    {
        if (evt.Properties.TryGetValue(key, out var prop) &&
            prop is ScalarValue sv && sv.Value is string s)
        {
            return s;
        }
        return null;
    }

    /// <summary>
    /// 从日志事件属性中提取整数值。
    /// </summary>
    private static int? ExtractInt(LogEvent evt, string key)
    {
        if (evt.Properties.TryGetValue(key, out var prop) && prop is ScalarValue sv)
        {
            if (sv.Value is int i) return i;
            if (sv.Value is long l) return (int)l;
        }
        return null;
    }

    /// <summary>
    /// 将日志事件中除独立列外的属性序列化为 JSON 字符串。
    /// </summary>
    private static string SerializeRemainingProperties(LogEvent evt)
    {
        // 使用 List<(string, string?)> 避免 Dictionary 分配开销
        var remaining = new Dictionary<string, string?>();
        foreach (var kv in evt.Properties)
        {
            if (kv.Key is "LogCategory" or "InstanceTag" or "SourceContext" or "ThreadId")
                continue;
            remaining[kv.Key] = kv.Value?.ToString();
        }

        if (remaining.Count == 0) return "{}";

        try
        {
            return JsonSerializer.Serialize(remaining);
        }
        catch
        {
            return "{}";
        }
    }

    /// <summary>
    /// 释放资源：刷空剩余队列、关闭数据库连接、停止定时器。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 停止定时器（不再产生新的 FlushBatch 调用）
        _timer?.Dispose();

        // FIX-7: 等待正在执行的 FlushBatch 完成，再在锁定区内刷空剩余事件
        _flushLock.Wait();
        try
        {
            if (_connection is not null)
            {
                var remaining = new List<LogEvent>();
                while (_queue.TryDequeue(out var logEvent))
                {
                    remaining.Add(logEvent);
                    Interlocked.Decrement(ref _queueCount);
                }

                if (remaining.Count > 0)
                {
                    try { InsertBatch(remaining); }
                    catch (Exception ex) { Debug.WriteLine($"[SqliteLogSink] 最终刷盘失败: {ex.Message}"); }
                }

                try { _connection.Close(); } catch { }
                try { _connection.Dispose(); } catch { }
            }
        }
        finally
        {
            _flushLock.Release();
        }

        _flushLock.Dispose();
    }
}
