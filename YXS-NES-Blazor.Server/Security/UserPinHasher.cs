using System.Security.Cryptography;
using System.Text;
using YXS_NES_Blazor.Server.Models.Profile;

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
    public static (bool Success, string? Error) VerifyWithLockout(string pin, UserInfo profile)
    {
        // 1. 检查锁定状态
        if (profile.LockedUntil > DateTime.UtcNow)
        {
            var remaining = (int)(profile.LockedUntil.Value - DateTime.UtcNow).TotalSeconds;
            return (false, $"PIN 已锁定，请 {remaining} 秒后重试");
        }

        // 2. 验证 PIN
        if (profile.PinHash != null && Hash(pin, profile.Name) == profile.PinHash)
        {
            // 成功——重置计数
            profile.FailedAttempts = 0;
            profile.LockedUntil = null;
            return (true, null);
        }

        // 3. 失败——累加计数
        profile.FailedAttempts++;
        if (profile.FailedAttempts >= MaxFailedAttempts)
        {
            profile.LockedUntil = DateTime.UtcNow + LockoutDuration;
            return (false, $"PIN 错误次数过多，已锁定 {LockoutDuration.TotalMinutes:F0} 分钟");
        }

        return (false, $"PIN 不正确（剩余 {MaxFailedAttempts - profile.FailedAttempts} 次尝试）");
    }
}
