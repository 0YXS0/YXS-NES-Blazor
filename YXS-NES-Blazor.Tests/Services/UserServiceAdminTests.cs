using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Models.User;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 管理员/用户管理测试。
/// 测试 SetUserRole / InternalSetUserRole / AdminDeleteUser 角色权限管理，
/// 以及 Delete() 存档清理（H2）、CurrentUserId 缓存（H3）、CountAdmins 行为。
/// 使用临时目录隔离磁盘副作用。
/// </summary>
public sealed class UserServiceAdminTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly CookieSigner _cookieSigner;
    private readonly FakeSaveStateService _saveStateService;

    public UserServiceAdminTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-admin-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>直接编辑 JSON 文件设置用户角色，不依赖 SetUserRole API</summary>
    private void SetRoleInFile(string userName, string role)
    {
        var path = Path.Combine(_tempRoot, "data", "users", $"{userName}.json");
        var json = File.ReadAllText(path);
        var user = JsonSerializer.Deserialize<UserInfo>(json);
        user!.Role = role;
        File.WriteAllText(path, JsonSerializer.Serialize(user, new JsonSerializerOptions { WriteIndented = true }));
    }

    // ==================== SetUserRole ====================

    [Fact]
    public async Task SetUserRole_AsAdmin_SetsRoleSuccessfully()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");
        await svc.Create("TargetUser");

        var result = await svc.SetUserRole("TargetUser", "Admin");

        Assert.Equal(UserResult.Success, result);
        var user = svc.GetGlobalUser("TargetUser");
        Assert.NotNull(user);
        Assert.Equal("Admin", user.Role);
    }

    [Fact]
    public async Task SetUserRole_NonAdminCaller_ReturnsNotAdmin()
    {
        var svc = CreateService();
        await svc.Create("NormalUser");
        await svc.SwitchTo("NormalUser");

        var result = await svc.SetUserRole("Default", "Admin");

        Assert.Equal(UserResult.NotAdmin, result);
    }

    [Fact]
    public async Task SetUserRole_SelfDemotion_ReturnsCannotModifySelf()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        var result = await svc.SetUserRole("AdminUser", "User");

        Assert.Equal(UserResult.CannotModifySelf, result);
    }

    [Fact]
    public async Task SetUserRole_NonExistentUser_ReturnsNotFound()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        var result = await svc.SetUserRole("NoOne", "Admin");

        Assert.Equal(UserResult.NotFound, result);
    }

    // ==================== InternalSetUserRole ====================

    [Fact]
    public async Task InternalSetUserRole_BypassesAdminCheck()
    {
        var svc = CreateService();
        await svc.Create("TargetUser");

        // Non-admin caller, but InternalSetUserRole bypasses IsAdmin check
        var result = await svc.InternalSetUserRole("TargetUser", "Admin");

        Assert.Equal(UserResult.Success, result);
        var user = svc.GetGlobalUser("TargetUser");
        Assert.NotNull(user);
        Assert.Equal("Admin", user.Role);
    }

    [Fact]
    public async Task InternalSetUserRole_NonExistentUser_ReturnsNotFound()
    {
        var svc = CreateService();

        var result = await svc.InternalSetUserRole("NoOne", "Admin");

        Assert.Equal(UserResult.NotFound, result);
    }

    [Fact]
    public async Task InternalSetUserRole_SelfDemotionNotBlocked()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        // 再创建第二个 Admin，使 AdminUser 不是最后一个 Admin
        await svc.Create("AnotherAdmin");
        await svc.InternalSetUserRole("AnotherAdmin", "Admin");

        // InternalSetUserRole 不拦截 CannotModifySelf（仍有 ≥2 个 Admin）
        var result = await svc.InternalSetUserRole("AdminUser", "User");

        Assert.Equal(UserResult.Success, result);
        var user = svc.GetGlobalUser("AdminUser");
        Assert.NotNull(user);
        Assert.Equal("User", user.Role);
    }

    [Fact]
    public async Task InternalSetUserRole_LastAdminDemotion_ReturnsLastAdmin()
    {
        var svc = CreateService();
        await svc.Create("OnlyAdmin");
        SetRoleInFile("OnlyAdmin", "Admin");
        await svc.SwitchTo("OnlyAdmin");

        // InternalSetUserRole 仍保留最后一个 Admin 保护
        var result = await svc.InternalSetUserRole("OnlyAdmin", "User");

        Assert.Equal(UserResult.LastAdmin, result);
    }

    // ==================== AdminDeleteUser ====================

    [Fact]
    public async Task AdminDeleteUser_DeletesRegularUser_ReturnsSuccess()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");
        await svc.Create("TargetUser");

        var result = await svc.AdminDeleteUser("TargetUser");

        Assert.Equal(UserResult.Success, result);
        Assert.Null(svc.GetGlobalUser("TargetUser"));
    }

    [Fact]
    public async Task AdminDeleteUser_CleansUpSaveStates()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");
        await svc.Create("TargetUser");

        await svc.AdminDeleteUser("TargetUser");

        Assert.Contains("TargetUser", _saveStateService.DeletedUserStates);
        Assert.Contains("TargetUser", _saveStateService.DeletedUserSrams);
    }

    [Fact]
    public async Task AdminDeleteUser_DefaultUser_ReturnsIsDefault()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        var result = await svc.AdminDeleteUser(UserService.DefaultUserName);

        Assert.Equal(UserResult.IsDefault, result);
    }

    [Fact]
    public async Task AdminDeleteUser_LastAdmin_ReturnsLastAdmin()
    {
        var svc = CreateService();
        await svc.Create("AdminA");
        SetRoleInFile("AdminA", "Admin");
        await svc.SwitchTo("AdminA");

        // 创建第二个 Admin
        await svc.Create("AdminB");
        await svc.InternalSetUserRole("AdminB", "Admin");

        // 将当前用户 AdminA 降级为普通用户（InternalSetUserRole 不拦截自降级）
        await svc.InternalSetUserRole("AdminA", "User");

        // 此时 CountAdmins = 1（仅 AdminB），当前用户为非管理员
        // AdminDeleteUser 检查 IsAdmin(target) && CountAdmins() <= 1
        var result = await svc.AdminDeleteUser("AdminB");

        Assert.Equal(UserResult.LastAdmin, result);
    }

    [Fact]
    public async Task AdminDeleteUser_SelfDelete_ReturnsCannotDeleteSelf()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        var result = await svc.AdminDeleteUser("AdminUser");

        Assert.Equal(UserResult.CannotDeleteSelf, result);
    }

    // ==================== Delete() Save State Cleanup (H2) ====================

    [Fact]
    public async Task Delete_CleansUpSaveStates_H2()
    {
        var svc = CreateService();
        await svc.Create("TestUser");
        await svc.SwitchTo("TestUser");

        var result = await svc.Delete("");

        Assert.Equal(UserResult.Success, result);
        Assert.Contains("TestUser", _saveStateService.DeletedUserStates);
        Assert.Contains("TestUser", _saveStateService.DeletedUserSrams);
    }

    // ==================== CurrentUserId Caching (H3) ====================

    [Fact]
    public async Task CurrentUserId_IsCached_H3()
    {
        var svc = CreateService();
        await svc.Create("CacheUser");
        await svc.SwitchTo("CacheUser");

        var id1 = svc.CurrentUserId;

        // 直接修改文件中的 Id，验证缓存是否屏蔽文件变更
        var path = Path.Combine(_tempRoot, "data", "users", "CacheUser.json");
        var json = File.ReadAllText(path);
        var user = JsonSerializer.Deserialize<UserInfo>(json);
        user!.Id = "tampered-id-12345678";
        File.WriteAllText(path, JsonSerializer.Serialize(user, new JsonSerializerOptions { WriteIndented = true }));

        var id2 = svc.CurrentUserId;

        // 应返回缓存值，而非文件中修改后的 ID
        Assert.Equal(id1, id2);
        Assert.NotEqual("tampered-id-12345678", id2);
    }

    // ==================== CountAdmins Behavioral Test ====================

    [Fact]
    public async Task CountAdmins_ReflectsAdminCount()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        // 再创建并提升一个 Admin（共 2 个 Admin）
        await svc.Create("AnotherAdmin");
        await svc.InternalSetUserRole("AnotherAdmin", "Admin");

        // 降级一个 Admin（CountAdmins = 2 > 1，不应被拦截）
        var result = await svc.SetUserRole("AnotherAdmin", "User");
        Assert.Equal(UserResult.Success, result);

        // 此时仅 1 个 Admin（AdminUser），InternalSetUserRole 降级应被 LastAdmin 拦截
        var result2 = await svc.InternalSetUserRole("AdminUser", "User");
        Assert.Equal(UserResult.LastAdmin, result2);
    }

    // ==================== IsAdmin ====================

    [Fact]
    public async Task IsAdmin_AdminUser_ReturnsTrue()
    {
        var svc = CreateService();
        await svc.Create("AdminUser");
        SetRoleInFile("AdminUser", "Admin");
        await svc.SwitchTo("AdminUser");

        Assert.True(svc.IsAdmin());
    }

    [Fact]
    public async Task IsAdmin_RegularUser_ReturnsFalse()
    {
        var svc = CreateService();
        await svc.Create("User1");
        await svc.SwitchTo("User1");

        Assert.False(svc.IsAdmin());
    }

    [Fact]
    public void IsAdmin_DefaultUser_ReturnsFalse()
    {
        var svc = CreateService();

        Assert.False(svc.IsAdmin());
    }

    // ==================== GetAllUsersGlobal ====================

    [Fact]
    public async Task GetAllUsersGlobal_ReturnsAllUsers_NoDeviceFilter()
    {
        var svc = CreateService();
        // 以不同设备注册用户
        var svc2 = CreateService(); // 模拟不同设备（不同 UserService 实例）

        await svc.Create("UserOnDevice1");
        await svc2.Create("UserOnDevice2");
        await svc.Create("UserOnDevice3");

        var all = svc.GetAllUsersGlobal();

        Assert.True(all.Count >= 4); // Default + 3 registered
        Assert.Contains(all, u => u.Name == "UserOnDevice1");
        Assert.Contains(all, u => u.Name == "UserOnDevice2");
        Assert.Contains(all, u => u.Name == "UserOnDevice3");
    }

    [Fact]
    public void GetAllUsersGlobal_IncludesDefaultUser()
    {
        var svc = CreateService();

        var all = svc.GetAllUsersGlobal();

        Assert.Contains(all, u => u.Name == "Default");
    }
}
