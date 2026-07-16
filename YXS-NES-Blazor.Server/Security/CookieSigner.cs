using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace YXS_NES_Blazor.Server.Security;

/// <summary>使用 ASP.NET Core Data Protection 签发用户 Cookie，密钥不再硬编码在源码中。</summary>
public sealed class CookieSigner
{
    private readonly IDataProtector _protector;

    public CookieSigner(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("YXS-NES.UserCookie.v2");
    }

    public string Sign(string userName)
        => _protector.Protect(userName);

    public bool Verify(string cookieValue, out string userName)
    {
        userName = "";
        if (string.IsNullOrWhiteSpace(cookieValue)) return false;

        try
        {
            cookieValue = Uri.UnescapeDataString(cookieValue);
            var separator = cookieValue.IndexOf(':');
            if (separator <= 0 || separator == cookieValue.Length - 1) return false;

            var claimedName = cookieValue[..separator];
            var protectedValue = cookieValue[(separator + 1)..];
            var actualName = _protector.Unprotect(protectedValue);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(claimedName),
                    Encoding.UTF8.GetBytes(actualName)))
                return false;

            userName = actualName;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
