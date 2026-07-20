using System.Security.Cryptography;
using System.Text;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.2 / §12.1：房间 Actor 串行化与重连令牌安全。
/// 并发协调使用 TaskCompletionSource 起跑门，固定任务数，不使用 Sleep。
/// </summary>
public sealed class GameRoomActorTests
{
    private static GameRoom CreateRoom( ) => new(
        "abcdef123456", "test", 2, 2, "host", "Host", "Host");

    // === Actor 命令串行化 ===

    [Fact]
    public async Task ConcurrentCommands_AreExecutedSerially_AndNeverOverlap( )
    {
        // 重复 3 轮验证结果确定性
        for(var round = 0; round < 3; round++)
        {
            await using var room = CreateRoom( );
            var value = 0;          // 故意使用非原子自增：若命令并发执行会丢失更新
            var active = 0;
            var maxActive = 0;
            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var producers = Enumerable.Range(0, 500).Select(_ => Task.Run(async ( ) =>
            {
                await startGate.Task;
                await room.EnqueueAsync(( ) =>
                {
                    var current = Interlocked.Increment(ref active);
                    if(current > maxActive) maxActive = current; // 命令体内单线程执行，普通写安全
                    value++;
                    Interlocked.Decrement(ref active);
                });
            })).ToArray( );

            startGate.SetResult( );
            await Task.WhenAll(producers);

            Assert.Equal(500, value);
            Assert.Equal(1, maxActive); // 任意时刻至多一个命令在执行
        }
    }

    [Fact]
    public async Task SequentiallyEnqueuedCommands_ExecuteInFifoOrder( )
    {
        await using var room = CreateRoom( );
        var executed = new List<int>( );

        // 单写入方顺序入队（不等待完成），命令必须按入队顺序执行
        var completions = new List<Task>( );
        for(var i = 0; i < 100; i++)
        {
            var index = i;
            completions.Add(room.EnqueueAsync(( ) => executed.Add(index)));
        }
        await Task.WhenAll(completions);

        Assert.Equal(Enumerable.Range(0, 100), executed);
    }

    [Fact]
    public async Task EnqueueAsync_CommandException_PropagatesToCallerWithoutKillingLoop( )
    {
        await using var room = CreateRoom( );

        await Assert.ThrowsAsync<InvalidOperationException>(
            ( ) => room.EnqueueAsync(new Action(( ) => throw new InvalidOperationException("boom"))));

        // 命令循环仍然存活，后续命令正常执行
        var result = await room.EnqueueAsync(( ) => 42);
        Assert.Equal(42, result);
    }

    // === 重连令牌：熵、摘要存储、验证路径 ===

    [Fact]
    public void CreateReconnectToken_HasAtLeast256BitsEntropy_AndStoresSha256Digest( )
    {
        var (token, hash) = RoomParticipant.CreateReconnectToken( );

        // base64url 解码回原始随机字节：至少 32 字节（256 bit）
        var padded = token.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        var rawBytes = Convert.FromBase64String(padded);
        Assert.True(rawBytes.Length >= 32, $"令牌熵不足：{rawBytes.Length * 8} bit");

        // 存储侧只保存 SHA-256 摘要（32 字节），且摘要与令牌对应
        Assert.Equal(32, hash.Length);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), hash);
    }

    [Fact]
    public void CreateReconnectToken_ManyTokens_AreAllDistinct( )
    {
        var tokens = Enumerable.Range(0, 100)
            .Select(_ => RoomParticipant.CreateReconnectToken( ).Token)
            .ToArray( );
        Assert.Equal(100, tokens.Distinct(StringComparer.Ordinal).Count( ));
    }

    [Fact]
    public void RoomParticipant_DoesNotStorePlaintextToken( )
    {
        // 参与者对象上不允许出现任何字符串形式的令牌属性，只允许摘要（byte[]）
        var tokenStringProperties = typeof(RoomParticipant).GetProperties( )
            .Where(p => p.PropertyType == typeof(string)
                        && p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Name)
            .ToArray( );

        Assert.Empty(tokenStringProperties);
        Assert.Equal(typeof(byte[]),
            typeof(RoomParticipant).GetProperty("ReconnectTokenHash")!.PropertyType);
    }

    private static RoomParticipant CreateParticipant(byte[] tokenHash, DateTime expiresAt) => new( )
    {
        ParticipantId = "p1",
        UserId = "u1",
        UserName = "User",
        StorageKey = "User",
        ConnectionId = "c1",
        ReconnectTokenHash = tokenHash,
        ReconnectExpiresAt = expiresAt
    };

    [Fact]
    public void VerifyReconnectToken_ComparesDigests_NotTokenIdentity( )
    {
        var (token, _) = RoomParticipant.CreateReconnectToken( );

        // 独立重算 SHA-256 摘要写入参与者：验证走摘要比较路径（与 CreateReconnectToken 解耦）
        var independentHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var participant = CreateParticipant(independentHash, DateTime.UtcNow.AddMinutes(1));

        Assert.True(participant.VerifyReconnectToken(token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void VerifyReconnectToken_BlankToken_IsRejected(string blank)
    {
        var (_, hash) = RoomParticipant.CreateReconnectToken( );
        var participant = CreateParticipant(hash, DateTime.UtcNow.AddMinutes(1));

        Assert.False(participant.VerifyReconnectToken(blank));
    }

    [Fact]
    public void VerifyReconnectToken_TamperedToken_IsRejected( )
    {
        var (token, hash) = RoomParticipant.CreateReconnectToken( );
        var participant = CreateParticipant(hash, DateTime.UtcNow.AddMinutes(1));

        Assert.True(participant.VerifyReconnectToken(token));
        Assert.False(participant.VerifyReconnectToken(token + "x"));
        Assert.False(participant.VerifyReconnectToken(token[..^1]));
        Assert.False(participant.VerifyReconnectToken(RoomParticipant.CreateReconnectToken( ).Token));
    }

    [Fact]
    public void VerifyReconnectToken_ExpiredToken_IsRejectedEvenIfCorrect( )
    {
        var (token, hash) = RoomParticipant.CreateReconnectToken( );
        var participant = CreateParticipant(hash, DateTime.UtcNow.AddMinutes(-1));

        Assert.False(participant.VerifyReconnectToken(token));
    }
}
