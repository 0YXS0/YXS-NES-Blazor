using Microsoft.Data.Sqlite;
using YXS_NES_Blazor.Server.Services.Logging;

namespace YXS_NES_Blazor.Tests.Services.Logging;

/// <summary>
/// 对应《测试与验收策略》v3.0：LogQueryService 查询/过滤/分页/降级测试。
/// 使用临时目录 + CWD 切换实现完全隔离。
/// </summary>
public sealed class LogQueryServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _originalCwd;

    public LogQueryServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-logquery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _originalCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_tempRoot);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 创建 Logs 表并执行 seed 操作。
    /// LogQueryService 构造时会从 <c>data/logs/logs.db</c>（相对于当前 CWD）打开连接。
    /// </summary>
    private static void CreateAndSeed(Action<SqliteConnection> seedAction)
    {
        var dbDir = Path.Combine(Directory.GetCurrentDirectory(), "data", "logs");
        Directory.CreateDirectory(dbDir);
        var dbPath = Path.Combine(dbDir, "logs.db");

        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();

        using var createCmd = conn.CreateCommand();
        createCmd.CommandText = @"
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
            );";
        createCmd.ExecuteNonQuery();

        seedAction(conn);
    }

    // ================================================================
    // Test 1: 空数据库返回空结果
    // ================================================================

    [Fact]
    public void EmptyDatabase_ReturnsEmptyResult()
    {
        CreateAndSeed(_ => { /* 不插入任何数据 */ });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter());

        Assert.NotNull(result);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalCount);
    }

    // ================================================================
    // Test 2: 无过滤条件返回全部条目
    // ================================================================

    [Fact]
    public void QueryAll_ReturnsAllEntries()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "first");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Warning", "Single", "second");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Error", "Multiplayer", "third");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter());

        Assert.Equal(3, result.Items.Count);
        Assert.Equal(3, result.TotalCount);
    }

    // ================================================================
    // Test 3: Level 等值过滤
    // ================================================================

    [Fact]
    public void FilterByLevel_ExactMatch()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "info msg");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Warning", "Single", "warn msg 1");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Warning", "Multiplayer", "warn msg 2");
            InsertLog(conn, "2026-07-04T00:00:00.0000000Z", "Error", "System", "error msg");
            InsertLog(conn, "2026-07-05T00:00:00.0000000Z", "Error", "Single", "error msg 2");
            InsertLog(conn, "2026-07-06T00:00:00.0000000Z", "Error", "Multiplayer", "error msg 3");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { Level = "Warning" });

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.TotalCount);
        Assert.All(result.Items, item => Assert.Equal("Warning", item.Level));
    }

    // ================================================================
    // Test 4: LogCategory 等值过滤
    // ================================================================

    [Fact]
    public void FilterByCategory_ExactMatch()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "sys msg");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "Single", "single msg 1");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Info", "Single", "single msg 2");
            InsertLog(conn, "2026-07-04T00:00:00.0000000Z", "Info", "Multiplayer", "mp msg");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { LogCategory = "Single" });

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.TotalCount);
        Assert.All(result.Items, item => Assert.Equal("Single", item.LogCategory));
    }

    // ================================================================
    // Test 5: 起始时间过滤（含边界）
    // ================================================================

    [Fact]
    public void FilterByStartTime_OnlyIncludesAfter()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "msg 1");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "System", "msg 2");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Info", "System", "msg 3");
        });

        var filter = new LogQueryFilter
        {
            StartTime = new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc)
        };

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(filter);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.TotalCount);
    }

    // ================================================================
    // Test 6: 结束时间过滤（含边界）
    // ================================================================

    [Fact]
    public void FilterByEndTime_OnlyIncludesBefore()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "msg 1");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "System", "msg 2");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Info", "System", "msg 3");
        });

        var filter = new LogQueryFilter
        {
            EndTime = new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc)
        };

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(filter);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.TotalCount);
    }

    // ================================================================
    // Test 7: 关键词基础包含匹配
    // ================================================================

    [Fact]
    public void FilterByKeyword_BasicContains()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "hello world");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "Single", "test message");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Info", "Multiplayer", "hello there");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { Keyword = "hello" });

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.TotalCount);
    }

    // ================================================================
    // Test 8: LIKE 通配符 % 在关键词中不生效
    // 搜索 "100%" 只匹配包含字面 "100%" 的消息，不匹配 "100 done"
    // 验证 EscapeLikePattern + ESCAPE '\' 子句共同作用
    // ================================================================

    [Fact]
    public void FilterByKeyword_Percent_NoWildcardInjection()
    {
        CreateAndSeed(conn =>
        {
            // 这条包含字面 "100%"
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "progress: 100% complete");
            // 这条包含 "100" 但无 %——无 ESCAPE 时会被 % 通配误匹配
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "System", "progress: 100 done");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { Keyword = "100%" });

        // 如果 ESCAPE 生效：只匹配字面 "100%"
        // 如果 ESCAPE 缺失：EscapeLikePattern 产生 \% 但 SQLite 视其为 \ + 通配符 → 0 匹配
        Assert.Equal(1, result.Items.Count);
        Assert.Equal(1, result.TotalCount);
        Assert.Contains("100%", result.Items[0].Message);

        // 验证另一条未被匹配
        Assert.DoesNotContain(result.Items, i => i.Message.Contains("100 done"));
    }

    // ================================================================
    // Test 9: LIKE 通配符 _ 在关键词中不生效
    // 搜索 "file_v1" 只匹配字面 "file_v1"，不匹配 "fileXv1"
    // ================================================================

    [Fact]
    public void FilterByKeyword_Underscore_NoWildcardInjection()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "file_v1_backup");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "System", "fileXv1_backup");
        });

        using var service = new LogQueryService(_tempRoot);
        // 关键词不含 _ 本身，但验证普通搜索不受干扰
        var result = service.QueryLogs(new LogQueryFilter { Keyword = "file" });

        Assert.Equal(2, result.Items.Count);

        // 关键词含 _：应只匹配字面 "file_v1" 而非 "fileXv1"
        var result2 = service.QueryLogs(new LogQueryFilter { Keyword = "file_v1" });

        Assert.Equal(1, result2.Items.Count);
        Assert.Equal(1, result2.TotalCount);
        Assert.Contains("file_v1_backup", result2.Items[0].Message);
    }

    // ================================================================
    // Test 10: 关键词中的反斜杠被正确转义
    // ================================================================

    [Fact]
    public void FilterByKeyword_BackslashInKeyword()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Info", "System", "path\\to\\file");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Info", "System", "plain message");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { Keyword = "path\\to" });

        // 反斜杠转义后应正确匹配字面值
        Assert.Equal(1, result.Items.Count);
        Assert.Equal(1, result.TotalCount);
        Assert.Contains("path\\to\\file", result.Items[0].Message);
    }

    // ================================================================
    // Test 11: 多条件组合过滤
    // ================================================================

    [Fact]
    public void FilterByCombinedLevelAndKeyword()
    {
        CreateAndSeed(conn =>
        {
            InsertLog(conn, "2026-07-01T00:00:00.0000000Z", "Error", "System", "system crash");
            InsertLog(conn, "2026-07-02T00:00:00.0000000Z", "Error", "Single", "single crash");
            InsertLog(conn, "2026-07-03T00:00:00.0000000Z", "Warning", "System", "system warning");
            InsertLog(conn, "2026-07-04T00:00:00.0000000Z", "Error", "Multiplayer", "mp crash");
            InsertLog(conn, "2026-07-05T00:00:00.0000000Z", "Info", "System", "system info");
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter
        {
            Level = "Error",
            Keyword = "crash"
        });

        // 应匹配 Error 级别且消息含 "crash" 的记录
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(3, result.TotalCount);
        Assert.All(result.Items, item =>
        {
            Assert.Equal("Error", item.Level);
            Assert.Contains("crash", item.Message);
        });
    }

    // ================================================================
    // Test 12: 默认分页（Page=1, PageSize=50）返回前 50 条
    // ================================================================

    [Fact]
    public void Pagination_DefaultLimit()
    {
        CreateAndSeed(conn =>
        {
            for (int i = 1; i <= 60; i++)
            {
                var ts = $"2026-07-{i:D2}T00:00:00.0000000Z";
                InsertLog(conn, ts, "Info", "System", $"message {i:D2}");
            }
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter());

        // 默认 PageSize=50，应返回 50 条
        Assert.Equal(50, result.Items.Count);
        Assert.Equal(60, result.TotalCount);
    }

    // ================================================================
    // Test 13: 翻页——第二页返回剩余条数
    // ================================================================

    [Fact]
    public void Pagination_SecondPage()
    {
        CreateAndSeed(conn =>
        {
            for (int i = 1; i <= 60; i++)
            {
                var ts = $"2026-07-{i:D2}T00:00:00.0000000Z";
                InsertLog(conn, ts, "Info", "System", $"message {i:D2}");
            }
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { Page = 2 });

        // 第二页应返回 10 条
        Assert.Equal(10, result.Items.Count);
        Assert.Equal(60, result.TotalCount);
    }

    // ================================================================
    // Test 14: PageSize 上限 50（传入 100 被截断）
    // ================================================================

    [Fact]
    public void Pagination_PageSizeClampedToMax()
    {
        CreateAndSeed(conn =>
        {
            for (int i = 1; i <= 100; i++)
            {
                var ts = $"2026-07-{i:D2}T00:00:00.0000000Z";
                InsertLog(conn, ts, "Info", "System", $"message {i:D2}");
            }
        });

        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter { PageSize = 100 });

        Assert.Equal(50, result.Items.Count);
        Assert.Equal(100, result.TotalCount);
    }

    // ================================================================
    // Test 15: 数据库文件不存在时静默降级
    // ================================================================

    [Fact]
    public void DatabaseNotExists_DegradesGracefully()
    {
        // 不创建任何数据库文件
        using var service = new LogQueryService(_tempRoot);
        var result = service.QueryLogs(new LogQueryFilter());

        Assert.NotNull(result);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalCount);
    }

    // ================================================================
    // 辅助方法
    // ================================================================

    /// <summary>
    /// 向 Logs 表插入一条日志记录。
    /// </summary>
    private static void InsertLog(
        SqliteConnection conn,
        string timestamp,
        string level,
        string category,
        string message)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO Logs (Timestamp, Level, LogCategory, Message)
            VALUES (@ts, @lv, @lc, @msg);";
        cmd.Parameters.Add(new SqliteParameter("@ts", timestamp));
        cmd.Parameters.Add(new SqliteParameter("@lv", level));
        cmd.Parameters.Add(new SqliteParameter("@lc", category));
        cmd.Parameters.Add(new SqliteParameter("@msg", message));
        cmd.ExecuteNonQuery();
    }
}
