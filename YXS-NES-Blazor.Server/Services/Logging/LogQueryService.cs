using Microsoft.Data.Sqlite;

namespace YXS_NES_Blazor.Server.Services.Logging;

/// <summary>
/// 日志查询过滤器。
/// 所有条件为 AND 级联，空字段不参与过滤。
/// </summary>
public sealed class LogQueryFilter
{
    /// <summary>按日志级别过滤（Debug/Info/Warning/Error），null 或空字符串时不参与过滤</summary>
    public string? Level { get; init; }

    /// <summary>按日志分类过滤（System/Single/Multiplayer/Other），null 或空字符串时不参与过滤</summary>
    public string? LogCategory { get; init; }

    /// <summary>起始时间（含），ISO 8601 字符串比较，null 时不参与过滤</summary>
    public DateTime? StartTime { get; init; }

    /// <summary>结束时间（含），ISO 8601 字符串比较，null 时不参与过滤</summary>
    public DateTime? EndTime { get; init; }

    /// <summary>按 InstanceTag 精确过滤（如 "Single 0001"），null 或空字符串时不参与过滤</summary>
    public string? InstanceTag { get; init; }

    /// <summary>按 Message LIKE 关键词过滤，null 或空字符串时不参与过滤</summary>
    public string? Keyword { get; init; }

    /// <summary>页码，从 1 开始，默认 1</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数，默认 50，最大 50</summary>
    public int PageSize { get; init; } = 50;
}

/// <summary>
/// 单条日志条目 DTO。
/// </summary>
public sealed class LogEntry
{
    /// <summary>主键 ID</summary>
    public long Id { get; init; }

    /// <summary>时间戳（ISO 8601）</summary>
    public string Timestamp { get; init; } = string.Empty;

    /// <summary>日志级别</summary>
    public string Level { get; init; } = string.Empty;

    /// <summary>日志分类</summary>
    public string LogCategory { get; init; } = string.Empty;

    /// <summary>实例标签（如 "Single 0001"、"Room 000001"）</summary>
    public string? InstanceTag { get; init; }

    /// <summary>来源上下文（类名）</summary>
    public string? SourceContext { get; init; }

    /// <summary>线程 ID</summary>
    public int? ThreadId { get; init; }

    /// <summary>日志消息</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>异常信息</summary>
    public string? Exception { get; init; }

    /// <summary>扩展属性 JSON</summary>
    public string Properties { get; init; } = "{}";
}

/// <summary>
/// 日志查询结果。
/// </summary>
public sealed class LogQueryResult
{
    /// <summary>当前页日志条目列表</summary>
    public List<LogEntry> Items { get; init; } = new();

    /// <summary>满足过滤条件的总条数（不分页）</summary>
    public int TotalCount { get; init; }
}

/// <summary>
/// 只读日志查询服务。
/// 使用独立的 SQLite 连接（WAL 模式）读取 <c>data/logs/logs.db</c>，
/// 不阻塞 <see cref="Logging.SqliteLogSink"/> 的写入操作。
/// </summary>
public sealed class LogQueryService : IDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly string _dbPath;
    private bool _disposed;

    public LogQueryService(string contentRootPath)
    {
        // 默认路径与 SqliteLogSink 一致
        _dbPath = Path.Combine(contentRootPath, "data", "logs", "logs.db");

        try
        {
            if (!File.Exists(_dbPath))
            {
                // 无日志文件时保持 _connection = null，所有查询空降级
                return;
            }

            var connStr = $"Data Source={_dbPath}";
            _connection = new SqliteConnection(connStr);
            _connection.Open();

            // 启用 WAL 模式——只读查询不阻塞写入
            using var walCmd = _connection.CreateCommand();
            walCmd.CommandText = "PRAGMA journal_mode=WAL;";
            walCmd.ExecuteNonQuery();

            // 查询模式：只使用快照隔离级别，避免与写入事务冲突
            using var mmapCmd = _connection.CreateCommand();
            mmapCmd.CommandText = "PRAGMA mmap_size=268435456;"; // 256 MB
            mmapCmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LogQueryService] 初始化只读连接失败（查询降级）: {ex.Message}");
            _connection?.Dispose();
            _connection = null;
        }
    }

    /// <summary>
    /// 查询日志条目。
    /// WHERE 级联过滤 + ORDER BY Timestamp DESC + LIMIT/OFFSET 分页。
    /// 同时返回满足条件的总条数 <see cref="LogQueryResult.TotalCount"/>。
    /// </summary>
    public LogQueryResult QueryLogs(LogQueryFilter filter)
    {
        if (_connection is null)
            return new LogQueryResult();

        // 限制分页参数
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 50);

        try
        {
            // 构建 WHERE 子句与参数
            var whereClauses = new List<string>();
            var parameters = new List<SqliteParameter>();
            int paramIndex = 0;

            AppendWhereIf(whereClauses, parameters, ref paramIndex, "Level", filter.Level, isEquality: true);
            AppendWhereIf(whereClauses, parameters, ref paramIndex, "LogCategory", filter.LogCategory, isEquality: true);
            AppendWhereIf(whereClauses, parameters, ref paramIndex, "InstanceTag", filter.InstanceTag, isEquality: true);

            if (filter.StartTime.HasValue)
            {
                whereClauses.Add($"Timestamp >= @p{paramIndex}");
                parameters.Add(new SqliteParameter($"@p{paramIndex}", filter.StartTime.Value.ToUniversalTime().ToString("O")));
                paramIndex++;
            }

            if (filter.EndTime.HasValue)
            {
                whereClauses.Add($"Timestamp <= @p{paramIndex}");
                parameters.Add(new SqliteParameter($"@p{paramIndex}", filter.EndTime.Value.ToUniversalTime().ToString("O")));
                paramIndex++;
            }

            if (!string.IsNullOrWhiteSpace(filter.Keyword))
            {
                whereClauses.Add($"Message LIKE @p{paramIndex} ESCAPE '\\'");
                parameters.Add(new SqliteParameter($"@p{paramIndex}", $"%{EscapeLikePattern(filter.Keyword)}%"));
                paramIndex++;
            }

            var whereSql = whereClauses.Count > 0
                ? "WHERE " + string.Join(" AND ", whereClauses)
                : string.Empty;

            // 查询总条数
            int totalCount;
            {
                using var countCmd = _connection.CreateCommand();
                countCmd.CommandText = $"SELECT COUNT(*) FROM Logs {whereSql}";
                countCmd.Parameters.AddRange(parameters.ToArray());
                totalCount = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            // 查询当前页数据
            var items = new List<LogEntry>();
            var offset = (page - 1) * pageSize;

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $@"
                SELECT Id, Timestamp, Level, LogCategory, InstanceTag,
                       SourceContext, ThreadId, Message, Exception, Properties
                FROM Logs
                {whereSql}
                ORDER BY Timestamp DESC, Id DESC
                LIMIT @limit OFFSET @offset";

            cmd.Parameters.AddRange(parameters.ToArray());
            cmd.Parameters.Add(new SqliteParameter("@limit", pageSize));
            cmd.Parameters.Add(new SqliteParameter("@offset", offset));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(new LogEntry
                {
                    Id = reader.GetInt64(0),
                    Timestamp = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    Level = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    LogCategory = reader.IsDBNull(3) ? "System" : reader.GetString(3),
                    InstanceTag = reader.IsDBNull(4) ? null : reader.GetString(4),
                    SourceContext = reader.IsDBNull(5) ? null : reader.GetString(5),
                    ThreadId = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    Message = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    Exception = reader.IsDBNull(8) ? null : reader.GetString(8),
                    Properties = reader.IsDBNull(9) ? "{}" : reader.GetString(9),
                });
            }

            return new LogQueryResult
            {
                Items = items,
                TotalCount = totalCount
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LogQueryService] 查询异常: {ex.Message}");
            return new LogQueryResult();
        }
    }

    /// <summary>
    /// 附加等值或 LIKE 过滤条件到 WHERE 子句。
    /// 仅在值非空时附加，并使用参数化查询防止 SQL 注入。
    /// </summary>
    private static void AppendWhereIf(
        List<string> whereClauses,
        List<SqliteParameter> parameters,
        ref int paramIndex,
        string columnName,
        string? value,
        bool isEquality)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var paramName = $"@p{paramIndex}";
        if (isEquality)
        {
            whereClauses.Add($"{columnName} = {paramName}");
        }
        else
        {
            whereClauses.Add($"{columnName} LIKE {paramName}");
        }

        parameters.Add(new SqliteParameter(paramName, value));
        paramIndex++;
    }

    /// <summary>
    /// 转义 LIKE 模式中的通配符（% 和 _），防止用户输入被解释为通配符。
    /// </summary>
    private static string EscapeLikePattern(string input)
    {
        return input
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
    }

    /// <summary>获取数据库中所有非空的 InstanceTag 值（供 UI 下拉框）</summary>
    public List<string> GetDistinctInstanceTags()
    {
        var tags = new List<string>();
        if (_connection == null) return tags;

        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT InstanceTag FROM Logs WHERE InstanceTag IS NOT NULL AND InstanceTag != '' ORDER BY InstanceTag";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                tags.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LogQueryService] GetDistinctInstanceTags 失败: {ex.Message}");
        }
        return tags;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection?.Close();
        _connection?.Dispose();
    }
}
