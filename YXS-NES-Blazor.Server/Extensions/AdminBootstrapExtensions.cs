using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YXS_NES_Blazor.Server.Services.User;

namespace YXS_NES_Blazor.Server.Extensions;

/// <summary>
/// 管理员引导启动扩展方法。
/// 应用启动时根据 appsettings.json 的 AdminUsers 配置自动创建/提升管理员。
/// </summary>
public static class AdminBootstrapExtensions
{
    /// <summary>
    /// 确保指定用户名的管理员用户存在。
    /// 对于配置中列出的每个用户名：不存在则创建，然后设置为 Admin 角色。
    /// </summary>
    /// <param name="app">应用程序构建器</param>
    /// <param name="adminUserNames">管理员用户名列表（来自配置）</param>
    /// <returns>应用程序构建器（支持链式调用）</returns>
    public static IApplicationBuilder EnsureAdminUsers(this IApplicationBuilder app, string[]? adminUserNames)
    {
        if (adminUserNames == null || adminUserNames.Length == 0)
            return app;

        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("YXS_NES_Blazor.Server.AdminBootstrap");

        logger.LogInformation("开始管理员用户引导（{Count} 个）...", adminUserNames.Length);

        using var scope = app.ApplicationServices.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<UserService>();

        foreach (var userName in adminUserNames)
        {
            if (string.IsNullOrWhiteSpace(userName))
                continue;

            var user = userService.GetGlobalUser(userName);
            if (user == null)
            {
                var result = userService.Create(userName).GetAwaiter().GetResult();
                if (result != UserResult.Success)
                {
                    logger.LogWarning("创建管理员用户 {UserName} 失败：{Result}", userName, result);
                    continue;
                }
                logger.LogInformation("已创建管理员用户：{UserName}", userName);
            }

            var roleResult = userService.InternalSetUserRole(userName, "Admin").GetAwaiter().GetResult();
            if (roleResult != UserResult.Success)
            {
                logger.LogWarning("设置管理员角色 {UserName} 失败：{Result}", userName, roleResult);
                continue;
            }
            logger.LogInformation("已确保用户 {UserName} 为管理员角色", userName);
        }

        logger.LogInformation("管理员用户引导完成");
        return app;
    }
}
