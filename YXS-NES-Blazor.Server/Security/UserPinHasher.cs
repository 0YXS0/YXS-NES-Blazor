using System.Security.Cryptography;
using System.Text;
using YXS_NES_Blazor.Server.Models.User;

namespace YXS_NES_Blazor.Server.Security;

/// <summary>
/// 用户 PIN 码哈希与验证。
/// 新 PIN 使用 PBKDF2(SHA256) 加盐哈希，旧 SHA256 格式（纯十六进制）自动兼容，
/// 验证成功后自动升级为 PBKDF2 格式。
/// 连续 5 次失败后锁定 5 分钟。
/// </summary>
public static class UserPinHasher
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    /// <summary>PBKDF2 迭代次数，与 RoomService.PasswordIterations 保持一致</summary>
    public const int Pbkdf2Iterations = 120_000;

    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const string Pbkdf2Prefix = "PBKDF2:";

    /// <summary>
    /// 生成 PBKDF2(SHA256) 哈希，输出格式 "PBKDF2:120000:{salt_base64}:{hash_base64}"
    /// </summary>
    public static string Hash(string pin, string userName)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pin + ":" + userName),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashSize);
        return $"{Pbkdf2Prefix}{Pbkdf2Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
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
        if (user.PinHash == null)
            return (false, "PIN 不正确");

        bool verified;
        if (user.PinHash.StartsWith(Pbkdf2Prefix))
        {
            verified = VerifyPbkdf2(pin, user.Name, user.PinHash);
        }
        else
        {
            // 旧 SHA256 格式（纯十六进制字符串）
            var oldHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pin + ":" + user.Name)));
            verified = oldHash == user.PinHash;
            if (verified)
            {
                // 自动升级为 PBKDF2 哈希
                user.PinHash = Hash(pin, user.Name);
            }
        }

        if (verified)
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

    private static bool VerifyPbkdf2(string pin, string userName, string storedHash)
    {
        var parts = storedHash.Split(':');
        if (parts.Length != 4 || parts[0] != Pbkdf2Prefix.TrimEnd(':') ||
            !int.TryParse(parts[1], out var iterations) || iterations <= 0)
            return false;

        byte[] salt, expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expectedHash = Convert.FromBase64String(parts[3]);
        }
        catch
        {
            return false;
        }

        if (salt.Length != SaltSize || expectedHash.Length != HashSize)
            return false;

        var computedHash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pin + ":" + userName),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return CryptographicOperations.FixedTimeEquals(expectedHash, computedHash);
    }
}
