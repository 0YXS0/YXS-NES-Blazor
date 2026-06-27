using Microsoft.Extensions.DependencyInjection;

namespace YXS_NES_Blazor.Server.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册所有 NES 模拟器相关服务（待 Server 层实现后启用）
    /// </summary>
    public static IServiceCollection AddNesEmulatorServices(this IServiceCollection services)
    {
        // TODO: 阶段一实现时注册实际服务
        // services.AddSingleton<WebSoundDataBuffer>();
        // services.AddSingleton<SupporterImpl>();
        // services.AddSingleton<DebugerImpl>();
        // services.AddSingleton<INESHostService, NESHostService>();
        // services.AddSingleton<IConfigurationService, ConfigurationService>();
        // services.AddSingleton<IRomStorageService, RomStorageService>();
        // services.AddSingleton<ISaveStateService, SaveStateService>();
        // services.AddSingleton<IAudioService, AudioService>();
        // services.AddSingleton<ICheatService, CheatService>();
        // services.AddSingleton<IRoomService, RoomService>();
        // services.AddHostedService<FrameTimerService>();
        // services.AddHostedService<AudioLoopService>();

        return services;
    }

    public static IServiceCollection AddNesSignalR(this IServiceCollection services)
    {
        services.AddSignalR();
        return services;
    }
}
