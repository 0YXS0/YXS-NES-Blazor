using System.Collections.Concurrent;
using YXS_NES_Blazor.Server.Logging.Audit;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>内存审计记录器：断言业务动作是否写入了正确的 Actor/Target。</summary>
internal sealed class RecordingAuditLogger : IAuditLogger
{
    public ConcurrentQueue<AuditEvent> Events { get; } = new();

    public void Write(AuditEvent auditEvent) => Events.Enqueue(auditEvent);

    public AuditEvent[] Snapshot() => Events.ToArray();
}
