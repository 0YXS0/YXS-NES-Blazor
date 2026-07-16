using Serilog;
using Serilog.Context;
using Serilog.Events;
using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Logging;
using YXS_NES_Blazor.Web.Components;
using YXS_NES_Blazor.Server.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using YXS_NES_Blazor.Web.Services.Multiplayer;

var builder = WebApplication.CreateBuilder(args);

// === Serilog 配置（替换原先的 AddFileLogger） ===
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("YXS_NES_Blazor.Server.Impl.DebugerImpl", LogEventLevel.Warning)
    .Enrich.WithProperty("App", "YXS-NES")
    .Enrich.WithThreadId()
    .Enrich.With(new ShortSourceContextEnricher())
    .WriteTo.Async(a => a.File(
        Path.Combine(builder.Environment.ContentRootPath, "data/logs/nes-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 7,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{InstanceTag}] [{ThreadId}] [{SourceContext}] {Message:lj}{NewLine}{Exception}"),
        bufferSize: 1000)
    .WriteTo.Logger(lc => lc
        .MinimumLevel.Warning()
        .WriteTo.Async(a => a.File(
            Path.Combine(builder.Environment.ContentRootPath, "data/logs/nes-error-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{InstanceTag}] [{ThreadId}] [{SourceContext}] {Message:lj}{NewLine}{Exception}"),
            bufferSize: 1000))
    .WriteTo.Map("InstanceTag", "default", (instanceTag, wt) =>
    {
        var logsDir = Path.Combine(builder.Environment.ContentRootPath, "data/logs");
        if (instanceTag != null && instanceTag.StartsWith("Room "))
        {
            var roomId = instanceTag[5..];
            wt.File(Path.Combine(logsDir, "rooms", roomId, "nes-.log"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}");
        }
        else if (instanceTag != null && instanceTag.StartsWith("Single "))
        {
            var instanceId = instanceTag[7..];
            wt.File(Path.Combine(logsDir, "single", instanceId, "nes-.log"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 3,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}");
        }
    })
    .WriteTo.Async(a => a.Console(
        outputTemplate: "[{Level:u3}] [{InstanceTag}] [{SourceContext}] {Message:lj}{NewLine}{Exception}",
        restrictedToMinimumLevel: LogEventLevel.Information))
    .CreateLogger();

builder.Host.UseSerilog();

// Data Protection 密钥持久化到部署数据目录，避免重启后身份票据全部失效。
builder.Services.AddDataProtection()
    .SetApplicationName("YXS-NES-Blazor")
    .PersistKeysToFileSystem(new DirectoryInfo(
        Path.Combine(builder.Environment.ContentRootPath, "data", "keys")));

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = MultiplayerAuthenticationHandler.AuthenticationScheme;
    options.DefaultChallengeScheme = MultiplayerAuthenticationHandler.AuthenticationScheme;
}).AddScheme<AuthenticationSchemeOptions, MultiplayerAuthenticationHandler>(
    MultiplayerAuthenticationHandler.AuthenticationScheme, _ => { });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Multiplayer", policy => policy
        .AddAuthenticationSchemes(MultiplayerAuthenticationHandler.AuthenticationScheme)
        .RequireAuthenticatedUser());
});

builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("multiplayer-connect", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

// HttpContext 访问（MainLayout Cookie 读取）
builder.Services.AddHttpContextAccessor();

// Server 层服务注册
builder.Services.AddNesEmulatorServices();
builder.Services.AddNesSignalR();
builder.Services.AddScoped<IMultiplayerClientService, MultiplayerClientService>();

// 日志目录清理
builder.Services.AddHostedService<LogCleanupHostedService>();

// Razor 组件
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// NES 核心初始化（必须在任何 NES 操作前执行）
app.InitializeNesCore();

// HTTP 管道
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();

// SignalR Hub 路由
app.MapHub<EmulatorHub>("/hubs/emulator");
app.MapHub<MultiplayerHub>("/hubs/multiplayer")
    .RequireAuthorization("Multiplayer")
    .RequireRateLimiting("multiplayer-connect");

// Razor 组件
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
