using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Logging.Audit;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 审计事件存储与查询：写入字段落库、按事件/操作者/房间/结果/关键词过滤、分页与降级。
/// </summary>
public sealed class AuditLogTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "yxs-nes-audit-" + Guid.NewGuid().ToString("N"));

    public AuditLogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static AuditEvent Event(
        string type,
        string actor = "YXS",
        string roomId = "656103",
        string roomName = "最终幻想3联机",
        string outcome = AuditOutcome.Success,
        string? reason = null) => new()
    {
        EventType = type,
        Category = AuditCategory.Room,
        Outcome = outcome,
        Reason = reason,
        ActorUserId = "user-" + actor,
        ActorUserName = actor,
        ActorRole = "Host",
        RoomId = roomId,
        RoomName = roomName,
        RomId = "rom-1",
        RomName = "最终幻想3",
        TargetType = "room",
        TargetId = roomId,
        TargetName = roomName
    };

    private AuditLogStore CreateStore() => new(_root, NullLogger<AuditLogStore>.Instance);

    [Fact]
    public void WriteAndQuery_ReturnsHumanReadableFields()
    {
        using var store = CreateStore();
        store.Write(Event("room.created"));

        using var query = new AuditQueryService(_root);
        var result = query.Query(new AuditQueryFilter());

        var item = Assert.Single(result.Items);
        Assert.Equal("room.created", item.EventType);
        Assert.Equal("YXS", item.ActorUserName);
        Assert.Equal("656103", item.RoomId);
        Assert.Equal("最终幻想3联机", item.RoomName);
        Assert.Equal("最终幻想3", item.RomName);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public void Query_FiltersByEventTypeActorRoomOutcomeAndKeyword()
    {
        using var store = CreateStore();
        store.Write(Event("room.created", actor: "YXS"));
        store.Write(Event("room.joined", actor: "LDH"));
        store.Write(Event("room.join_failed", actor: "LDH", outcome: AuditOutcome.Failure, reason: "房间已满"));

        using var query = new AuditQueryService(_root);

        Assert.Single(query.Query(new AuditQueryFilter { EventType = "room.created" }).Items);
        Assert.Equal(3, query.Query(new AuditQueryFilter { Category = AuditCategory.Room }).TotalCount);
        Assert.Empty(query.Query(new AuditQueryFilter { Category = AuditCategory.User }).Items);
        Assert.Equal(2, query.Query(new AuditQueryFilter { Actor = "LDH" }).TotalCount);
        Assert.Equal(3, query.Query(new AuditQueryFilter { Room = "656103" }).TotalCount);
        Assert.Single(query.Query(new AuditQueryFilter { Outcome = AuditOutcome.Failure }).Items);
        Assert.Single(query.Query(new AuditQueryFilter { Keyword = "房间已满" }).Items);
    }

    [Fact]
    public void Query_PaginatesAndReturnsTotalCount()
    {
        using var store = CreateStore();
        for (var i = 0; i < 5; i++)
            store.Write(Event("room.created", actor: "User" + i));

        using var query = new AuditQueryService(_root);
        var page1 = query.Query(new AuditQueryFilter { Page = 1, PageSize = 2 });
        var page2 = query.Query(new AuditQueryFilter { Page = 2, PageSize = 2 });

        Assert.Equal(5, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(2, page2.Items.Count);
        Assert.NotEqual(page1.Items[0].Id, page2.Items[0].Id);
    }

    [Fact]
    public void Query_FiltersByTimeRange()
    {
        using var store = CreateStore();
        store.Write(Event("room.created"));

        using var query = new AuditQueryService(_root);
        var future = DateTime.UtcNow.AddMinutes(10);

        Assert.Empty(query.Query(new AuditQueryFilter { StartTime = future }).Items);
        Assert.Single(query.Query(new AuditQueryFilter { StartTime = DateTime.UtcNow.AddMinutes(-10) }).Items);
    }

    [Fact]
    public void DistinctValues_AreReturned()
    {
        using var store = CreateStore();
        store.Write(Event("room.created", actor: "YXS"));
        store.Write(Event("room.joined", actor: "LDH"));
        store.Write(Event("room.created", actor: "LDH"));

        using var query = new AuditQueryService(_root);

        Assert.Equal(new[] { "LDH", "YXS" }, query.GetDistinctActors());
        Assert.Equal(new[] { "room.created", "room.joined" }, query.GetDistinctEventTypes());
        Assert.Equal(new[] { AuditCategory.Room }, query.GetDistinctCategories());
    }

    [Fact]
    public void MissingDatabase_ReturnsEmpty()
    {
        var emptyRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-audit-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyRoot);
        try
        {
            using var query = new AuditQueryService(emptyRoot);
            var result = query.Query(new AuditQueryFilter());

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
            Assert.Empty(query.GetDistinctEventTypes());
        }
        finally
        {
            try { Directory.Delete(emptyRoot, recursive: true); }
            catch (IOException) { }
        }
    }
}
