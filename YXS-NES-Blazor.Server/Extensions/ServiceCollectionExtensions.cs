using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YXS_NES_Blazor.Server.Data;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Services;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.Logging;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Security;

namespace YXS_NES_Blazor.Server.Extensions;

/// <summary>
/// NES 模拟器服务 DI 注册扩展。
/// 按依赖顺序注册所有 Impl 桥接类、业务服务接口、后台托管服务。
/// </summary>
/// <remarks>
/// <para>NES 管道服务（NESHostService / InputPolling / Audio / FrameTimer 等）
/// 注册为 <b>Scoped</b>（每个 Blazor 电路/标签页独立实例），其他共享服务
/// （Configuration / RomStorage / SaveState / Debuger）保持 Singleton。</para>
/// </remarks>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册所有已实现的 NES 模拟器相关服务。
    /// </summary>
    public static IServiceCollection AddNesEmulatorServices(this IServiceCollection services)
    {
        // === 共享服务（Singleton：所有电路共用） ===
        services.TryAddSingleton(TimeProvider.System); // 票据时效/后台循环等时间依赖统一走 TimeProvider，测试可替换
        services.AddSingleton<DebugerImpl>();
        services.AddSingleton<SupporterImpl>();
        // ISupporterImpl 与 SupporterImpl 同实例——NESHostService/NESRunner 依赖接口，测试可用内存 Fake 替换
        services.AddSingleton<VirtualNes.Core.ISupporterImpl>(sp => sp.GetRequiredService<SupporterImpl>());
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<RomStorageService>();
        services.AddSingleton<IRomStorageService>(sp => sp.GetRequiredService<RomStorageService>());

        services.AddSingleton<ISaveStateService, SaveStateService>();
        services.AddSingleton<CookieSigner>();
        services.AddSingleton<IMultiplayerTicketService, MultiplayerTicketService>();
        services.AddSingleton<MultiplayerHubFilter>();

        // === ROM 数据库（Singleton：全局共享一个 SQLite 连接池） ===
        services.AddSingleton<RomDatabase>();

        // === 日志查询服务（Singleton：只读 SQLite 连接，WAL 模式不阻塞写入） ===
        services.AddSingleton<LogQueryService>(sp =>
        {
            var env = sp.GetRequiredService<IWebHostEnvironment>();
            return new LogQueryService(env.ContentRootPath);
        });

        // === 审计日志（Singleton：业务事件写入 + 只读查询） ===
        services.AddSingleton<IAuditLogger>(sp =>
        {
            var env = sp.GetRequiredService<IWebHostEnvironment>();
            var logger = sp.GetRequiredService<ILogger<AuditLogStore>>();
            return new AuditLogStore(env.ContentRootPath, logger);
        });
        services.AddSingleton(sp =>
        {
            var env = sp.GetRequiredService<IWebHostEnvironment>();
            return new AuditQueryService(env.ContentRootPath);
        });

        // === 联机服务（Singleton：跨房间共享） ===
        services.AddSingleton<INESInstanceManager, NESInstanceManager>();
        services.AddSingleton<RoomService>();
        services.AddSingleton<IRoomService>(sp => sp.GetRequiredService<RoomService>());
        services.AddHostedService(sp => sp.GetRequiredService<RoomService>());

        // === NES 管道服务（Scoped：每个浏览器标签页独立实例） ===
        // WebSoundDataBuffer 不再注册 DI → 由 NESRunner 内部创建，通过 INESHostService.SoundBuffer 暴露

        services.AddScoped<IInputPollingService, InputPollingService>();
        services.AddScoped<INESHostService, NESHostService>();

        // AudioService 从 INESHostService.SoundBuffer 获取音频缓冲引用
        services.AddScoped<IAudioService>(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<AudioService>>();
            var nesHost = sp.GetRequiredService<INESHostService>();
            return new AudioService(logger, nesHost);
        });

        // 用户服务（Scoped，每电路独立用户状态）
        services.AddScoped<UserService>();

        // 帧循环/音频/自动存档（Scoped，由 Emulator.razor 组件生命周期管理）
        services.AddScoped<FrameTimerService>();
    services.AddScoped<EmulatorUiState>();
        services.AddScoped<AudioLoopService>();
        services.AddScoped<AutoSaveService>();

        return services;
    }

    /// <summary>
    /// 注册 NES SignalR 服务。
    /// </summary>
    public static IServiceCollection AddNesSignalR(this IServiceCollection services)
    {
        var signalR = services.AddSignalR(options =>
        {
            options.MaximumReceiveMessageSize = 8 * 1024 * 1024; // 房主上传即时存档上限 8 MiB
            options.MaximumParallelInvocationsPerClient = 1;
            options.AddFilter<MultiplayerHubFilter>();
        });

        // 二进制序列化，避免 byte[] 的 Base64 膨胀（+33% 体积 + CPU 编解码）
        signalR.AddMessagePackProtocol();

        // ★ 输入与重操作解耦：全局默认「每客户端同时 1 个 hub 调用」时，
        //    8MiB 存档上传 / 读档 / 房主重操作执行期间，后续 SendInput 与 Ping
        //    会被串行阻塞，表现为输入冻结。仅对联机与单机 Hub 放宽到 2，
        //    不改动 Blazor 电路自身的调度与全局默认值。
        signalR.AddHubOptions<MultiplayerHub>(o => o.MaximumParallelInvocationsPerClient = 2);
        signalR.AddHubOptions<EmulatorHub>(o => o.MaximumParallelInvocationsPerClient = 2);

        return services;
    }
}
