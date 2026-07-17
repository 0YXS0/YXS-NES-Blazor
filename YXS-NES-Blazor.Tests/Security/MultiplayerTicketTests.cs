using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §3 / §12.1：联机连接票据安全基线。
/// 时间推进全部通过手动 TimeProvider 完成，不使用 Sleep；
/// 断言消息不输出完整 token（失败时仅暴露布尔结果）。
/// </summary>
public sealed class MultiplayerTicketTests
{
    private const string TicketPurpose = "YXS-NES.MultiplayerTicket.v1";

    /// <summary>手动推进的时钟，用于确定性过期测试。</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset start) => _utcNow = start;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    private static readonly DateTimeOffset FixedStart =
        new(2026, 7, 16, 12, 0, 0, TimeSpan.Zero);

    // === 签发与绑定 ===

    [Fact]
    public void Issue_ValidTicket_BindsUserIdAndUserName()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var token = service.Issue("user-01", "测试用户");

        var valid = service.TryValidate(token, out var ticket);

        Assert.True(valid);
        Assert.Equal("user-01", ticket!.UserId);
        Assert.Equal("测试用户", ticket.UserName);
    }

    [Theory]
    [InlineData("", "User")]
    [InlineData("   ", "User")]
    [InlineData("user-01", "")]
    [InlineData("user-01", "   ")]
    public void Issue_BlankIdentity_Throws(string userId, string userName)
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        Assert.ThrowsAny<ArgumentException>(() => service.Issue(userId, userName));
    }

    [Fact]
    public void Issue_SameIdentityTwice_ProducesDistinctTokensAndNonces()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());

        var tokenA = service.Issue("user-01", "User");
        var tokenB = service.Issue("user-01", "User");
        Assert.NotEqual(tokenA, tokenB);

        Assert.True(service.TryValidate(tokenA, out var ticketA));
        Assert.True(service.TryValidate(tokenB, out var ticketB));
        Assert.False(string.IsNullOrWhiteSpace(ticketA!.Nonce));
        Assert.False(string.IsNullOrWhiteSpace(ticketB!.Nonce));
        Assert.NotEqual(ticketA.Nonce, ticketB.Nonce);
    }

    // === 寿命与过期（手动时钟，无 Sleep） ===

    [Fact]
    public void DefaultLifetime_IsTenMinutes_ValidBeforeExpiry_RejectedAfter()
    {
        var clock = new ManualTimeProvider(FixedStart);
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider(), clock);
        var token = service.Issue("user-01", "User");

        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.True(service.TryValidate(token, out _));

        clock.Advance(TimeSpan.FromSeconds(2)); // 越过 10 分钟默认寿命
        Assert.False(service.TryValidate(token, out _));
    }

    [Fact]
    public void CustomLifetime_IsHonored()
    {
        var clock = new ManualTimeProvider(FixedStart);
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider(), clock);
        var token = service.Issue("user-01", "User", TimeSpan.FromSeconds(30));

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.True(service.TryValidate(token, out _));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(service.TryValidate(token, out _));
    }

    [Fact]
    public void NegativeLifetime_TicketIsBornExpired()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var token = service.Issue("user-01", "User", TimeSpan.FromMilliseconds(-1));
        Assert.False(service.TryValidate(token, out _));
    }

    // === 篡改与格式异常 ===

    [Fact]
    public void Validate_TamperedToken_IsRejected()
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var token = service.Issue("user-01", "User");

        Assert.True(service.TryValidate(token, out _));
        Assert.False(service.TryValidate(token + "x", out _));
        Assert.False(service.TryValidate(token[..^2], out _));
        Assert.False(service.TryValidate("x" + token, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-token")]
    public void Validate_BlankOrGarbageToken_IsRejected(string? token)
    {
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        Assert.False(service.TryValidate(token!, out var ticket));
        Assert.Null(ticket);
    }

    // === DataProtection purpose / provider 绑定 ===

    [Fact]
    public void Validate_TokenProtectedWithWrongPurpose_IsRejected()
    {
        var provider = new EphemeralDataProtectionProvider();
        var service = new MultiplayerTicketService(provider);

        var payload = JsonSerializer.Serialize(new MultiplayerTicket(
            "user-01", "User", DateTimeOffset.UtcNow.AddMinutes(5), Guid.NewGuid().ToString("N")));

        // 同一 provider、错误 purpose → 拒绝
        var wrongPurposeToken = provider.CreateProtector("YXS-NES.WrongPurpose").Protect(payload);
        Assert.False(service.TryValidate(wrongPurposeToken, out _));

        // 同一 provider、正确 purpose → 接受（锁定 purpose 字符串契约）
        var correctPurposeToken = provider.CreateProtector(TicketPurpose).Protect(payload);
        Assert.True(service.TryValidate(correctPurposeToken, out _));
    }

    [Fact]
    public void Validate_TokenFromDifferentProvider_IsRejected()
    {
        var issuer = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var validator = new MultiplayerTicketService(new EphemeralDataProtectionProvider());

        var token = issuer.Issue("user-01", "User");

        Assert.True(issuer.TryValidate(token, out _));
        Assert.False(validator.TryValidate(token, out _));
    }

    // === 并发签发与并发验证（固定任务数，起跑门协调，无 Sleep） ===

    [Fact]
    public async Task ConcurrentIssueAndValidate_AllSucceed_AllTokensDistinct()
    {
        const int taskCount = 32;
        var service = new MultiplayerTicketService(new EphemeralDataProtectionProvider());
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, taskCount).Select(i => Task.Run(async () =>
        {
            await startGate.Task;
            var token = service.Issue($"user-{i:D2}", $"User{i:D2}");
            var valid = service.TryValidate(token, out var ticket);
            return (Token: token, Valid: valid, Ticket: ticket, Index: i);
        })).ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.Valid));
        Assert.All(results, r => Assert.Equal($"user-{r.Index:D2}", r.Ticket!.UserId));
        Assert.Equal(taskCount, results.Select(r => r.Token).Distinct().Count());
    }
}
