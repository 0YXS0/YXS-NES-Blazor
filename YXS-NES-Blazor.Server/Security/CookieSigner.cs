using System.Security.Cryptography;
using System.Text;

namespace YXS_NES_Blazor.Server.Security;

/// <summary>
/// Cookie HMAC 签名器。对 <c>userName</c> 进行 HMACSHA256 签名，
/// 防止客户端篡改 Cookie 中的用户名。
/// 服务重启后密钥变化，所有旧 Cookie 自动失效（回退 Default）。
/// </summary>
public static class CookieSigner
{
    /// <summary>固定 HMAC 密钥，确保 Cookie 签名在应用重启/热重载后保持一致</summary>
    private static readonly byte[] _secret = Encoding.UTF8.GetBytes("YXS-NES-Blazor-CookieSigner-2026");

    /// <summary>计算 HMACSHA256(userName, serverSecret)，取前 16 字符</summary>
    public static string Sign(string userName)
    {
        using var hmac = new HMACSHA256(_secret);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(userName));
        return Convert.ToHexStringLower(hash)[..16];
    }

    /// <summary>验证 Cookie 值是否合法。格式：{userName}:{signature}</summary>
    public static bool Verify(string cookieValue, out string userName)
    {
        userName = "";
        if (string.IsNullOrEmpty(cookieValue)) return false;

        cookieValue = Uri.UnescapeDataString(cookieValue);
        var parts = cookieValue.Split(':');
        if (parts.Length != 2) return false;

        var expected = Sign(parts[0]);
        if (!CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[1])))
            return false;

        userName = parts[0];
        return true;
    }
}
