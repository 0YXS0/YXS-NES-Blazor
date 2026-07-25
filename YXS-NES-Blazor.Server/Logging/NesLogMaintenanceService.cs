using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// 日志维护托管服务——分级清理、VACUUM、自动备份和健康检查。
/// 替换 LogCleanupHostedService，管理 data/logs/logs.db 的生命周期。
/// </summary>
/// <remarks>
/// <para>分级清理（每小时）：Verbose > 1天 / Debug > 3天 / Information > 7天 / Warning > 30天，
/// 每 DELETE 批次后执行 <c>PRAGMA incremental_vacuum(512)</c>。Error/Fatal 默认永久保留。</para>
/// <para>自动备份（每天 3:00 AM + 关闭时）：VACUUM INTO 到 data/logs/，
/// 保留最近 7 个每日备份和最近 3 个关闭备份。</para>
/// <para>健康检查（每 5 分钟）：聚合查询追加到 data/logs/health-summary.log。</para>
/// </remarks>
public sealed class NesLogMaintenanceService : IHostedService, IDisposable
{
    private readonly string _dbPath;
    private readonly string _backupDir;
    private readonly string _healthLogPath;
    private readonly string _connectionString;
    private readonly ILogger<NesLogMaintenanceService> _logger;

    // 保留天数配置（可从 IConfiguration 读取，默认值见常量）
    private readonly int _verboseRetentionDays;
    private readonly int _debugRetentionDays;
    private readonly int _infoRetentionDays;
    private readonly int _warningRetentionDays;
    private readonly int _errorRetentionDays; // 0 = 无限保留

    // 备份保留数量
    private const int DailyBackupRetention = 7;
    private const int ShutdownBackupRetention = 3;

    // 定时器
    private Timer? _cleanupTimer;     // 每小时
    private Timer? _backupTimer;      // 每天 3:00 AM
    private Timer? _healthTimer;      // 每 5 分钟

    // 常量
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromMinutes(5);

    // 每日备份时间为 3:00 AM 本地时间
    private static readonly TimeSpan DailyBackupTime = new(3, 0, 0);

    private bool _disposed;

    public NesLogMaintenanceService(
        ILogger<NesLogMaintenanceService> logger,
        string logsDir,
        IConfiguration? configuration = null)
    {
        _logger = logger;

        _dbPath = Path.Combine(logsDir, "logs.db");
        _backupDir = logsDir;
        _healthLogPath = Path.Combine(logsDir, "health-summary.log");
        _connectionString = $"Data Source={_dbPath}";

        // 读取配置（可选），提供合理默认值
        var retention = configuration?.GetSection("LogRetention");
        int? verboseVal = retention?.GetValue<int>("Verbose");
        _verboseRetentionDays = verboseVal > 0 ? verboseVal.Value : 1;
        int? debugVal = retention?.GetValue<int>("Debug");
        _debugRetentionDays = debugVal > 0 ? debugVal.Value : 3;
        int? infoVal = retention?.GetValue<int>("Information");
        _infoRetentionDays = infoVal > 0 ? infoVal.Value : 7;
        int? warningVal = retention?.GetValue<int>("Warning");
        _warningRetentionDays = warningVal > 0 ? warningVal.Value : 30;
        _errorRetentionDays = retention?.GetValue<int>("Error") ?? 0; // 0 = 永久

        _logger.LogInformation(
            "NesLogMaintenanceService 初始化完成，数据库：{DbPath}，" +
            "保留策略：Verbose={Verbose}d, Debug={Debug}d, Info={Info}d, Warning={Warning}d, Error={Error}d",
            _dbPath, _verboseRetentionDays, _debugRetentionDays,
            _infoRetentionDays, _warningRetentionDays,
            _errorRetentionDays > 0 ? _errorRetentionDays.ToString() + "d" : "永久");
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 确保备份目录存在
            Directory.CreateDirectory(_backupDir);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "创建日志备份目录失败：{Dir}", _backupDir);
            throw;
        }

        // 启动时立即执行一次清理和健康检查
        PerformCleanup();
        PerformHealthCheck();

        // 每小时清理
        _cleanupTimer = new Timer(_ => PerformCleanup(), null,
            CleanupInterval, CleanupInterval);

        // 每天 3:00 AM 备份
        var now = DateTime.Now;
        var nextBackup = now.Date.AddDays(1).Add(DailyBackupTime);
        if (now.TimeOfDay < DailyBackupTime)
        {
            nextBackup = now.Date.Add(DailyBackupTime);
        }
        var initialBackupDelay = nextBackup - now;
        _backupTimer = new Timer(_ => PerformDailyBackup(), null,
            initialBackupDelay, TimeSpan.FromDays(1));

        _logger.LogInformation(
            "NesLogMaintenanceService 已启动。清理周期={CleanupInterval}, " +
            "下次备份={NextBackup:yyyy-MM-dd HH:mm:ss}, 健康检查周期={HealthInterval}",
            CleanupInterval, nextBackup, HealthCheckInterval);

        // 健康检查不立即启动（StartAsync 已执行一次），5 分钟后开始周期
        _healthTimer = new Timer(_ => PerformHealthCheck(), null,
            HealthCheckInterval, HealthCheckInterval);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("NesLogMaintenanceService 停止中，执行关闭备份...");

        _cleanupTimer?.Dispose();
        _healthTimer?.Dispose();
        _backupTimer?.Dispose();

        // 关闭时执行一次备份
        PerformShutdownBackup();

        _logger.LogInformation("NesLogMaintenanceService 已停止。");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cleanupTimer?.Dispose();
        _backupTimer?.Dispose();
        _healthTimer?.Dispose();
    }

    // ====================================================================
    //  分级清理
    // ====================================================================

    private void PerformCleanup()
    {
        var sw = Stopwatch.StartNew();

        // 各级别删除行数统计
        long verboseDeleted = 0;
        long debugDeleted = 0;
        long infoDeleted = 0;
        long warningDeleted = 0;
        long errorDeleted = 0;
        long fatalDeleted = 0;

        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            // 表尚未创建（第一条日志还未到达），跳过清理
            if (!TableExists(connection)) return;

            // Level 1: Verbose > N天, Debug > N天
            verboseDeleted = DeleteByCategory(connection, "Verbose", _verboseRetentionDays);
            debugDeleted = DeleteByCategory(connection, "Debug", _debugRetentionDays);

            // Level 2: Information > N天
            infoDeleted = DeleteByCategory(connection, "Information", _infoRetentionDays);

            // Level 3: Warning > N天
            warningDeleted = DeleteByCategory(connection, "Warning", _warningRetentionDays);

            // Error/Fatal: 仅在配置天数 > 0 时清理
            if (_errorRetentionDays > 0)
            {
                errorDeleted = DeleteByCategory(connection, "Error", _errorRetentionDays);
                fatalDeleted = DeleteByCategory(connection, "Fatal", _errorRetentionDays);
            }

            var totalDeleted = verboseDeleted + debugDeleted + infoDeleted
                             + warningDeleted + errorDeleted + fatalDeleted;

            // 每 DELETE 批次后执行增量 VACUUM
            if (totalDeleted > 0)
            {
                using var vacuumCmd = connection.CreateCommand();
                vacuumCmd.CommandText = "PRAGMA incremental_vacuum(512)";
                vacuumCmd.ExecuteNonQuery();
            }

            sw.Stop();
            _logger.LogInformation(
                "分级清理完成：共删除 {TotalCount} 行，耗时 {ElapsedMs}ms。" +
                "Verbose(>{VerboseDays}d)={VerboseDel}  Debug(>{DebugDays}d)={DebugDel}  " +
                "Info(>{InfoDays}d)={InfoDel}  Warning(>{WarningDays}d)={WarningDel}" +
                "{ErrorDetail}",
                totalDeleted, sw.ElapsedMilliseconds,
                _verboseRetentionDays, verboseDeleted,
                _debugRetentionDays, debugDeleted,
                _infoRetentionDays, infoDeleted,
                _warningRetentionDays, warningDeleted,
                _errorRetentionDays > 0
                    ? $"  Error(>{_errorRetentionDays}d)={errorDeleted}  Fatal(>{_errorRetentionDays}d)={fatalDeleted}"
                    : "");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "分级清理失败（已跳过），清理耗时 {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    private static long DeleteByCategory(SqliteConnection connection, string category, int retentionDays)
    {
        if (retentionDays <= 0) return 0;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Logs WHERE Level = @Level AND Timestamp < datetime('now', '-' || @Days || ' days')";
        cmd.Parameters.AddWithValue("@Level", category);
        cmd.Parameters.AddWithValue("@Days", retentionDays);

        var count = cmd.ExecuteNonQuery();
        return count;
    }

    // ====================================================================
    //  自动备份
    // ====================================================================

    private void PerformDailyBackup()
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd");
        var backupPath = Path.Combine(_backupDir, $"logs-backup-{timestamp}.db");

        try
        {
            VacuumsInto(backupPath);
            _logger.LogInformation("每日备份完成：{BackupPath}", backupPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "每日备份失败：{BackupPath}", backupPath);
        }

        // 清理过期每日备份
        PruneBackups(_backupDir, "logs-backup-*.db", DailyBackupRetention);
    }

    private void PerformShutdownBackup()
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupPath = Path.Combine(_backupDir, $"logs-backup-shutdown-{timestamp}.db");

        try
        {
            VacuumsInto(backupPath);
            _logger.LogInformation("关闭备份完成：{BackupPath}", backupPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "关闭备份失败：{BackupPath}", backupPath);
        }

        // 清理过期关闭备份
        PruneBackups(_backupDir, "logs-backup-shutdown-*.db", ShutdownBackupRetention);
    }

    private void VacuumsInto(string targetPath)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"VACUUM INTO '{EscapeSqlString(targetPath)}'";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 保留最近 N 个备份文件，超出部分按创建时间删除。
    /// </summary>
    private void PruneBackups(string directory, string pattern, int keepCount)
    {
        try
        {
            var files = Directory.GetFiles(directory, pattern)
                .OrderByDescending(f => File.GetCreationTimeUtc(f))
                .ToList();

            if (files.Count <= keepCount) return;

            foreach (var file in files.Skip(keepCount))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // 单个删除失败不影响后续
                }
            }
        }
        catch
        {
            // 静默忽略
        }
    }

    // ====================================================================
    //  健康检查
    // ====================================================================

    private void PerformHealthCheck()
    {
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            // 表尚未创建，跳过健康检查
            if (!TableExists(connection)) return;

            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    COUNT(*) as total,
                    MAX(Timestamp) as newest,
                    MIN(Timestamp) as oldest,
                    COUNT(CASE WHEN Level = 'Error' THEN 1 END) as errors
                FROM Logs";

            long total = 0;
            long errors = 0;
            string? newest = null;
            string? oldest = null;

            using (var reader = cmd.ExecuteReader())
            {
                if (reader.Read())
                {
                    total = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                    newest = reader.IsDBNull(1) ? null : reader.GetString(1);
                    oldest = reader.IsDBNull(2) ? null : reader.GetString(2);
                    errors = reader.IsDBNull(3) ? 0 : reader.GetInt64(3);
                }
            }

            // 格式：[{Timestamp}] total={total}, oldest={oldest}, newest={newest}, errors={errors}
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] total={total}, oldest={oldest ?? "N/A"}, newest={newest ?? "N/A"}, errors={errors}";

            try
            {
                File.AppendAllText(_healthLogPath, line + Environment.NewLine);
            }
            catch
            {
                // 健康检查写入失败静默忽略
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "健康检查失败");
        }
    }

    // ====================================================================
    //  辅助
    // ====================================================================

    /// <summary>
    /// 检查 Logs 表是否存在（表由 SqliteLogSink 首次 Emit 时延迟创建）。
    /// </summary>
    private static bool TableExists(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Logs'";
        return (long)cmd.ExecuteScalar()! > 0;
    }

    /// <summary>
    /// 转义 SQL 字符串中的单引号（用于 VACUUM INTO 路径）。
    /// </summary>
    private static string EscapeSqlString(string value)
    {
        return value.Replace("'", "''");
    }
}
