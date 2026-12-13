using Microsoft.Data.Sqlite;

namespace YXS_NES_Blazor.Server.Logging.Audit;

/// <summary>审计事件查询过滤器，条件 AND 级联，空值不参与过滤。</summary>
public sealed class AuditQueryFilter
{
    /// <summary>事件类型精确匹配，如 room.created</summary>
    public string? EventType { get; init; }

    /// <summary>分类精确匹配：user/room/game/save/rom/admin/security/system</summary>
    public string? Category { get; init; }

    /// <summary>操作者（用户名或用户 ID 模糊匹配）</summary>
    public string? Actor { get; init; }

    /// <summary>房间（房间名或房间号模糊匹配）</summary>
    public string? Room { get; init; }

    /// <summary>ROM（游戏名或 ROM ID 模糊匹配）</summary>
    public string? Rom { get; init; }

    /// <summary>结果：success/failure/denied</summary>
    public string? Outcome { get; init; }

    public DateTime? StartTime { get; init; }
    public DateTime? EndTime { get; init; }

    /// <summary>关键词（原因/详情/事件类型/对象名）</summary>
    public string? Keyword { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

public sealed class AuditQueryResult
{
    public List<AuditEvent> Items { get; init; } = new();
    public int TotalCount { get; init; }
}

/// <summary>
/// 审计事件只读查询服务。独立只读连接读取与日志同库的 AuditEvents 表。
/// </summary>
public sealed class AuditQueryService : IDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly bool _hasTable;
    private bool _disposed;

    public AuditQueryService(string contentRootPath)
    {
        var dbPath = Path.Combine(contentRootPath, "data", "logs", "logs.db");
        try
        {
            if (!File.Exists(dbPath)) return;

            _connection = new SqliteConnection($"Data Source={dbPath}");
            _connection.Open();

            using var queryOnly = _connection.CreateCommand();
            queryOnly.CommandText = "PRAGMA query_only=ON;";
            queryOnly.ExecuteNonQuery();

            using var check = _connection.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='AuditEvents'";
            _hasTable = Convert.ToInt32(check.ExecuteScalar()) > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuditQueryService] 初始化失败（降级为空结果）: {ex.Message}");
            _connection?.Dispose();
            _connection = null;
            _hasTable = false;
        }
    }

    public AuditQueryResult Query(AuditQueryFilter filter)
    {
        if (_connection is null || !_hasTable)
            return new AuditQueryResult();

        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        try
        {
            var where = new List<string>();
            var parameters = new List<SqliteParameter>();
            var index = 0;

            void Add(string column, string? value, bool like = false)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var p = $"@p{index++}";
                where.Add(like ? $"{column} LIKE {p} ESCAPE '\\'" : $"{column} = {p}");
                parameters.Add(new SqliteParameter(p, like ? $"%{EscapeLike(value)}%" : value));
            }

            Add("EventType", filter.EventType);
            Add("Category", filter.Category);
            Add("Outcome", filter.Outcome);

            if (!string.IsNullOrWhiteSpace(filter.Actor))
            {
                var p = $"@p{index++}";
                where.Add($"(ActorUserName LIKE {p} ESCAPE '\\' OR ActorUserId LIKE {p} ESCAPE '\\')");
                parameters.Add(new SqliteParameter(p, $"%{EscapeLike(filter.Actor)}%"));
            }

            if (!string.IsNullOrWhiteSpace(filter.Room))
            {
                var p = $"@p{index++}";
                where.Add($"(RoomName LIKE {p} ESCAPE '\\' OR RoomId LIKE {p} ESCAPE '\\')");
                parameters.Add(new SqliteParameter(p, $"%{EscapeLike(filter.Room)}%"));
            }

            if (!string.IsNullOrWhiteSpace(filter.Rom))
            {
                var p = $"@p{index++}";
                where.Add($"(RomName LIKE {p} ESCAPE '\\' OR RomId LIKE {p} ESCAPE '\\')");
                parameters.Add(new SqliteParameter(p, $"%{EscapeLike(filter.Rom)}%"));
            }

            if (!string.IsNullOrWhiteSpace(filter.Keyword))
            {
                var p = $"@p{index++}";
                where.Add($"(Reason LIKE {p} ESCAPE '\\' OR Detail LIKE {p} ESCAPE '\\' " +
                          $"OR EventType LIKE {p} ESCAPE '\\' OR TargetName LIKE {p} ESCAPE '\\')");
                parameters.Add(new SqliteParameter(p, $"%{EscapeLike(filter.Keyword)}%"));
            }

            if (filter.StartTime.HasValue)
            {
                where.Add($"Timestamp >= @p{index}");
                parameters.Add(new SqliteParameter($"@p{index++}", filter.StartTime.Value.ToUniversalTime().ToString("O")));
            }

            if (filter.EndTime.HasValue)
            {
                where.Add($"Timestamp <= @p{index}");
                parameters.Add(new SqliteParameter($"@p{index++}", filter.EndTime.Value.ToUniversalTime().ToString("O")));
            }

            var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;

            int total;
            using (var countCmd = _connection.CreateCommand())
            {
                countCmd.CommandText = $"SELECT COUNT(*) FROM AuditEvents {whereSql}";
                countCmd.Parameters.AddRange(parameters.ToArray());
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            var items = new List<AuditEvent>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT Id, Timestamp, EventType, Category, Outcome, Reason,
                       ActorUserId, ActorUserName, ActorRole, ConnectionId,
                       TargetType, TargetId, TargetName, RoomId, RoomName,
                       ParticipantId, SlotIndex, RomId, RomName, TraceId, Detail
                FROM AuditEvents
                {whereSql}
                ORDER BY Timestamp DESC, Id DESC
                LIMIT @limit OFFSET @offset
                """;
            cmd.Parameters.AddRange(parameters.ToArray());
            cmd.Parameters.Add(new SqliteParameter("@limit", pageSize));
            cmd.Parameters.Add(new SqliteParameter("@offset", (page - 1) * pageSize));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(new AuditEvent
                {
                    Id = reader.GetInt64(0),
                    Timestamp = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    EventType = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    Category = reader.IsDBNull(3) ? AuditCategory.System : reader.GetString(3),
                    Outcome = reader.IsDBNull(4) ? AuditOutcome.Success : reader.GetString(4),
                    Reason = reader.IsDBNull(5) ? null : reader.GetString(5),
                    ActorUserId = reader.IsDBNull(6) ? null : reader.GetString(6),
                    ActorUserName = reader.IsDBNull(7) ? null : reader.GetString(7),
                    ActorRole = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ConnectionId = reader.IsDBNull(9) ? null : reader.GetString(9),
                    TargetType = reader.IsDBNull(10) ? null : reader.GetString(10),
                    TargetId = reader.IsDBNull(11) ? null : reader.GetString(11),
                    TargetName = reader.IsDBNull(12) ? null : reader.GetString(12),
                    RoomId = reader.IsDBNull(13) ? null : reader.GetString(13),
                    RoomName = reader.IsDBNull(14) ? null : reader.GetString(14),
                    ParticipantId = reader.IsDBNull(15) ? null : reader.GetString(15),
                    SlotIndex = reader.IsDBNull(16) ? null : reader.GetInt32(16),
                    RomId = reader.IsDBNull(17) ? null : reader.GetString(17),
                    RomName = reader.IsDBNull(18) ? null : reader.GetString(18),
                    TraceId = reader.IsDBNull(19) ? null : reader.GetString(19),
                    Detail = reader.IsDBNull(20) ? null : reader.GetString(20)
                });
            }

            return new AuditQueryResult { Items = items, TotalCount = total };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuditQueryService] 查询失败: {ex.Message}");
            return new AuditQueryResult();
        }
    }

    public List<string> GetDistinctEventTypes()
    {
        var values = new List<string>();
        if (_connection is null || !_hasTable) return values;
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT EventType FROM AuditEvents WHERE EventType != '' ORDER BY EventType";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) values.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuditQueryService] Distinct EventType 失败: {ex.Message}");
        }
        return values;
    }

    public List<string> GetDistinctCategories()
    {
        var values = new List<string>();
        if (_connection is null || !_hasTable) return values;
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT Category FROM AuditEvents WHERE Category != '' ORDER BY Category";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) values.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuditQueryService] Distinct Category 失败: {ex.Message}");
        }
        return values;
    }

    public List<string> GetDistinctActors()
    {
        var values = new List<string>();
        if (_connection is null || !_hasTable) return values;
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT ActorUserName FROM AuditEvents WHERE ActorUserName IS NOT NULL AND ActorUserName != '' ORDER BY ActorUserName";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) values.Add(reader.GetString(0));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AuditQueryService] Distinct Actor 失败: {ex.Message}");
        }
        return values;
    }

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection?.Close();
        _connection?.Dispose();
    }
}
