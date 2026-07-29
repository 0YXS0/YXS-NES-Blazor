using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 管理员引导启动测试。
/// 模拟 EnsureAdminUsers 的核心流程：空列表/新建/提升。
/// 直接使用 UserService 的 Create + InternalSetUserRole 验证引导逻辑。
/// </summary>
public sealed class AdminBootstrapTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly CookieSigner _cookieSigner;
    private readonly FakeSaveStateService _saveStateService;

    public AdminBootstrapTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-bootstrap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "users"));
        _cookieSigner = new CookieSigner(new EphemeralDataProtectionProvider());
        _saveStateService = new FakeSaveStateService();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private UserService CreateService()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        return new UserService(NullLogger<UserService>.Instance, env, _cookieSigner,
            _saveStateService, new FakeConfigurationService());
    }

    [Fact]
    public void BootstrapFlow_EmptyAdminList_NoAdminCreated()
    {
        var svc = CreateService();
        var users = svc.GetAllUsersGlobal();
        Assert.Single(users); // 只有 Default
        Assert.False(svc.IsAdmin("Default"));
    }

    [Fact]
    public void BootstrapFlow_CreatesNewAdminUser()
    {
        var svc = CreateService();
        svc.Create("NewAdmin").GetAwaiter().GetResult();
        svc.InternalSetUserRole("NewAdmin", "Admin").GetAwaiter().GetResult();

        var user = svc.GetGlobalUser("NewAdmin");
        Assert.NotNull(user);
        Assert.Equal("Admin", user!.Role);
    }

    [Fact]
    public void BootstrapFlow_PromotesExistingUser()
    {
        var svc = CreateService();
        svc.Create("ExistingUser").GetAwaiter().GetResult();
        // 初始为普通用户
        Assert.Equal("User", svc.GetGlobalUser("ExistingUser")!.Role);

        svc.InternalSetUserRole("ExistingUser", "Admin").GetAwaiter().GetResult();

        Assert.Equal("Admin", svc.GetGlobalUser("ExistingUser")!.Role);
    }
}
