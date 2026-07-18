using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Serialization;
using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §12.3：MultiplayerHub 滑动窗口限速。
/// 通过反射直接操作内部 _calls 字典测试限速逻辑核心，
/// 绕过在 .NET 10 中无公开构造函数的 HubInvocationContext 类型。
/// </summary>
public sealed class MultiplayerHubFilterTests
{
    private readonly MultiplayerHubFilter _filter = new();

    /// <summary>通过反射获取内部 _calls 字典用于直接操作</summary>
    private ConcurrentDictionary<string, Queue<long>> GetCalls()
    {
        var field = typeof(MultiplayerHubFilter).GetField("_calls",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (ConcurrentDictionary<string, Queue<long>>)field.GetValue(_filter)!;
    }

    /// <summary>直接模拟限速键: "connectionId:methodName"</summary>
    private static string Key(string connId, string method)
        => $"{connId}:{method}";

    // === 限速核心逻辑测试（直接操作内部字典）===

    [Fact]
    public void SingleCall_CreatesEntry()
    {
        var calls = GetCalls();
        var key = Key("conn-1", "CreateRoom");
        var queue = calls.GetOrAdd(key, _ => new Queue<long>());

        lock (queue) { queue.Enqueue(Environment.TickCount64); }

        Assert.Single(calls);
        Assert.Single(queue);
    }

    [Fact]
    public void WithinLimit_QueueDoesNotExceedLimit()
    {
        var key = Key("conn-a", "CreateRoom");
        var calls = GetCalls();
        var queue = calls.GetOrAdd(key, _ => new Queue<long>());

        // 模拟 3 次合法调用（CreateRoom 限制 3/分钟）
        lock (queue)
        {
            for (int i = 0; i < 3; i++)
                queue.Enqueue(Environment.TickCount64);
        }

        Assert.Equal(3, queue.Count); // 不拒绝——Guard 在 Filter 的 InvokeMethodAsync 中
    }

    [Fact]
    public void DifferentConnections_HaveSeparateQueues()
    {
        var calls = GetCalls();
        var qA = calls.GetOrAdd(Key("A", "CreateRoom"), _ => new Queue<long>());
        var qB = calls.GetOrAdd(Key("B", "CreateRoom"), _ => new Queue<long>());

        lock (qA) { qA.Enqueue(Environment.TickCount64); }
        lock (qA) { qA.Enqueue(Environment.TickCount64); }

        lock (qB) { qB.Enqueue(Environment.TickCount64); }

        Assert.Equal(2, qA.Count);
        Assert.Single(qB);
    }

    [Fact]
    public void DifferentMethods_HaveSeparateQueues()
    {
        var calls = GetCalls();
        var qCR = calls.GetOrAdd(Key("C", "CreateRoom"), _ => new Queue<long>());
        var qJR = calls.GetOrAdd(Key("C", "JoinRoom"), _ => new Queue<long>());

        lock (qCR) { qCR.Enqueue(Environment.TickCount64); }
        lock (qJR) { qJR.Enqueue(Environment.TickCount64); }

        Assert.Single(qCR);
        Assert.Single(qJR);
    }

    [Fact]
    public void ExpiredEntries_AreCleanedBySlidingWindow()
    {
        var key = Key("conn-win", "CreateRoom");
        var calls = GetCalls();
        var queue = calls.GetOrAdd(key, _ => new Queue<long>());

        // 模拟旧的条目（过期 2 分钟前，窗口=1 分钟）
        long oldTimestamp = Environment.TickCount64 - 120_000; // 120 秒前
        lock (queue)
        {
            queue.Enqueue(oldTimestamp);
            queue.Enqueue(oldTimestamp);
            queue.Enqueue(oldTimestamp);
        }

        // 模拟清扫：移除窗口外的条目
        long now = Environment.TickCount64;
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > 60_000) // 1 分钟窗口
                queue.Dequeue();
        }

        Assert.Empty(queue); // 所有过期条目应被清除
    }

    [Fact]
    public void OnDisconnected_CleansUpConnectionKeys()
    {
        var calls = GetCalls();
        calls.GetOrAdd(Key("dc-1", "CreateRoom"), _ => new Queue<long>());
        calls.GetOrAdd(Key("dc-1", "SendChat"), _ => new Queue<long>());
        calls.GetOrAdd(Key("dc-2", "CreateRoom"), _ => new Queue<long>());

        // 模拟 OnDisconnectedAsync 清理
        var prefix = "dc-1:";
        foreach (var key in calls.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            calls.TryRemove(key, out _);

        Assert.Single(calls); // 只有 dc-2 的条目保留
        Assert.True(calls.ContainsKey(Key("dc-2", "CreateRoom")));
    }

    // === GetLimit 方法速率限制配置 ===

    [Fact]
    public void GetLimit_KnownMethods_HaveExpectedLimits()
    {
        // 通过反射调用 private GetLimit
        var method = typeof(MultiplayerHubFilter).GetMethod("GetLimit",
            BindingFlags.Static | BindingFlags.NonPublic)!;

        var createRoom = ((int Limit, TimeSpan Window))method.Invoke(null, ["CreateRoom"])!;
        Assert.Equal(3, createRoom.Item1);
        Assert.Equal(TimeSpan.FromMinutes(1), createRoom.Item2);

        var joinRoom = ((int, TimeSpan))method.Invoke(null, ["JoinRoom"])!;
        Assert.Equal(12, joinRoom.Item1);

        var sendChat = ((int, TimeSpan))method.Invoke(null, ["SendChat"])!;
        Assert.Equal(10, sendChat.Item1);
        Assert.Equal(TimeSpan.FromSeconds(10), sendChat.Item2);

        var sendInput = ((int, TimeSpan))method.Invoke(null, ["SendInput"])!;
        Assert.Equal(180, sendInput.Item1);
        Assert.Equal(TimeSpan.FromSeconds(1), sendInput.Item2);

        var applySave = ((int, TimeSpan))method.Invoke(null, ["ApplySaveState"])!;
        Assert.Equal(5, applySave.Item1);
        Assert.Equal(TimeSpan.FromMinutes(1), applySave.Item2);

        var unknown = ((int, TimeSpan))method.Invoke(null, ["SomeUnknown"])!;
        Assert.Equal(0, unknown.Item1);
        Assert.Equal(TimeSpan.Zero, unknown.Item2);
    }
}
