using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VirtualNes.Core;
using VirtualNes.Core.Debug;
using YXS_NES_Blazor.Server.Data;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Extensions;

/// <summary>
/// NES 核心集成扩展方法。
/// 在应用启动时按严格顺序初始化核心静态服务定位器。
/// </summary>
public static class CoreIntegrationExtensions
{
    /// <summary>
    /// 初始化 NES 核心的静态服务定位器。
    /// 必须在 <c>app.Build()</c> 之后、<c>app.Run()</c> 之前调用。
    /// </summary>
    /// <param name="app">应用程序构建器</param>
    /// <returns>应用程序构建器（支持链式调用）</returns>
    /// <remarks>
    /// 初始化顺序严格遵循依赖关系：
    /// <list type="number">
    ///   <item><b>Debuger.Setup</b> — 最优先，确保日志在后续步骤中可用</item>
    ///   <item><b>LoadConfig</b> — 加载配置文件，Supporter 依赖 Config</item>
    ///   <item><b>Supporter.Setup</b> — 平台抽象层，依赖 Config 已加载</item>
    ///   <item><b>CreateDirectories</b> — 确保 <c>data/</c> 子目录存在</item>
    /// </list>
    /// </remarks>
    public static IApplicationBuilder InitializeNesCore(this IApplicationBuilder app)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("YXS_NES_Blazor.Server.CoreInit");

        logger.LogInformation("开始 NES 核心初始化...");

        // 1. 初始化 Debuger（日志系统最先可用）
        var debuger = app.ApplicationServices.GetRequiredService<DebugerImpl>();
        Debuger.Setup(debuger);
        logger.LogInformation("① Debuger.Setup 完成 — 核心日志已桥接");

        // 2. 加载配置（Supporter 依赖 Config 已加载）
        var configService = app.ApplicationServices.GetRequiredService<IConfigurationService>();
        configService.LoadConfig();
        logger.LogInformation("② LoadConfig 完成 — 配置已就绪");

        // 3. 初始化 Supporter（平台抽象层，依赖 Config 已就绪）
        var supporter = app.ApplicationServices.GetRequiredService<SupporterImpl>();
        Supporter.Setup(supporter);
        logger.LogInformation("③ Supporter.Setup 完成 — 平台抽象层已就绪");

        // 4. 确保数据子目录存在
        var env = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>();
        var dataRoot = Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(Path.Combine(dataRoot, "roms"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "save"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "state"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "config"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "bios"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "users"));
        logger.LogInformation("④ 数据目录已就绪：{DataRoot}", dataRoot);

        // 5. 初始化 ROM 数据库（解析 RomDatabase 触发 Sqlite 建表）
        try
        {
            app.ApplicationServices.GetRequiredService<RomDatabase>();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "⑤ ROM 数据库初始化失败（应用将继续运行）");
        }

        // 6. 执行旧格式存档迁移（一次性操作，通过 .migrated_v2 标记文件控制）
        try
        {
            var saveStateService = app.ApplicationServices.GetRequiredService<ISaveStateService>();
            saveStateService.MigrateFromFlatFormat();
            logger.LogInformation("⑥ 存档迁移检查完成");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "⑥ 存档迁移失败（不影响正常使用）");
        }

        logger.LogInformation("NES 核心初始化完成");
        return app;
    }
}
