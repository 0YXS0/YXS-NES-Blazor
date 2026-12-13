using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace YXS_NES_Blazor.Server.Logging.Audit;

/// <summary>
/// 审计事件 SQLite 存储。与 <see cref="SqliteLogSink"/> 同库不同表，
/// 写入为同步小事务（业务事件频率低），失败只记录日志不影响调用方。
/// </summary>
public sealed class AuditLogStore : IAuditLogger, IDisposable
{
    private const int MaxShortText = 200;
    private const int MaxReasonLength = 500;
    private const int MaxDetailLength = 4000;

    private readonly object _gate = new();
    private readonly ILogger<AuditLogStore>? _logger;
    private readonly SqliteConnection? _connection;
    private bool _disposed;

    public AuditLogStore(string contentRootPath, ILogger<AuditLogStore>? logger = null)
    {
        _logger = logger;
        try
        {
            var dbDir = Path.Combine(contentRootPath, "data", "logs");
            Directory.CreateDirectory(dbDir);
            var dbPath = Path.Combine(dbDir, "logs.db");

            _connection = new SqliteConnection($"Data Source={dbPath}");
            _connection.Open();

            using var wal = _connection.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();

            using var schema = _connection.CreateCommand();
            schema.CommandText = """
                CREATE TABLE IF NOT EXISTS AuditEvents (
                    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp     TEXT NOT NULL,
                    EventType     TEXT NOT NULL,
                    Category      TEXT NOT NULL,
                    Outcome       TEXT NOT NULL,
                    Reason        TEXT,
                    ActorUserId   TEXT,
                    ActorUserName TEXT,
                    ActorRole     TEXT,
                    ConnectionId  TEXT,
                    TargetType    TEXT,
                    TargetId      TEXT,
                    TargetName    TEXT,
                    RoomId        TEXT,
                    RoomName      TEXT,
                    ParticipantId TEXT,
                    SlotIndex     INTEGER,
                    RomId         TEXT,
                    RomName       TEXT,
                    TraceId       TEXT,
                    Detail        TEXT
                );
                CREATE INDEX IF NOT EXISTS IX_Audit_Timestamp ON AuditEvents(Timestamp);
                CREATE INDEX IF NOT EXISTS IX_Audit_Actor ON AuditEvents(ActorUserId, Timestamp);
                CREATE INDEX IF NOT EXISTS IX_Audit_Room ON AuditEvents(RoomId, Timestamp);
                CREATE INDEX IF NOT EXISTS IX_Audit_EventType ON AuditEvents(EventType, Timestamp);
                CREATE INDEX IF NOT EXISTS IX_Audit_Target ON AuditEvents(TargetType, TargetId, Timestamp);
                """;
            schema.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "审计日志数据库初始化失败，审计写入将降级为 no-op");
            _connection?.Dispose();
            _connection = null;
        }
    }

    public void Write(AuditEvent auditEvent)
    {
        if (_disposed || _connection is null || string.IsNullOrWhiteSpace(auditEvent.EventType))
            return;

        try
        {
            lock (_gate)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO AuditEvents
                        (Timestamp, EventType, Category, Outcome, Reason,
                         ActorUserId, ActorUserName, ActorRole, ConnectionId,
                         TargetType, TargetId, TargetName,
                         RoomId, RoomName, ParticipantId, SlotIndex,
                         RomId, RomName, TraceId, Detail)
                    VALUES
                        (@ts, @et, @cat, @out, @reason,
                         @auid, @aun, @arole, @conn,
                         @ttype, @tid, @tname,
                         @roomId, @roomName, @pid, @slot,
                         @romId, @romName, @trace, @detail);
                    """;
                cmd.Parameters.AddWithValue("@ts",
                    string.IsNullOrWhiteSpace(auditEvent.Timestamp)
                        ? DateTime.UtcNow.ToString("O")
                        : auditEvent.Timestamp);
                cmd.Parameters.AddWithValue("@et", Clean(auditEvent.EventType, MaxShortText)!);
                cmd.Parameters.AddWithValue("@cat", Clean(auditEvent.Category, MaxShortText) ?? AuditCategory.System);
                cmd.Parameters.AddWithValue("@out", Clean(auditEvent.Outcome, MaxShortText) ?? AuditOutcome.Success);
                cmd.Parameters.AddWithValue("@reason", (object?)Clean(auditEvent.Reason, MaxReasonLength) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@auid", (object?)Clean(auditEvent.ActorUserId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@aun", (object?)Clean(auditEvent.ActorUserName, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@arole", (object?)Clean(auditEvent.ActorRole, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@conn", (object?)Clean(auditEvent.ConnectionId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ttype", (object?)Clean(auditEvent.TargetType, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tid", (object?)Clean(auditEvent.TargetId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@tname", (object?)Clean(auditEvent.TargetName, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@roomId", (object?)Clean(auditEvent.RoomId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@roomName", (object?)Clean(auditEvent.RoomName, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@pid", (object?)Clean(auditEvent.ParticipantId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@slot", (object?)auditEvent.SlotIndex ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@romId", (object?)Clean(auditEvent.RomId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@romName", (object?)Clean(auditEvent.RomName, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@trace", (object?)Clean(auditEvent.TraceId, MaxShortText) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@detail", (object?)Clean(auditEvent.Detail, MaxDetailLength) ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "审计事件写入失败：{EventType}", auditEvent.EventType);
        }
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var clean = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            _connection?.Close();
            _connection?.Dispose();
        }
    }
}
