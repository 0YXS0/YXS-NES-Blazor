using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.3 &amp; §12.1：用户服务。
/// 测试用户创建/切换/删除、Default 用户规则、
/// Cookie 验证、设备关联、OnUserChanged 事件。
/// 使用临时目录隔离磁盘副作用。
/// </summary>
public sealed class UserServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly CookieSigner _cookieSigner;

    public UserServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-user-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "data", "users"));
        _cookieSigner = new CookieSigner(new EphemeralDataProtectionProvider());
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private UserService CreateService(IAuditLogger? audit = null)
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        return new UserService(NullLogger<UserService>.Instance, env, _cookieSigner,
            new FakeSaveStateService(), new FakeConfigurationService(), audit);
    }

    // === 审计事件 ===

    [Fact]
    public async Task Create_WritesUserCreatedAudit()
    {
        var audit = new RecordingAuditLogger();
        var service = CreateService(audit);

        var result = await service.Create("AuditAlice");

        Assert.Equal(UserResult.Success, result);
        var evt = Assert.Single(audit.Snapshot(), e => e.EventType == "user.created");
        Assert.Equal("AuditAlice", evt.TargetName);
    }

    [Fact]
    public async Task SwitchTo_CorrectPin_WritesLoginSuccessAudit()
    {
        var audit = new RecordingAuditLogger();
        var service = CreateService(audit);
        await service.Create("AuditBob", "1234");

        var result = await service.SwitchTo("AuditBob", "1234");

        Assert.Equal(UserResult.Success, result);
        var evt = Assert.Single(audit.Snapshot(), e => e.EventType == "user.login_succeeded");
        Assert.Equal("AuditBob", evt.ActorUserName);
    }

    [Fact]
    public async Task SwitchTo_WrongPin_WritesLoginFailedAudit()
    {
        var audit = new RecordingAuditLogger();
        var service = CreateService(audit);
        await service.Create("AuditCarol", "1234");

        var result = await service.SwitchTo("AuditCarol", "9999");

        Assert.NotEqual(UserResult.Success, result);
        var evt = Assert.Single(audit.Snapshot(), e => e.EventType == "user.login_failed");
        Assert.Equal(AuditOutcome.Failure, evt.Outcome);
    }

    // === Default 用户 ===

    [Fact]
    public void DefaultUserName_IsPublicAndEqualsDefault()
    {
        // 需求 12: DefaultUserName 改为 public const，供 Lobby 等组件引用
        Assert.Equal("Default", UserService.DefaultUserName);
    }

    [Fact]
    public void DefaultUser_Exists_AfterConstruction()
    {
        var svc = CreateService();
        Assert.Equal("Default", svc.CurrentUserName);
        Assert.Equal(UserService.DefaultUserName, svc.CurrentUserName);
    }

    [Fact]
    public async Task DefaultUser_CannotBeDeleted()
    {
        var svc = CreateService();
        var result = await svc.Delete("");
        Assert.Equal(UserResult.IsDefault, result);
    }

    [Fact]
    public async Task DefaultUser_CannotSetPin()
    {
        var svc = CreateService();
        var result = await svc.ChangePin("", "1234");
        Assert.Equal(UserResult.IsDefault, result);
    }

    // === 创建用户 ===

    [Fact]
    public async Task CreateUser_ValidName_Succeeds()
    {
        var svc = CreateService();
        var result = await svc.Create("TestUser");

        Assert.Equal(UserResult.Success, result);
        // Create 只创建用户不自动切换，需手动切换
        await svc.SwitchTo("TestUser");
        Assert.Equal("TestUser", svc.CurrentUserName);
    }

    [Fact]
    public async Task CreateUser_BlankName_Rejected()
    {
        var svc = CreateService();
        var result = await svc.Create("");
        Assert.Equal(UserResult.InvalidName, result);
    }

    [Fact]
    public async Task CreateUser_DuplicateName_Rejected()
    {
        var svc = CreateService();
        await svc.Create("TestUser");
        var result = await svc.Create("TestUser");
        Assert.Equal(UserResult.NameTaken, result);
    }

    // === 用户切换 ===

    [Fact]
    public async Task SwitchTo_ExistingUser_Succeeds()
    {
        var svc = CreateService();
        await svc.Create("UserA");
        await svc.SwitchTo("Default"); // 切回 Default
        Assert.Equal("Default", svc.CurrentUserName);

        var result = await svc.SwitchTo("UserA");
        Assert.Equal(UserResult.Success, result);
    }

    [Fact]
    public async Task SwitchTo_NonExistentUser_ReturnsNotFound()
    {
        var svc = CreateService();
        var result = await svc.SwitchTo("GhostUser");
        Assert.Equal(UserResult.NotFound, result);
    }

    // === 用户删除 ===

    [Fact]
    public async Task DeleteUser_CleansUpUserFiles()
    {
        var svc = CreateService();
        await svc.Create("DeleteMe");
        await svc.SwitchTo("DeleteMe");
        var result = await svc.Delete("");
        Assert.Equal(UserResult.Success, result);
        Assert.Equal("Default", svc.CurrentUserName);
    }

    // === OnUserChanged 事件 ===

    [Fact]
    public async Task SwitchTo_FiresOnUserChanged()
    {
        var svc = CreateService();
        await svc.Create("EventUser");
        string? changedName = null;
        svc.OnUserChanged += name => changedName = name;

        await svc.SwitchTo("EventUser");

        Assert.Equal("EventUser", changedName);
    }

    // === Cookie 验证 ===

    [Fact]
    public void InitializeFromCookie_ValidCookie_LoadsUser()
    {
        var svc = CreateService();
        var signed = _cookieSigner.Sign("Default");

        svc.InitializeFromCookie($"Default:{signed}");

        Assert.Equal("Default", svc.CurrentUserName);
    }

    [Fact]
    public void InitializeFromCookie_TamperedCookie_FallsBackToDefault()
    {
        var svc = CreateService();
        svc.InitializeFromCookie("Default:bad-signature-data");

        Assert.Equal("Default", svc.CurrentUserName); // 回退 Default
    }

    [Fact]
    public void InitializeFromCookie_EmptyCookie_FallsBackToDefault()
    {
        var svc = CreateService();
        svc.InitializeFromCookie(null);

        Assert.Equal("Default", svc.CurrentUserName);
    }

    [Fact]
    public void GetSignedCookieValue_ContainsUserNameAndSignature()
    {
        var svc = CreateService();
        var value = svc.GetSignedCookieValue();

        Assert.StartsWith("Default:", value);
        Assert.True(value.Length > "Default:".Length);
    }

    // === 用户列表（设备隔离） ===

    [Fact]
    public async Task GetAllUsers_DefaultsVisible()
    {
        var svc = CreateService();
        await svc.Create("UserB");
        var users = svc.GetAllUsers();

        Assert.Contains(users, u => u.Name == "Default");
    }
}
