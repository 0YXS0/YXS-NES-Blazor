using YXS_NES_Blazor.Server.Models.User;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §12.1：PIN 哈希器。
/// 测试 Hash/VerifyWithLockout 往返、盐值随机、
/// 失败次数累积、锁定状态检查、成功重置。
/// </summary>
public sealed class UserPinHasherTests
{
    [Fact]
    public void Hash_ThenVerifyWithLockout_Succeeds()
    {
        var hash = UserPinHasher.Hash("1234", "TestUser");
        var user = new UserInfo { Name = "TestUser", PinHash = hash };

        var (success, error) = UserPinHasher.VerifyWithLockout("1234", user);
        Assert.True(success);
        Assert.Null(error);
    }

    [Fact]
    public void VerifyWithLockout_WrongPin_ReturnsFalse()
    {
        var hash = UserPinHasher.Hash("1234", "TestUser");
        var user = new UserInfo { Name = "TestUser", PinHash = hash };

        var (success, _) = UserPinHasher.VerifyWithLockout("5678", user);
        Assert.False(success);
    }

    [Fact]
    public void Hash_ProducesPbkdf2Format()
    {
        // PBKDF2 输出格式 "PBKDF2:120000:{salt_base64}:{hash_base64}"
        var hash = UserPinHasher.Hash("1234", "TestUser");
        Assert.StartsWith("PBKDF2:", hash);

        var parts = hash.Split(':');
        Assert.Equal(4, parts.Length);
        Assert.Equal("PBKDF2", parts[0]);
        Assert.Equal("120000", parts[1]);
        Assert.NotNull(Convert.FromBase64String(parts[2])); // salt — valid base64
        Assert.NotNull(Convert.FromBase64String(parts[3])); // hash — valid base64
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length); // 16-byte salt
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length); // 32-byte hash
    }

    [Fact]
    public void Hash_DifferentUsers_DifferentOutputs()
    {
        var hash1 = UserPinHasher.Hash("1234", "UserA");
        var hash2 = UserPinHasher.Hash("1234", "UserB");

        Assert.NotEqual(hash1, hash2);
    }

    [Fact]
    public void Hash_EmptyPin_ProducesValidHash()
    {
        var hash = UserPinHasher.Hash("", "TestUser");
        Assert.NotNull(hash);
        Assert.NotEmpty(hash);
    }

    [Fact]
    public void VerifyWithLockout_Success_ResetsCounters()
    {
        var user = new UserInfo
        {
            Name = "TestUser",
            PinHash = UserPinHasher.Hash("1234", "TestUser"),
            FailedAttempts = 3,
            LockedUntil = DateTime.UtcNow.AddMinutes(-1) // 已过期锁定
        };

        var (success, error) = UserPinHasher.VerifyWithLockout("1234", user);
        Assert.True(success);
        Assert.Null(error);
        Assert.Equal(0, user.FailedAttempts);
        Assert.Null(user.LockedUntil);
    }

    [Fact]
    public void VerifyWithLockout_WrongPin_IncrementsFailures()
    {
        var user = new UserInfo
        {
            Name = "TestUser",
            PinHash = UserPinHasher.Hash("1234", "TestUser")
        };

        var prevFailures = user.FailedAttempts;
        var (success, _) = UserPinHasher.VerifyWithLockout("5678", user);
        Assert.False(success);
        Assert.True(user.FailedAttempts > prevFailures);
    }

    [Fact]
    public void VerifyWithLockout_LockedAccount_Rejects()
    {
        var user = new UserInfo
        {
            Name = "TestUser",
            PinHash = UserPinHasher.Hash("1234", "TestUser"),
            LockedUntil = DateTime.UtcNow.AddMinutes(10),
            FailedAttempts = 5
        };

        var (success, error) = UserPinHasher.VerifyWithLockout("1234", user);
        Assert.False(success);
    }

    [Fact]
    public void MaxFailedAttempts_Constant_HasReasonableValue()
    {
        Assert.True(UserPinHasher.MaxFailedAttempts > 0);
        Assert.True(UserPinHasher.MaxFailedAttempts <= 10);
    }
}
