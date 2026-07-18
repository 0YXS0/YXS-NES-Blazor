using Microsoft.AspNetCore.DataProtection;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Tests.Security;

/// <summary>
/// 对应《测试与验收策略》v3.0 §12.1：Cookie 签名器。
/// 测试 Sign/Verify 往返（完整格式"userName:payload"）、
/// 篡改拒绝、格式错误、purpose 隔离。
/// </summary>
public sealed class CookieSignerTests
{
    private static string FullCookie(CookieSigner signer, string userName)
        => $"{userName}:{signer.Sign(userName)}";

    [Fact]
    public void Sign_Verify_RoundTrip()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        var cookie = FullCookie(signer, "TestUser");

        Assert.True(signer.Verify(cookie, out var userName));
        Assert.Equal("TestUser", userName);
    }

    [Fact]
    public void Verify_TamperedPayload_ReturnsFalse()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        var original = FullCookie(signer, "TestUser");

        // 篡改负载部分（冒号后面）
        var separator = original.IndexOf(':');
        var tamperedPayload = original[..(separator + 1)] + "tampered";
        Assert.False(signer.Verify(tamperedPayload, out _));
    }

    [Fact]
    public void Verify_TamperedUserName_ReturnsFalse()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        var original = FullCookie(signer, "TestUser");

        // 篡改用户名但保留原始签名
        var separator = original.IndexOf(':');
        var tampered = "Attacker" + original[separator..];
        Assert.False(signer.Verify(tampered, out _));
    }

    [Fact]
    public void Verify_Empty_ReturnsFalse()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        Assert.False(signer.Verify("", out _));
    }

    [Fact]
    public void Verify_Null_ReturnsFalse()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        Assert.False(signer.Verify(null!, out _));
    }

    [Fact]
    public void Verify_WrongFormat_ReturnsFalse()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        Assert.False(signer.Verify("no-colon-here", out _));
    }

    [Fact]
    public void Sign_DifferentUsers_ProduceDifferentPayloads()
    {
        var signer = new CookieSigner(new EphemeralDataProtectionProvider());
        var sig1 = signer.Sign("UserA");
        var sig2 = signer.Sign("UserB");

        Assert.NotEqual(sig1, sig2);
    }

    [Fact]
    public void Verify_DifferentProvider_ReturnsFalse()
    {
        var signer1 = new CookieSigner(new EphemeralDataProtectionProvider());
        var signer2 = new CookieSigner(new EphemeralDataProtectionProvider());
        var signature = signer1.Sign("TestUser");
        var cookie = $"TestUser:{signature}";

        // 不同 provider 使用不同密钥
        Assert.False(signer2.Verify(cookie, out _));
    }
}
