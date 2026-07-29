using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Data;

/// <summary>
/// ROM 元数据、用户收藏和游玩历史的 SQLite 数据访问层。
/// 使用 WAL 模式支持并发读取，写入操作通过 ReaderWriterLockSlim 串行化。
/// 初始化失败时静默降级（所有方法成为空操作），保证应用不崩溃。
/// 遵循 SqliteLogSink 的降级模式：<see cref="_connection"/> 为 null 时所有方法为空操作。
/// </summary>
public class RomDatabase : IDisposable
{
    private readonly ILogger<RomDatabase> _logger;
    private readonly SqliteConnection? _connection;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private volatile bool _disposed;

    /// <summary>锁等待超时（秒），防止 SQLite 卡死时永久挂起</summary>
    private const int LockTimeoutSeconds = 5;

    /// <summary>RomMetadata 表全部列名（按建表顺序，避免 SELECT * 对列顺序的脆弱依赖）</summary>
    private const string RomColumns =
        "RomId, FileName, FileSize, GameName, UploadedAt, IsLoadable, " +
        "SourceFilePath, FileHash, LastKnownSize, LastKnownWriteTime, " +
        "HeaderIsValid, HeaderGameName, MapperNo, PrgRomSize, ChrRomSize, " +
        "HasSRAM, HasTrainer, Mirroring, CRC32, Region, " +
        "IsVsUnisystem, IsFDS, IsNSF, PendingDelete";

    /// <summary>RomDatabase 是否可用（初始化成功为 true，降级时 false）</summary>
    public bool IsAvailable => _connection is not null;

    public RomDatabase(ILogger<RomDatabase> logger, IWebHostEnvironment env)
    {
        _logger = logger;

        SqliteConnection? conn = null;
        try
        {
            var dbPath = Path.Combine(env.ContentRootPath, "data", "roms.db");
            var dir = Path.GetDirectoryName(dbPath);
            if (dir is not null) Directory.CreateDirectory(dir);

            var connStr = $"Data Source={dbPath}";
            conn = new SqliteConnection(connStr);
            conn.Open();

            // 启用 WAL 模式——允许并发读
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                cmd.ExecuteNonQuery();
            }

            // 启用增量真空——允许后续回收空间
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA auto_vacuum=INCREMENTAL;";
                cmd.ExecuteNonQuery();
            }

            // 建表与索引（幂等）
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS RomMetadata (
                        RomId TEXT PRIMARY KEY,
                        FileName TEXT NOT NULL,
                        FileSize INTEGER NOT NULL,
                        GameName TEXT,
                        UploadedAt TEXT NOT NULL,
                        IsLoadable INTEGER NOT NULL DEFAULT 1,
                        SourceFilePath TEXT,
                        FileHash TEXT,
                        LastKnownSize INTEGER NOT NULL DEFAULT 0,
                        LastKnownWriteTime TEXT,
                        -- RomHeaderInfo 展开为独立列
                        HeaderIsValid INTEGER NOT NULL DEFAULT 0,
                        HeaderGameName TEXT,
                        MapperNo INTEGER NOT NULL DEFAULT 0,
                        PrgRomSize INTEGER NOT NULL DEFAULT 0,
                        ChrRomSize INTEGER NOT NULL DEFAULT 0,
                        HasSRAM INTEGER NOT NULL DEFAULT 0,
                        HasTrainer INTEGER NOT NULL DEFAULT 0,
                        Mirroring TEXT NOT NULL DEFAULT 'Horizontal',
                        CRC32 INTEGER NOT NULL DEFAULT 0,
                        Region TEXT NOT NULL DEFAULT 'NTSC',
                        IsVsUnisystem INTEGER NOT NULL DEFAULT 0,
                        IsFDS INTEGER NOT NULL DEFAULT 0,
                        IsNSF INTEGER NOT NULL DEFAULT 0
                    );

                    CREATE INDEX IF NOT EXISTS IX_RomMetadata_FileHash ON RomMetadata(FileHash);
                    CREATE INDEX IF NOT EXISTS IX_RomMetadata_SourceFilePath ON RomMetadata(SourceFilePath);
                    CREATE INDEX IF NOT EXISTS IX_RomMetadata_GameName ON RomMetadata(GameName);

                    CREATE TABLE IF NOT EXISTS UserFavorites (
                        UserName TEXT NOT NULL,
                        RomId TEXT NOT NULL,
                        PRIMARY KEY (UserName, RomId)
                    );

                    CREATE TABLE IF NOT EXISTS PlayHistory (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        UserName TEXT NOT NULL,
                        RomId TEXT NOT NULL,
                        PlayedAt TEXT NOT NULL,
                        DurationSeconds INTEGER NOT NULL DEFAULT 0
                    );
                    CREATE INDEX IF NOT EXISTS IX_PlayHistory_UserName ON PlayHistory(UserName);";
                cmd.ExecuteNonQuery();
            }

            // 幂等地添加 PendingDelete 列（已有列时静默忽略）
            using (var alterCmd = conn.CreateCommand())
            {
                alterCmd.CommandText = "ALTER TABLE RomMetadata ADD COLUMN PendingDelete INTEGER NOT NULL DEFAULT 0;";
                try { alterCmd.ExecuteNonQuery(); }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 1 /* SQLITE_ERROR — 列已存在 */) { }
            }

            _connection = conn;
            conn = null; // 所有权转移，防止 finally 释放
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RomDatabase 初始化失败，所有数据库操作将降级为空操作");
            conn?.Dispose();
        }
    }

    // ==================== RomMetadata CRUD ====================

    /// <summary>获取所有 ROM 元数据，按上传时间倒序。</summary>
    public List<RomFileInfo> GetAllRoms()
    {
        if (_connection is null) return [];

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {RomColumns} FROM RomMetadata ORDER BY UploadedAt DESC";
            using var reader = cmd.ExecuteReader();
            var result = new List<RomFileInfo>();
            while (reader.Read())
                result.Add(ReadRomInfo(reader));
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetAllRoms 查询失败");
            return [];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>根据 RomId 获取单个 ROM 元数据。</summary>
    public RomFileInfo? GetRom(string romId)
    {
        if (_connection is null) return null;

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {RomColumns} FROM RomMetadata WHERE RomId = @RomId";
            cmd.Parameters.AddWithValue("@RomId", romId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return ReadRomInfo(reader);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetRom({RomId}) 查询失败", romId);
            return null;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>根据文件哈希查找 ROM。</summary>
    public RomFileInfo? GetRomByHash(string fileHash)
    {
        if (_connection is null) return null;

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {RomColumns} FROM RomMetadata WHERE FileHash = @FileHash";
            cmd.Parameters.AddWithValue("@FileHash", fileHash);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return ReadRomInfo(reader);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetRomByHash 查询失败");
            return null;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>根据源文件路径查找 ROM。</summary>
    public RomFileInfo? GetRomBySourcePath(string sourceFilePath)
    {
        if (_connection is null) return null;

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {RomColumns} FROM RomMetadata WHERE SourceFilePath = @SourceFilePath";
            cmd.Parameters.AddWithValue("@SourceFilePath", sourceFilePath);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return ReadRomInfo(reader);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetRomBySourcePath 查询失败");
            return null;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>插入一条 ROM 元数据记录。</summary>
    public void InsertRom(RomFileInfo info)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO RomMetadata (
                    RomId, FileName, FileSize, GameName, UploadedAt, IsLoadable,
                    SourceFilePath, FileHash, LastKnownSize, LastKnownWriteTime,
                    HeaderIsValid, HeaderGameName, MapperNo, PrgRomSize, ChrRomSize,
                    HasSRAM, HasTrainer, Mirroring, CRC32, Region,
                    IsVsUnisystem, IsFDS, IsNSF, PendingDelete
                ) VALUES (
                    @RomId, @FileName, @FileSize, @GameName, @UploadedAt, @IsLoadable,
                    @SourceFilePath, @FileHash, @LastKnownSize, @LastKnownWriteTime,
                    @HeaderIsValid, @HeaderGameName, @MapperNo, @PrgRomSize, @ChrRomSize,
                    @HasSRAM, @HasTrainer, @Mirroring, @CRC32, @Region,
                    @IsVsUnisystem, @IsFDS, @IsNSF, @PendingDelete
                )";
            BindRomParams(cmd, info);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "InsertRom({RomId}) 插入失败", info.RomId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>更新一条 ROM 元数据记录。</summary>
    public void UpdateRom(RomFileInfo info)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
                UPDATE RomMetadata SET
                    FileName = @FileName, FileSize = @FileSize, GameName = @GameName,
                    UploadedAt = @UploadedAt, IsLoadable = @IsLoadable,
                    SourceFilePath = @SourceFilePath, FileHash = @FileHash,
                    LastKnownSize = @LastKnownSize, LastKnownWriteTime = @LastKnownWriteTime,
                    HeaderIsValid = @HeaderIsValid, HeaderGameName = @HeaderGameName,
                    MapperNo = @MapperNo, PrgRomSize = @PrgRomSize, ChrRomSize = @ChrRomSize,
                    HasSRAM = @HasSRAM, HasTrainer = @HasTrainer, Mirroring = @Mirroring,
                    CRC32 = @CRC32, Region = @Region,
                    IsVsUnisystem = @IsVsUnisystem, IsFDS = @IsFDS, IsNSF = @IsNSF,
                    PendingDelete = @PendingDelete
                WHERE RomId = @RomId";
            BindRomParams(cmd, info);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UpdateRom({RomId}) 更新失败", info.RomId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>根据 RomId 删除 ROM 元数据记录。</summary>
    public void DeleteRom(string romId)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM RomMetadata WHERE RomId = @RomId";
            cmd.Parameters.AddWithValue("@RomId", romId);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DeleteRom({RomId}) 删除失败", romId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    // ==================== UserFavorites ====================

    /// <summary>获取指定用户的收藏 ROM Id 列表。</summary>
    public List<string> GetFavorites(string userName)
    {
        if (_connection is null) return [];

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT RomId FROM UserFavorites WHERE UserName = @UserName ORDER BY RomId";
            cmd.Parameters.AddWithValue("@UserName", userName);
            using var reader = cmd.ExecuteReader();
            var result = new List<string>();
            while (reader.Read())
                result.Add(reader.GetString(0));
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetFavorites({UserName}) 查询失败", userName);
            return [];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>添加收藏（已存在则忽略）。</summary>
    public void AddFavorite(string userName, string romId)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO UserFavorites (UserName, RomId) VALUES (@UserName, @RomId)";
            cmd.Parameters.AddWithValue("@UserName", userName);
            cmd.Parameters.AddWithValue("@RomId", romId);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AddFavorite({UserName}, {RomId}) 失败", userName, romId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>取消收藏。</summary>
    public void RemoveFavorite(string userName, string romId)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM UserFavorites WHERE UserName = @UserName AND RomId = @RomId";
            cmd.Parameters.AddWithValue("@UserName", userName);
            cmd.Parameters.AddWithValue("@RomId", romId);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RemoveFavorite({UserName}, {RomId}) 失败", userName, romId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>检查是否已收藏。</summary>
    public bool IsFavorite(string userName, string romId)
    {
        if (_connection is null) return false;

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM UserFavorites WHERE UserName = @UserName AND RomId = @RomId";
            cmd.Parameters.AddWithValue("@UserName", userName);
            cmd.Parameters.AddWithValue("@RomId", romId);
            var count = (long)cmd.ExecuteScalar()!;
            return count > 0;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "IsFavorite({UserName}, {RomId}) 查询失败", userName, romId);
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    // ==================== PlayHistory ====================

    /// <summary>获取指定用户的游玩历史，按游玩时间倒序。</summary>
    public List<PlayHistoryEntry> GetPlayHistory(string userName)
    {
        if (_connection is null) return [];

        _lock.EnterReadLock();
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT RomId, PlayedAt, DurationSeconds FROM PlayHistory WHERE UserName = @UserName ORDER BY PlayedAt DESC";
            cmd.Parameters.AddWithValue("@UserName", userName);
            using var reader = cmd.ExecuteReader();
            var result = new List<PlayHistoryEntry>();
            while (reader.Read())
            {
                result.Add(new PlayHistoryEntry
                {
                    RomId = reader.GetString(0),
                    PlayedAt = DateTime.ParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    DurationSeconds = reader.GetInt32(2)
                });
            }
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetPlayHistory({UserName}) 查询失败", userName);
            return [];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// 添加一条游玩历史记录。
    /// 同一用户+同一 ROM 只保留最新一条，总记录数不超过 20 条。
    /// 通过 DELETE(去重) + INSERT + DELETE(超出20条) 三步实现。
    /// </summary>
    public void AddPlayHistory(string userName, string romId, int durationSeconds)
    {
        if (_connection is null) return;

        _lock.EnterWriteLock();
        try
        {
            // 1. 删除同用户+同 ROM 的旧记录（去重）
            using (var delCmd = _connection.CreateCommand())
            {
                delCmd.CommandText = "DELETE FROM PlayHistory WHERE UserName = @UserName AND RomId = @RomId";
                delCmd.Parameters.AddWithValue("@UserName", userName);
                delCmd.Parameters.AddWithValue("@RomId", romId);
                delCmd.ExecuteNonQuery();
            }

            // 2. 插入新记录
            using (var insCmd = _connection.CreateCommand())
            {
                insCmd.CommandText = "INSERT INTO PlayHistory (UserName, RomId, PlayedAt, DurationSeconds) VALUES (@UserName, @RomId, @PlayedAt, @DurationSeconds)";
                insCmd.Parameters.AddWithValue("@UserName", userName);
                insCmd.Parameters.AddWithValue("@RomId", romId);
                insCmd.Parameters.AddWithValue("@PlayedAt", DateTime.UtcNow.ToString("O"));
                insCmd.Parameters.AddWithValue("@DurationSeconds", durationSeconds);
                insCmd.ExecuteNonQuery();
            }

            // 3. 删除超过 20 条的旧记录
            using (var trimCmd = _connection.CreateCommand())
            {
                trimCmd.CommandText = @"
                    DELETE FROM PlayHistory
                    WHERE Id NOT IN (
                        SELECT Id FROM PlayHistory
                        WHERE UserName = @UserName
                        ORDER BY PlayedAt DESC
                        LIMIT 20
                    ) AND UserName = @UserName";
                trimCmd.Parameters.AddWithValue("@UserName", userName);
                trimCmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AddPlayHistory({UserName}, {RomId}) 失败", userName, romId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    // ==================== 私有工具方法 ====================

    /// <summary>从 SqliteDataReader 当前行构造 RomFileInfo。</summary>
    private static RomFileInfo ReadRomInfo(SqliteDataReader reader)
    {
        var info = new RomFileInfo
        {
            RomId = reader.GetString(0),
            FileName = reader.GetString(1),
            FileSize = reader.GetInt64(2),
            GameName = reader.IsDBNull(3) ? null : reader.GetString(3),
            UploadedAt = DateTime.ParseExact(reader.GetString(4), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            IsLoadable = reader.GetInt32(5) != 0,
            SourceFilePath = reader.IsDBNull(6) ? null : reader.GetString(6),
            FileHash = reader.IsDBNull(7) ? null : reader.GetString(7),
            LastKnownSize = reader.GetInt64(8),
            LastKnownWriteTime = reader.IsDBNull(9) ? DateTime.MinValue : DateTime.ParseExact(reader.GetString(9), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        };

        info.HeaderInfo = new RomHeaderInfo
        {
            IsValid = reader.GetInt32(10) != 0,
            GameName = reader.IsDBNull(11) ? null : reader.GetString(11),
            MapperNo = reader.GetInt32(12),
            PrgRomSize = reader.GetInt32(13),
            ChrRomSize = reader.GetInt32(14),
            HasSRAM = reader.GetInt32(15) != 0,
            HasTrainer = reader.GetInt32(16) != 0,
            Mirroring = reader.GetString(17),
            CRC32 = (uint)reader.GetInt64(18),
            Region = reader.GetString(19),
            IsVsUnisystem = reader.GetInt32(20) != 0,
            IsFDS = reader.GetInt32(21) != 0,
            IsNSF = reader.GetInt32(22) != 0,
        };

        info.PendingDelete = reader.GetInt32(23) != 0;

        return info;
    }

    /// <summary>将 RomFileInfo 字段绑定到命令参数。</summary>
    private static void BindRomParams(SqliteCommand cmd, RomFileInfo info)
    {
        var header = info.HeaderInfo;
        cmd.Parameters.AddWithValue("@RomId", info.RomId);
        cmd.Parameters.AddWithValue("@FileName", info.FileName);
        cmd.Parameters.AddWithValue("@FileSize", info.FileSize);
        cmd.Parameters.AddWithValue("@GameName", (object?)info.GameName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UploadedAt", info.UploadedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@IsLoadable", info.IsLoadable ? 1 : 0);
        cmd.Parameters.AddWithValue("@SourceFilePath", (object?)info.SourceFilePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@FileHash", (object?)info.FileHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastKnownSize", info.LastKnownSize);
        cmd.Parameters.AddWithValue("@LastKnownWriteTime", (object?)(info.LastKnownWriteTime == DateTime.MinValue ? null : info.LastKnownWriteTime.ToString("O")) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@HeaderIsValid", header?.IsValid == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@HeaderGameName", (object?)(header?.GameName) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@MapperNo", header?.MapperNo ?? 0);
        cmd.Parameters.AddWithValue("@PrgRomSize", header?.PrgRomSize ?? 0);
        cmd.Parameters.AddWithValue("@ChrRomSize", header?.ChrRomSize ?? 0);
        cmd.Parameters.AddWithValue("@HasSRAM", header?.HasSRAM == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@HasTrainer", header?.HasTrainer == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@Mirroring", header?.Mirroring ?? "Horizontal");
        cmd.Parameters.AddWithValue("@CRC32", (long)(header?.CRC32 ?? 0));
        cmd.Parameters.AddWithValue("@Region", header?.Region ?? "NTSC");
        cmd.Parameters.AddWithValue("@IsVsUnisystem", header?.IsVsUnisystem == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsFDS", header?.IsFDS == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsNSF", header?.IsNSF == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@PendingDelete", info.PendingDelete ? 1 : 0);
    }

    // ==================== 资源释放 ====================

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 等待正在执行的读取和写入完成（超时保护）
        if (!_lock.TryEnterWriteLock(TimeSpan.FromSeconds(LockTimeoutSeconds)))
            return;
        try
        {
            if (_connection is not null)
            {
                try { _connection.Close(); } catch { }
                try { _connection.Dispose(); } catch { }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }

        _lock.Dispose();
    }
}
