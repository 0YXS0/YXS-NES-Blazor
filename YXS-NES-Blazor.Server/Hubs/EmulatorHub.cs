using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Services.Profile;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Hubs;

/// <summary>
/// 单机模拟器 SignalR Hub。
/// 路由：<c>/hubs/emulator</c>
/// 处理客户端与服务端之间的实时通信：输入上传、帧/音频推送、模拟器控制命令。
/// </summary>
/// <remarks>
/// 服务端方法（客户端调用）：LoadRom / SendInput / Pause / Resume / Reset / SoftReset
/// / RequestSaveState / LoadSaveState / SetSpeed / RequestFrame
/// </remarks>
public class EmulatorHub : Hub<IEmulatorClient>
{
    private readonly INESHostService _nesHost;
    private readonly IRomStorageService _romStorage;
    private readonly ISaveStateService _saveStateService;
    private readonly IConfigurationService _configService;
    private readonly IInputPollingService _inputPolling;
    private readonly UserService _userService;
    private readonly ILogger<EmulatorHub> _logger;

    public EmulatorHub(
        INESHostService nesHost,
        IRomStorageService romStorage,
        ISaveStateService saveStateService,
        IConfigurationService configService,
        IInputPollingService inputPolling,
        UserService userService,
        ILogger<EmulatorHub> logger)
    {
        _nesHost = nesHost;
        _romStorage = romStorage;
        _saveStateService = saveStateService;
        _configService = configService;
        _inputPolling = inputPolling;
        _userService = userService;
        _logger = logger;
    }

    /// <summary>
    /// 加载 ROM 并通知客户端 ROM 信息。
    /// </summary>
    public async Task LoadRom(string romId)
    {
        _logger.LogInformation("收到 LoadRom 请求：{RomId}，连接：{ConnectionId}", romId, Context.ConnectionId);

        var success = await _nesHost.LoadRomAsync(romId).ConfigureAwait(false);

        if (success)
        {
            var info = _nesHost.CurrentRomInfo;
            if (info != null)
                await Clients.Caller.RomLoaded(info).ConfigureAwait(false);
        }
        else
        {
            await Clients.Caller.Error($"ROM 加载失败：{romId}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 接收客户端输入并将按钮标志写入 InputPollingService。
    /// </summary>
    public Task SendInput(GameInputPayload payload)
    {
        _inputPolling.SetInput(Context.ConnectionId, payload.PlayerIndex, payload.ButtonFlags);
        return Task.CompletedTask;
    }

    /// <summary>暂停模拟</summary>
    public Task Pause()
    {
        _nesHost.Pause();
        return Task.CompletedTask;
    }

    /// <summary>恢复模拟</summary>
    public Task Resume()
    {
        _nesHost.Resume();
        return Task.CompletedTask;
    }

    /// <summary>硬件复位</summary>
    public Task Reset()
    {
        _nesHost.Reset();
        return Task.CompletedTask;
    }

    /// <summary>软件复位</summary>
    public Task SoftReset()
    {
        _nesHost.SoftReset();
        return Task.CompletedTask;
    }

    /// <summary>请求即时存档。获取当前 NES 状态并持久化到指定槽位。</summary>
    public async Task RequestSaveState(int slot)
    {
        var romId = _nesHost.CurrentRomId;
        if (string.IsNullOrEmpty(romId))
        {
            await Clients.Caller.Error("无法获取当前 ROM ID").ConfigureAwait(false);
            return;
        }

        var stateData = _nesHost.GetSaveState();
        if (stateData == null || stateData.Length == 0)
        {
            await Clients.Caller.Error("无法获取存档状态").ConfigureAwait(false);
            return;
        }

        var userName = _userService.CurrentUserName;
        _saveStateService.SaveToSlot(userName, romId, slot, stateData, frameCount: _nesHost.FrameCount);
        await Clients.Caller.StateLoaded(stateData).ConfigureAwait(false);

        _logger.LogDebug(
            "即时存档完成 Slot#{Slot}：User={User}，RomId={RomId}，Size={Size}KB",
            slot, userName, romId, stateData.Length / 1024);
    }

    /// <summary>请求加载即时存档。从指定槽位读取状态并恢复到 NES 实例。</summary>
    public async Task LoadSaveState(int slot)
    {
        var romId = _nesHost.CurrentRomId;
        if (string.IsNullOrEmpty(romId))
        {
            await Clients.Caller.Error("无法获取当前 ROM ID").ConfigureAwait(false);
            return;
        }

        var userName = _userService.CurrentUserName;
        var stateData = _saveStateService.LoadFromSlot(userName, romId, slot);
        if (stateData == null || stateData.Length == 0)
        {
            await Clients.Caller.Error($"槽位 {slot} 没有存档数据").ConfigureAwait(false);
            return;
        }

        _nesHost.LoadSaveState(stateData);
        await Clients.Caller.StateLoaded(stateData).ConfigureAwait(false);

        _logger.LogDebug(
            "即时读档完成 Slot#{Slot}：User={User}，RomId={RomId}，Size={Size}KB",
            slot, userName, romId, stateData.Length / 1024);
    }

    /// <summary>设置模拟速度倍率</summary>
    public Task SetSpeed(double multiplier)
    {
        _nesHost.SetSpeedMultiplier(multiplier);
        return Task.CompletedTask;
    }

    /// <summary>手动请求单帧步进（暂停时使用）</summary>
    public Task RequestFrame()
    {
        _nesHost.Tick();
        var pixels = _nesHost.GetCurrentFramePixels();
        if (pixels != null)
            return Clients.Caller.FrameReady(pixels);
        return Task.CompletedTask;
    }

    // === 连接生命周期 ===

    /// <summary>
    /// 客户端连接时调用。当前不自动加入任何房间。
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("客户端连接：{ConnectionId}", Context.ConnectionId);
        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 客户端断开时清理 InputPollingService 中的残留输入状态。
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("客户端断开：{ConnectionId}", Context.ConnectionId);
        _inputPolling.RemoveConnection(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }
}
