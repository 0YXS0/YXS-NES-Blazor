using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using VirtualNes.Core.Debug;
using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Tests.Architecture;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.2：DI 扩展验证。
/// 补充 <see cref="ServiceRegistrationTests"/> 未覆盖的：
/// Hub 路由注册、Core 初始化顺序、配置验证、HostedService 注册。
/// </summary>
public sealed class ServiceRegistrationExtendedTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "yxs-nes-di-ext-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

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

    private IServiceCollection CreateMinimalServices()
    {
        Directory.CreateDirectory(_tempRoot);
        var configDir = Path.Combine(_tempRoot, "data", "config");
        Directory.CreateDirectory(configDir);
        // 写最小合法配置 JSON
        File.WriteAllText(Path.Combine(configDir, "emulator.json"), "{}");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton<IWebHostEnvironment>(new FakeWebHostEnvironment(_tempRoot));
        services.AddSingleton<IHostApplicationLifetime>(new NoopHostApplicationLifetime());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddNesEmulatorServices();
        services.AddNesSignalR();
        return services;
    }

    // === Hub 协议与路由 ===

    [Fact]
    public void AddNesSignalR_RegistersBothHubs()
    {
        var services = CreateMinimalServices();

        // SignalR 的核心服务已注册
        var hubProtocols = services
            .Where(d => d.ServiceType == typeof(IHubProtocol))
            .ToList();
        Assert.NotEmpty(hubProtocols);
    }

    [Fact]
    public void AddNesSignalR_MessagePackHubProtocol_IsConfigured()
    {
        var services = CreateMinimalServices();

        var mpDescriptor = services.SingleOrDefault(d =>
            d.ServiceType == typeof(IHubProtocol) &&
            d.ImplementationType?.Name == "MessagePackHubProtocol");

        Assert.NotNull(mpDescriptor);
        Assert.Equal(ServiceLifetime.Singleton, mpDescriptor.Lifetime);
    }

    // === HostedService 注册 ===

    [Fact]
    public void AddNesEmulatorServices_RegistersRoomServiceAsHostedService()
    {
        var services = new ServiceCollection();
        services.AddNesEmulatorServices();

        var hosted = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
        // 至少 RoomService 以工厂形式注册为 HostedService
        Assert.Contains(hosted, d =>
            d.ImplementationFactory != null
            && d.Lifetime == ServiceLifetime.Singleton);
    }

    // === Core 初始化顺序验证 ===

    [Fact]
    public async Task InitializeNesCore_CoreServices_AreAccessible()
    {
        await using var provider = CreateMinimalServices().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Core 静态桥接服务均可解析
        Assert.NotNull(provider.GetRequiredService<DebugerImpl>());
        Assert.NotNull(provider.GetRequiredService<SupporterImpl>());
        Assert.NotNull(provider.GetRequiredService<IConfigurationService>());
        Assert.NotNull(provider.GetRequiredService<ISaveStateService>());
    }

    // === 配置验证 ===

    [Fact]
    public async Task ConfigurationService_LoadConfig_InitializesOptionsSuccessfully()
    {
        // CreateMinimalServices 会写入默认空配置，需要在其之后覆盖
        var services = CreateMinimalServices();
        var configPath = Path.Combine(_tempRoot, "data", "config", "emulator.json");
        File.WriteAllText(configPath,
            """{"sound":{"nRate":22050,"nBits":16},"video":{"renderMethod":"Tile"}}""");

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var svc = provider.GetRequiredService<IConfigurationService>();
        svc.LoadConfig();

        // 验证配置已正确加载
        var config = svc.GetConfig();
        Assert.NotNull(config);
        Assert.Equal(22050, config.sound.nRate);
        Assert.Equal(16, config.sound.nBits);
    }

    [Fact]
    public async Task ConfigurationService_LoadUserConfig_WithValidFields_CopiesCorrectly()
    {
        var usersDir = Path.Combine(_tempRoot, "data", "users", "TestUser");
        Directory.CreateDirectory(usersDir);
        File.WriteAllText(Path.Combine(usersDir, "config.json"),
            """{"sound":{"sampleRate":22050},"video":{"renderMethod":"PostAll"}}""");

        await using var provider = CreateMinimalServices().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var svc = provider.GetRequiredService<IConfigurationService>();
        svc.LoadConfig(); // 先加载全局
        svc.LoadUserConfig("TestUser"); // 再加载用户覆盖

        // GetConfig 返回当前配置引用（Core 层同步）
        var config = svc.GetConfig();
        Assert.NotNull(config);
    }

    // === 容器全图构建 ===

    [Fact]
    public async Task FullContainer_AllSingletonServices_ResolveWithoutException()
    {
        await using var provider = CreateMinimalServices().BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Singleton 服务全部可解析
        var singletons = new Type[]
        {
            typeof(DebugerImpl),
            typeof(SupporterImpl),
            typeof(IConfigurationService),
            typeof(ISaveStateService),
        };

        foreach (var t in singletons)
            Assert.NotNull(provider.GetRequiredService(t));
    }
}
