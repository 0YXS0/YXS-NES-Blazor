using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.Room;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Tests.Integration;

/// <summary>
/// §10 Hub 集成测试夹具。用 Host.CreateDefaultBuilder 构建最小 Kestrel 宿主，
/// 注入 FakeMultiplayerTicketService + FakeRoomService，随机端口防冲突。
/// </summary>
public sealed class HubTestFixture : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly int _port;
    private readonly FakeRoomService _fakeRoom = new();
    private readonly FakeMultiplayerTicketService _fakeTicket = new();

    public HubTestFixture()
    {
        _port = 5000 + Math.Abs(Guid.NewGuid().GetHashCode()) % 1000;
        var tempRoot = Path.Combine(Path.GetTempPath(), "yxs-hub-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);

        _host = Host.CreateDefaultBuilder()
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .ConfigureWebHost(web =>
            {
                web.UseKestrel();
                web.UseUrls($"http://127.0.0.1:{_port}");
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

    public string Url => $"http://127.0.0.1:{_port}";
    public FakeRoomService RoomService => _fakeRoom;

    public async Task StartAsync() => await _host.StartAsync();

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
        public void SaveRoomState(string roomId, string romId, byte[] stateData) { }
        public byte[]? LoadRoomState(string roomId, string romId) => null;
        public void DeleteRoomState(string roomId) { }
        public void MigrateRoomSavesToUser(string roomId, string romId, string userName) { }
        public void DeleteUserStates(string userName) { }
        public void DeleteUserSram(string userName) { }
    }
}
