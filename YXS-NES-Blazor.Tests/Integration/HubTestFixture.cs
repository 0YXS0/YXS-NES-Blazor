using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Logging.Audit;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Tests.Integration;

/// <summary>
/// §10 Hub 集成测试夹具。用 Host.CreateDefaultBuilder 构建最小 Kestrel 宿主，
/// 注入 FakeMultiplayerTicketService + FakeRoomService。
/// 监听端口使用 0（由操作系统分配），启动后从 <see cref="IServerAddressesFeature"/>
/// 回读实际地址，避免多个夹具并行时随机端口撞车（address already in use）。
/// </summary>
public sealed class HubTestFixture : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly FakeRoomService _fakeRoom = new();
    private readonly FakeMultiplayerTicketService _fakeTicket = new();

    /// <summary>宿主启动后回填的实际监听地址；为空表示尚未启动。</summary>
    private string _url = "";

    public HubTestFixture()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "yxs-hub-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);

        _host = Host.CreateDefaultBuilder()
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .ConfigureWebHost(web =>
            {
                web.UseKestrel();
                // 端口 0 = 交给操作系统分配，启动后从 IServerAddressesFeature 回读
                web.UseUrls("http://127.0.0.1:0");
                web.UseContentRoot(tempRoot);
                web.ConfigureServices(services =>
                {
                    // 认证：MultiplayerTicket scheme
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = MultiplayerAuthenticationHandler.AuthenticationScheme;
                    }).AddScheme<AuthenticationSchemeOptions, MultiplayerAuthenticationHandler>(
                        MultiplayerAuthenticationHandler.AuthenticationScheme, _ => { });

                    // 授权：Multiplayer policy
                    services.AddAuthorization(options =>
                    {
                        options.AddPolicy("Multiplayer", policy => policy
                            .AddAuthenticationSchemes(MultiplayerAuthenticationHandler.AuthenticationScheme)
                            .RequireAuthenticatedUser());
                    });

                    // 替换为 Fake 实现
                    services.AddSingleton<IMultiplayerTicketService>(_fakeTicket);
                    services.AddSingleton<IRoomService>(_fakeRoom);
        services.AddSingleton<IAuditLogger>(NullAuditLogger.Instance);
                    services.AddSingleton<ISaveStateService>(new FakeSaveStateService());

                    // SignalR + MessagePack + 限速 Filter
                    services.AddSignalR(options =>
                    {
                        options.AddFilter<MultiplayerHubFilter>();
                    }).AddMessagePackProtocol();
                    services.AddSingleton<MultiplayerHubFilter>();
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapHub<MultiplayerHub>("/hubs/multiplayer")
                            .RequireAuthorization("Multiplayer");
                    });
                });
            })
            .Build();
    }

    /// <summary>宿主实际监听地址；未启动时访问会抛错，避免拿到无效 URL。</summary>
    public string Url => string.IsNullOrEmpty(_url)
        ? throw new InvalidOperationException("请先 await StartAsync()，再使用 Url / CreateConnection()。")
        : _url;

    public FakeRoomService RoomService => _fakeRoom;

    /// <summary>启动宿主并从 <see cref="IServerAddressesFeature"/> 解析实际监听端口（幂等）。</summary>
    public async Task StartAsync()
    {
        if (!string.IsNullOrEmpty(_url)) return;

        await _host.StartAsync();

        var addresses = _host.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault()
            ?? throw new InvalidOperationException("测试宿主未报告监听地址。");

        _url = address.TrimEnd('/');
    }

    /// <summary>
    /// 创建已认证的 SignalR 客户端连接。
    /// 票据 = "{userId}|{userName}"
    /// </summary>
    public HubConnection CreateConnection(string userId = "testuser", string userName = "TestUser")
    {
        var ticket = _fakeTicket.Issue(userId, userName);
        var hubUrl = $"{Url}/hubs/multiplayer?access_token={Uri.EscapeDataString(ticket)}";

        var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
            })
            .Build();

        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        try { await _host.StopAsync(); }
        catch { }
        _host.Dispose();
    }

    private sealed class FakeSaveStateService : ISaveStateService
    {
        public void SaveToSlot(string userName, string romId, int slotIndex, byte[] stateData,
            string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0) { }
        public byte[]? LoadFromSlot(string userName, string romId, int slotIndex) => null;
        public void DeleteSlot(string userName, string romId, int slotIndex) { }
        public List<SaveSlotInfo> GetSlotsForRom(string userName, string romId) => [];
        public byte[]? ExportSlot(string userName, string romId, int slotIndex) => null;
        public void ImportSlot(string userName, string romId, int slotIndex, byte[] data) { }
        public void SaveSRAM(string userName, string romName, byte[] sramData) { }
        public byte[]? LoadSRAM(string userName, string romName) => null;
        public void SaveDISK(string userName, string romName, byte[] diskData) { }
        public void MigrateFromFlatFormat() { }
        public void DeleteUserStates(string userName) { }
        public void DeleteUserSram(string userName) { }
    }
}
