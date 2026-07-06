using System.Security.Cryptography;
using System.Text;
using YXS_NES_Blazor.Server.Models.User;

namespace YXS_NES_Blazor.Server.Security;

/// <summary>
/// 用户 PIN 码哈希与验证。
/// 使用 SHA256(PIN + ":" + userName) 加盐哈希，
/// 连续 5 次失败后锁定 5 分钟。
/// </summary>
public static class UserPinHasher
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    /// <summary>SHA256(PIN + ":" + userName)</summary>
    public static string Hash(string pin, string userName)
    {
        var input = Encoding.UTF8.GetBytes(pin + ":" + userName);
        var hash = SHA256.HashData(input);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>验证 PIN，含锁定检查。返回 (成功?, 错误消息?)</summary>
    public static (bool Success, string? Error) VerifyWithLockout(string pin, UserInfo user)
    {
        // 1. 检查锁定状态
        if (user.LockedUntil > DateTime.UtcNow)
        {
            var remaining = (int)(user.LockedUntil.Value - DateTime.UtcNow).TotalSeconds;
            return (false, $"PIN 已锁定，请 {remaining} 秒后重试");
        }

        // 2. 验证 PIN
        if (user.PinHash != null && Hash(pin, user.Name) == user.PinHash)
        {
            // 成功——重置计数
            user.FailedAttempts = 0;
            user.LockedUntil = null;
            return (true, null);
        }

        // 3. 失败——累加计数
        user.FailedAttempts++;
        if (user.FailedAttempts >= MaxFailedAttempts)
        {
            user.LockedUntil = DateTime.UtcNow + LockoutDuration;
            return (false, $"PIN 错误次数过多，已锁定 {LockoutDuration.TotalMinutes:F0} 分钟");
        }

        return (false, $"PIN 不正确（剩余 {MaxFailedAttempts - user.FailedAttempts} 次尝试）");
    }
}
