namespace YXS_NES_Blazor.Server.Logging.Audit;

/// <summary>不写任何事件的审计实现，用于测试宿主或审计关闭场景。</summary>
public sealed class NullAuditLogger : IAuditLogger
{
    public static readonly NullAuditLogger Instance = new();

    private NullAuditLogger() { }

    public void Write(AuditEvent auditEvent) { }
}
