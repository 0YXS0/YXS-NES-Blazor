namespace YXS_NES_Blazor.Server.Logging.Audit;

/// <summary>审计结果。</summary>
public static class AuditOutcome
{
    public const string Success = "success";
    public const string Failure = "failure";
    public const string Denied = "denied";
}

/// <summary>审计分类。</summary>
public static class AuditCategory
{
    public const string User = "user";
    public const string Room = "room";
    public const string Game = "game";
    public const string Save = "save";
    public const string Rom = "rom";
    public const string Admin = "admin";
    public const string System = "system";
}

/// <summary>
/// 业务审计事件。与诊断日志分离：结构稳定、永久保留，记录“谁对谁做了什么、结果如何”。
/// </summary>
public sealed class AuditEvent
{
    public long Id { get; init; }

    /// <summary>UTC ISO 8601；为空时由写入端填当前时间</summary>
    public string Timestamp { get; init; } = string.Empty;

    /// <summary>事件类型，如 room.created / room.joined / room.destroyed</summary>
    public string EventType { get; init; } = string.Empty;

    /// <summary>分类：user/room/game/save/rom/admin/system</summary>
    public string Category { get; init; } = AuditCategory.System;

    /// <summary>success/failure/denied</summary>
    public string Outcome { get; init; } = AuditOutcome.Success;

    /// <summary>失败/拒绝原因（可读文案）</summary>
    public string? Reason { get; init; }

    public string? ActorUserId { get; init; }
    public string? ActorUserName { get; init; }
    public string? ActorRole { get; init; }
    public string? ConnectionId { get; init; }

    public string? TargetType { get; init; }
    public string? TargetId { get; init; }
    public string? TargetName { get; init; }

    public string? RoomId { get; init; }
    public string? RoomName { get; init; }
    public string? ParticipantId { get; init; }
    public int? SlotIndex { get; init; }

    public string? RomId { get; init; }
    public string? RomName { get; init; }

    public string? TraceId { get; init; }

    /// <summary>安全 JSON 附加信息</summary>
    public string? Detail { get; init; }
}

/// <summary>审计写入接口。实现必须吞掉存储异常，不能影响业务流程。</summary>
public interface IAuditLogger
{
    void Write(AuditEvent auditEvent);
}
