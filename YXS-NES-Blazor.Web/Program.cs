using Serilog;
using Serilog.Context;
using Serilog.Events;
using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Logging;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Web.Components;
using YXS_NES_Blazor.Server.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using YXS_NES_Blazor.Web.Services.Multiplayer;

var builder = WebApplication.CreateBuilder(args);

// === Serilog 配置（SQLite 集中存储） ===

// 捕获 Sink 内部错误（写入文件，便于排查静默失败）
var selfLogPath = Path.Combine(builder.Environment.ContentRootPath, "data", "logs", "serilog-selflog.log");
try { Directory.CreateDirectory(Path.GetDirectoryName(selfLogPath)!); } catch { }
Serilog.Debugging.SelfLog.Enable(msg =>
{
    try { File.AppendAllText(selfLogPath, $"[{DateTime.Now:O}] {msg}{Environment.NewLine}"); }
    catch { /* 无法写入 SelfLog 则放弃 */ }
});

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("YXS_NES_Blazor.Server.Impl.DebugerImpl", LogEventLevel.Warning)
    .Enrich.WithProperty("App", "YXS-NES")
    .Enrich.WithThreadId()
    .Enrich.With<NesLogEnricher>()
    .WriteTo.Sink(new SqliteLogSink(Path.Combine(builder.Environment.ContentRootPath, "data", "logs", "logs.db")))
#if DEBUG
    .WriteTo.Console(
        outputTemplate: "[{Level:u3}] [{LogCategory}] [{InstanceTag}] [{SourceContext}] {Message:lj}{NewLine}{Exception}",
        restrictedToMinimumLevel: LogEventLevel.Information)
#endif
    .CreateLogger();

builder.Host.UseSerilog();
builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);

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
    options.AddPolicy("emulator-connect", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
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

// 日志维护服务（分级清理、备份、健康检查）
var _logsDir = Path.Combine(builder.Environment.ContentRootPath, "data", "logs");
builder.Services.AddHostedService(sp =>
    new NesLogMaintenanceService(
        sp.GetRequiredService<ILogger<NesLogMaintenanceService>>(),
        _logsDir,
        sp.GetRequiredService<IConfiguration>()));

// Razor 组件
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// NES 核心初始化（必须在任何 NES 操作前执行）
app.InitializeNesCore();

// 管理员引导：读取 AdminUsers 配置，自动创建/提升为 Admin
var adminUsers = app.Configuration.GetSection("AdminUsers").Get<string[]>();
app.EnsureAdminUsers(adminUsers);

// HTTP 管道
// 注：HTTPS 由 nginx 反代或 Kestrel TLS 配置处理，应用层不强制重定向
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor,
    KnownNetworks = { new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Loopback, 8) }
});
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// 安全响应头中间件
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'self'";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next(context);
});

app.UseAntiforgery();

app.MapStaticAssets();

// SignalR Hub 路由
app.MapHub<EmulatorHub>("/hubs/emulator").RequireRateLimiting("emulator-connect");
app.MapHub<MultiplayerHub>("/hubs/multiplayer")
    .RequireAuthorization("Multiplayer")
    .RequireRateLimiting("multiplayer-connect");

// Razor 组件
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Lifetime.ApplicationStarted.Register(() =>
{
    try
    {
        var audit = app.Services.GetRequiredService<IAuditLogger>();
        audit.Write(new AuditEvent
        {
            EventType = "system.started",
            Category = AuditCategory.System,
            ActorUserName = "系统",
            ActorRole = "System",
            Detail = $"{{\"environment\":\"{app.Environment.EnvironmentName}\"}}"
        });
    }
    catch { /* 审计失败不影响启动 */ }
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        var audit = app.Services.GetRequiredService<IAuditLogger>();
        audit.Write(new AuditEvent
        {
            EventType = "system.stopping",
            Category = AuditCategory.System,
            ActorUserName = "系统",
            ActorRole = "System"
        });
    }
    catch { /* 审计失败不影响关闭 */ }
});

app.Run();
