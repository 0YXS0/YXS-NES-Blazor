using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Extensions;

/// <summary>
/// NES 模拟器服务 DI 注册扩展。
/// 按依赖顺序注册所有 Impl 桥接类、业务服务接口、后台托管服务。
/// </summary>
/// <remarks>
/// 注册顺序严格遵循依赖关系：
/// <list type="number">
///   <item><b>Impl 桥接</b> — WebSoundDataBuffer（无依赖）→ SupporterImpl（依赖 SaveState/Config/RomStorage/Input）→ DebugerImpl（无依赖）</item>
///   <item><b>业务服务</b> — ConfigurationService → RomStorageService → SaveStateService → AudioService → InputPollingService → NESHostService</item>
///   <item><b>后台服务</b> — FrameTimerService → AudioLoopService → AutoSaveService</item>
/// </list>
/// <para>
/// 阶段四（联机）将追加：IRoomService / NESInstanceManager / MultiplayerHub。
/// 阶段五（高级功能）将追加：ICheatService。
/// </para>
/// </remarks>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册所有已实现的 NES 模拟器相关服务。
    /// 未实现的服务（ICheatService / IRoomService / NESInstanceManager）以注释 TODO 预留。
    /// </summary>
    public static IServiceCollection AddNesEmulatorServices(this IServiceCollection services)
    {
        // === 阶段一：Impl 桥接类（无接口，直接注册具体类型） ===
        services.AddSingleton<WebSoundDataBuffer>();
        services.AddSingleton<SupporterImpl>();
        services.AddSingleton<DebugerImpl>();

        // === 阶段一/二：业务服务（接口 → 实现） ===
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<IRomStorageService, RomStorageService>();
        services.AddSingleton<ISaveStateService, SaveStateService>();
        services.AddSingleton<IAudioService, AudioService>();
        services.AddSingleton<IInputPollingService, InputPollingService>();
        services.AddSingleton<INESHostService, NESHostService>();

        // TODO(阶段四/五)：以下服务尚未实现
        // services.AddSingleton<ICheatService, CheatService>();
        // services.AddSingleton<IRoomService, RoomService>();
        // services.AddSingleton<NESInstanceManager>();

        // === 阶段二：后台托管服务（IHostedService） ===
        services.AddHostedService<FrameTimerService>();
        // AudioLoopService 同时注册为自身类型（供 Blazor 页面订阅 OnAudioData 事件）
        services.AddSingleton<AudioLoopService>();
        services.AddHostedService(sp => sp.GetRequiredService<AudioLoopService>());
        services.AddHostedService<AutoSaveService>();

        return services;
    }

    /// <summary>
    /// 注册 NES SignalR 服务。
    /// </summary>
    public static IServiceCollection AddNesSignalR(this IServiceCollection services)
    {
        services.AddSignalR();
        return services;
    }
}
