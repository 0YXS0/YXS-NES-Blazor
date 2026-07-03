using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// 文件日志（写入 data/logs/ 目录，按日期轮转）
builder.Logging.AddFileLogger(builder.Environment);

// Server 层服务注册
builder.Services.AddNesEmulatorServices( );
builder.Services.AddNesSignalR( );

// Razor 组件
builder.Services.AddRazorComponents( )
    .AddInteractiveServerComponents( );

var app = builder.Build( );

// NES 核心初始化（必须在任何 NES 操作前执行）
app.InitializeNesCore( );

// HTTP 管道
if(!app.Environment.IsDevelopment( ))
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery( );

app.MapStaticAssets( );

// SignalR Hub 路由
app.MapHub<EmulatorHub>("/hubs/emulator");

// Razor 组件
app.MapRazorComponents<App>( )
    .AddInteractiveServerRenderMode( );

app.Run( );
