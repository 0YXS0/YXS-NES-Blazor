using YXS_NES_Blazor.Server.Extensions;
using YXS_NES_Blazor.Web;
using YXS_NES_Blazor.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// Server 层服务注册 — 当前使用 Stub 实现，后续替换为真实服务
// TODO: Server 层实现后，删除 StubServices.cs 并取消 AddNesEmulatorServices() 中的注释
builder.Services.AddNesEmulatorServices();
builder.Services.AddNesSignalR();
builder.Services.AddStubNesServices(); // Stub: 在 Server 层实现前提供临时服务

// Razor 组件
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// HTTP 管道
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();

// Razor 组件
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
