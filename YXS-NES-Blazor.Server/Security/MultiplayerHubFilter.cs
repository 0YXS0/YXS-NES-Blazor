using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Logging.Audit;

namespace YXS_NES_Blazor.Server.Security;

/// <summary>Hub 方法级滑动窗口限速，防止创建、加入和输入洪泛。</summary>
public sealed class MultiplayerHubFilter : IHubFilter
{
    private readonly ConcurrentDictionary<string, Queue<long>> _calls = new();
    private readonly IAuditLogger _audit;

    public MultiplayerHubFilter(IAuditLogger audit)
    {
        _audit = audit;
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var (limit, window) = GetLimit(invocationContext.HubMethodName);
        // 未知方法不限流（包括 Blazor 内部电路 Hub 的 BeginInvokeDotNetFromJS 等）
        if (limit <= 0)
            return await next(invocationContext);

        var key = $"{invocationContext.Context.ConnectionId}:{invocationContext.HubMethodName}";
        var now = Environment.TickCount64;
        var queue = _calls.GetOrAdd(key, _ => new Queue<long>());

        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > window.TotalMilliseconds)
                queue.Dequeue();
            if (queue.Count >= limit)
            {
                TryAudit(new AuditEvent
                {
                    EventType = "security.rate_limited",
                    Category = "security",
                    Outcome = AuditOutcome.Denied,
                    Reason = "请求过于频繁",
                    ActorUserName = invocationContext.Context.User?.Identity?.Name,
                    ConnectionId = invocationContext.Context.ConnectionId,
                    TargetType = "hub",
                    TargetName = invocationContext.HubMethodName,
                    Detail = $"{{\"limit\":{limit},\"windowSeconds\":{(int)window.TotalSeconds}}}"
                });
                throw new HubException("请求过于频繁，请稍后重试");
            }
            queue.Enqueue(now);
        }

        try
        {
            return await next(invocationContext);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
                                   && invocationContext.HubMethodName is not ("JoinRoom" or "LeaveRoom"))
        {
            TryAudit(new AuditEvent
            {
                EventType = "room.command_failed",
                Category = AuditCategory.Room,
                Outcome = AuditOutcome.Failure,
                Reason = ex.Message,
                ActorUserName = invocationContext.Context.User?.Identity?.Name,
                ConnectionId = invocationContext.Context.ConnectionId,
                TargetType = "hub",
                TargetName = invocationContext.HubMethodName
            });
            throw;
        }
    }

    private void TryAudit(AuditEvent auditEvent)
    {
        try { _audit.Write(auditEvent); }
        catch { /* 审计失败不影响限流 */ }
    }

    public Task OnDisconnectedAsync(
        HubLifetimeContext context,
        Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        var prefix = context.Context.ConnectionId + ":";
        foreach (var key in _calls.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            _calls.TryRemove(key, out _);
        return next(context, exception);
    }

    private static (int Limit, TimeSpan Window) GetLimit(string method) => method switch
    {
        "CreateRoom" => (3, TimeSpan.FromMinutes(1)),
        "JoinRoom" => (12, TimeSpan.FromMinutes(1)),
        "SendInput" => (180, TimeSpan.FromSeconds(1)),
        "RequestSaveState" => (5, TimeSpan.FromMinutes(1)),
        "ApplySaveState" => (5, TimeSpan.FromMinutes(1)),
        "ReportLatency" => (30, TimeSpan.FromMinutes(1)),
        "GetRoomList" => (30, TimeSpan.FromMinutes(1)),
        "GetRoomInfo" => (20, TimeSpan.FromMinutes(1)),
        "ChangeGame" => (10, TimeSpan.FromMinutes(1)),
        "StartGame" or "PauseGame" or "ResumeGame" or "ResetGame" => (10, TimeSpan.FromMinutes(1)),
        "KickPlayer" or "PromoteSpectator" or "DemotePlayer" or "ReassignSlot" => (10, TimeSpan.FromMinutes(1)),
        "LeaveRoom" => (10, TimeSpan.FromMinutes(1)),
        "Ping" => (60, TimeSpan.FromMinutes(1)),
        // === EmulatorHub 方法（单机） ===
        "LoadRom" => (10, TimeSpan.FromMinutes(1)),
        "RequestFrame" => (60, TimeSpan.FromMinutes(1)),
        _ => (0, TimeSpan.Zero) // 未知方法不限流
    };
}
