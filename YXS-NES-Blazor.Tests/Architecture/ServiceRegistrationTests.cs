using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Data;

namespace YXS_NES_Blazor.Tests.Architecture;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.1：DI 注册与生命周期契约。
/// 以 ValidateOnBuild + ValidateScopes 构建 AddNesEmulatorServices / AddNesSignalR 容器；
/// 磁盘副作用通过指向唯一临时目录的 Fake IWebHostEnvironment 隔离，
/// 不创建真实 ROM、不监听端口、不写入仓库 data。
/// </summary>
public sealed class ServiceRegistrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "yxs-nes-di-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // === 最小 Fake：只为满足构造依赖，不引入 WebApplicationFactory ===

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public FakeWebHostEnvironment(string contentRoot) => ContentRootPath = contentRoot;

        public string ApplicationName { get; set; } = "YXS-NES-Blazor.Tests";
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class NoopHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private IServiceCollection CreateServiceCollection()
    {
        Directory.CreateDirectory(_tempRoot);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics(); // SignalR/HttpConnections 指标依赖 IMeterFactory
        services.AddSingleton<IWebHostEnvironment>(new FakeWebHostEnvironment(_tempRoot));
        services.AddSingleton<IHostApplicationLifetime>(new NoopHostApplicationLifetime());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddNesEmulatorServices();
        services.AddNesSignalR();
        return services;
    }

    // === 描述符契约：设计表中的关键生命周期 ===

    [Theory]
    // Singleton：静态 Core 依赖或全局共享
    [InlineData(typeof(DebugerImpl), ServiceLifetime.Singleton)]
    [InlineData(typeof(SupporterImpl), ServiceLifetime.Singleton)]
    [InlineData(typeof(IConfigurationService), ServiceLifetime.Singleton)]
    [InlineData(typeof(IRomStorageService), ServiceLifetime.Singleton)]
    [InlineData(typeof(ISaveStateService), ServiceLifetime.Singleton)]
    [InlineData(typeof(INESInstanceManager), ServiceLifetime.Singleton)]
    [InlineData(typeof(IRoomService), ServiceLifetime.Singleton)]
    [InlineData(typeof(RoomService), ServiceLifetime.Singleton)]
    [InlineData(typeof(IMultiplayerTicketService), ServiceLifetime.Singleton)]
    [InlineData(typeof(CookieSigner), ServiceLifetime.Singleton)]
    [InlineData(typeof(MultiplayerHubFilter), ServiceLifetime.Singleton)]
    [InlineData(typeof(TimeProvider), ServiceLifetime.Singleton)]
    [InlineData(typeof(RomDatabase), ServiceLifetime.Singleton)]
    [InlineData(typeof(RomStorageService), ServiceLifetime.Singleton)]
    // Scoped：每个浏览器标签页独立 NES 实例和配置
    [InlineData(typeof(INESHostService), ServiceLifetime.Scoped)]
    [InlineData(typeof(IInputPollingService), ServiceLifetime.Scoped)]
    [InlineData(typeof(IAudioService), ServiceLifetime.Scoped)]
    [InlineData(typeof(UserService), ServiceLifetime.Scoped)]
    [InlineData(typeof(FrameTimerService), ServiceLifetime.Scoped)]
    [InlineData(typeof(EmulatorUiState), ServiceLifetime.Scoped)]
    [InlineData(typeof(IAuditLogger), ServiceLifetime.Singleton)]
    [InlineData(typeof(AuditQueryService), ServiceLifetime.Singleton)]
    [InlineData(typeof(AudioLoopService), ServiceLifetime.Scoped)]
    [InlineData(typeof(AutoSaveService), ServiceLifetime.Scoped)]
    public void AddNesEmulatorServices_RegistersExpectedLifetime(Type serviceType, ServiceLifetime lifetime)
    {
        var services = new ServiceCollection();
        services.AddNesEmulatorServices();

        var descriptor = Assert.Single(services, d => d.ServiceType == serviceType);
        Assert.Equal(lifetime, descriptor.Lifetime);
    }

    [Fact]
    public void AddNesEmulatorServices_RegistersRoomServiceAsHostedService()
    {
        var services = new ServiceCollection();
        services.AddNesEmulatorServices();

        // RoomService 以工厂形式注册为 IHostedService
        var hostedServices = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
        Assert.NotEmpty(hostedServices);
        Assert.Contains(hostedServices, d => d.ImplementationFactory != null); // RoomService
    }

    [Fact]
    public void AddNesEmulatorServices_DoesNotRegisterRemovedServices()
    {
        var services = new ServiceCollection();
        services.AddNesEmulatorServices();

        // RomFolderScannerHostedService 不应被注册
        var hostedServices = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
        Assert.DoesNotContain(hostedServices,
            d => d.ImplementationType?.Name == "RomFolderScannerHostedService");

        // IRomStorageService 不应包含 StartMonitoring / StopMonitoring 方法
        var romMethods = typeof(IRomStorageService).GetMethods()
            .Select(m => m.Name).ToList();
        Assert.DoesNotContain("StartMonitoringAsync", romMethods);
        Assert.DoesNotContain("StopMonitoringAsync", romMethods);
    }

    [Fact]
    public void AddNesSignalR_RegistersSignalRWithMessagePackProtocol()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostApplicationLifetime>(new NoopHostApplicationLifetime());
        services.AddNesEmulatorServices();
        services.AddNesSignalR();

        // MessagePack Hub 协议以 IHubProtocol 形式注册
        Assert.Contains(services, d =>
            d.ServiceType.Name == "IHubProtocol"
            && d.ImplementationType?.Name == "MessagePackHubProtocol");
    }

    [Fact]
    public void AddNesSignalR_GameHubsAllowTwoParallelInvocations()
    {
        // 回归：避免 8MiB 存档上传/读档期间 SendInput 被单个 hub 调用槽位阻塞。
        // 仅放宽两个业务 Hub，Blazor 电路与全局默认保持 1。
        var services = CreateServiceCollection();
        using var provider = services.BuildServiceProvider();

        Assert.Equal(2, provider.GetRequiredService<IOptions<HubOptions<MultiplayerHub>>>()
            .Value.MaximumParallelInvocationsPerClient);
        Assert.Equal(2, provider.GetRequiredService<IOptions<HubOptions<EmulatorHub>>>()
            .Value.MaximumParallelInvocationsPerClient);
        Assert.Equal(1, provider.GetRequiredService<IOptions<HubOptions>>()
            .Value.MaximumParallelInvocationsPerClient);
    }

    // === 容器构建：ValidateOnBuild + ValidateScopes 全图校验 ===

    [Fact]
    public async Task Container_BuildsWithValidateOnBuildAndValidateScopes()
    {
        // RoomService 仅实现 IAsyncDisposable，容器必须异步释放
        await using var provider = CreateServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // 根容器可解析全局共享服务
        Assert.NotNull(provider.GetRequiredService<IConfigurationService>());
        Assert.NotNull(provider.GetRequiredService<IRoomService>());
        Assert.NotNull(provider.GetRequiredService<IMultiplayerTicketService>());
        Assert.NotNull(provider.GetRequiredService<RomDatabase>());
        Assert.NotNull(provider.GetRequiredService<RomStorageService>());
    }

    [Fact]
    public async Task ScopedNesPipelineServices_AreIsolatedPerScope()
    {
        await using var provider = CreateServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope1 = provider.CreateScope();
        using var scope2 = provider.CreateScope();

        var scopedTypes = new[]
        {
            typeof(INESHostService),
            typeof(UserService),
            typeof(FrameTimerService),
            typeof(AudioLoopService),
            typeof(AutoSaveService)
        };

        foreach (var type in scopedTypes)
        {
            var first = scope1.ServiceProvider.GetRequiredService(type);
            var firstAgain = scope1.ServiceProvider.GetRequiredService(type);
            var second = scope2.ServiceProvider.GetRequiredService(type);

            Assert.Same(first, firstAgain);   // 同一 Scope 内为同一实例
            Assert.NotSame(first, second);    // 两个 Scope（两个标签页）实例隔离
        }

        // 对照：Singleton 服务跨 Scope 共享
        Assert.Same(
            scope1.ServiceProvider.GetRequiredService<IConfigurationService>(),
            scope2.ServiceProvider.GetRequiredService<IConfigurationService>());
    }

    [Fact]
    public async Task ScopedServices_CannotBeResolvedFromRootWhenScopesValidated()
    {
        await using var provider = CreateServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // ValidateScopes 下从根容器解析 Scoped 服务必须失败（防止单例俘获）
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<UserService>());
    }
}
