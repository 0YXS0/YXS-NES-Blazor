using Microsoft.JSInterop;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.User;

namespace YXS_NES_Blazor.Web.Services.Multiplayer;

/// <summary>
/// 浏览器 SignalR 客户端的 C# 控制面。视频和音频在 JS 中直接消费，不经过 Blazor Circuit。
/// </summary>
public sealed class MultiplayerClientService : IMultiplayerClientService
{
    private readonly UserService _userService;
    private readonly IMultiplayerTicketService _ticketService;
    private readonly IJSRuntime _js;
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private DotNetObjectReference<MultiplayerClientService>? _self;
    private string? _connectedUserId;
    private bool _initialized;
    private bool _disposed;

    public event Func<RoomInfo, Task>? RoomUpdated;
    public event Func<List<RoomListItem>, Task>? RoomListUpdated;
    public event Func<PlayerSlot, Task>? PlayerJoined;
    public event Func<string, int, Task>? PlayerLeft;
    public event Func<long, Task>? FrameStatsUpdated;
    public event Func<string, Task>? HostChanged;
    public event Func<string, Task>? Kicked;
    public event Func<string, Task>? RoomClosed;
    public event Func<Task>? GameStarted;
    public event Func<Task>? GamePaused;
    public event Func<Task>? GameResumed;
    public event Func<Task>? GameReset;
    public event Func<string, Task>? Error;

    public bool IsConnected { get; private set; }
    public string? ParticipantId { get; private set; }
    public RoomInfo? CurrentRoom { get; private set; }

    public MultiplayerClientService(
        UserService userService,
        IMultiplayerTicketService ticketService,
        IJSRuntime js)
    {
        _userService = userService;
        _ticketService = ticketService;
        _js = js;
    }

    public async Task EnsureConnectedAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 热路径：已连接且用户未变时不做任何 JS 往返、不重新签发票据。
        // 输入以 20–60Hz 调用此方法，原先每次都会走一遍 Blazor→浏览器→服务端，
        // 是联机输入不跟手的主要原因之一。
        var currentUserId = _userService.CurrentUserId;
        if (_initialized && _connectedUserId == currentUserId && IsConnected)
            return;

        await _connectionGate.WaitAsync(ct);
        try
        {
            var userId = _userService.CurrentUserId;
            if (_initialized && _connectedUserId != userId)
            {
                await _js.InvokeVoidAsync("multiplayerClient.dispose", ct);
                ClearCurrentRoom();
                _initialized = false;
            }

            _self ??= DotNetObjectReference.Create(this);
            var ticket = _ticketService.Issue(userId, _userService.CurrentUserName);
            await _js.InvokeVoidAsync("multiplayerClient.ensureConnected", ct, _self, ticket);
            _connectedUserId = userId;
            _initialized = true;
            IsConnected = true;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    public async Task<IReadOnlyList<RoomListItem>> GetRoomListAsync(CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);
        return await _js.InvokeAsync<List<RoomListItem>>("multiplayerClient.getRoomList", ct);
    }

    public async Task<JoinRoomResult> CreateRoomAsync(CreateRoomRequest request, CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);
        var result = await _js.InvokeAsync<JoinRoomResult>("multiplayerClient.createRoom", ct, request);
        ApplyJoinResult(result);
        return result;
    }

    public async Task<JoinRoomResult> JoinRoomAsync(
        string roomId,
        string? password = null,
        CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);
        var result = await _js.InvokeAsync<JoinRoomResult>(
            "multiplayerClient.joinRoom", ct, roomId, password);
        ApplyJoinResult(result);
        return result;
    }

    public async Task LeaveRoomAsync(CancellationToken ct = default)
    {
        if (_initialized)
            await _js.InvokeVoidAsync("multiplayerClient.leaveRoom", ct);
        ClearCurrentRoom();
    }

    public async Task SendInputAsync(GameInputPayload input, CancellationToken ct = default)
    {
        // 输入是 fire-and-forget 热路径：不再每次 EnsureConnected（那会多一次
        // 服务端→浏览器→服务端的 JS 互操作往返）。未连接时直接丢弃本次输入。
        if (!_initialized || !IsConnected) return;

        try
        {
            await _js.InvokeVoidAsync("multiplayerClient.sendInput", ct, input);
        }
        catch (JSDisconnectedException) { /* 电路/连接正在重建，输入可丢弃 */ }
        catch (OperationCanceledException) { }
    }
    public Task StartGameAsync(CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.startGame", ct);
    public Task PauseGameAsync(CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.pauseGame", ct);
    public Task ResumeGameAsync(CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.resumeGame", ct);
    public Task ResetGameAsync(CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.resetGame", ct);
    public Task ChangeGameAsync(string romId, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.changeGame", ct, romId);
    public Task KickPlayerAsync(string participantId, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.kickPlayer", ct, participantId);
    public Task PromoteSpectatorAsync(string participantId, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.promoteSpectator", ct, participantId);
    public Task DemotePlayerAsync(string participantId, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.demotePlayer", ct, participantId);
    public Task ReassignSlotAsync(string participantId, int newSlotIndex, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.reassignSlot", ct, participantId, newSlotIndex);

    public async Task<byte[]?> RequestSaveStateAsync(CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);
        return await _js.InvokeAsync<byte[]?>("multiplayerClient.requestSaveState", ct);
    }

    public Task ApplySaveStateAsync(byte[] stateData, CancellationToken ct = default)
        => InvokeVoidAsync("multiplayerClient.applySaveState", ct, stateData);

    private async Task InvokeVoidAsync(string identifier, CancellationToken ct, params object?[] args)
    {
        await EnsureConnectedAsync(ct);
        await _js.InvokeVoidAsync(identifier, ct, args);
    }

    private void ApplyJoinResult(JoinRoomResult result)
    {
        CurrentRoom = result.Room;
        ParticipantId = result.ParticipantId;
    }

    [JSInvokable]
    public string GetAccessToken()
        => _ticketService.Issue(_userService.CurrentUserId, _userService.CurrentUserName);

    [JSInvokable]
    public Task OnConnectionStateChanged(bool connected)
    {
        IsConnected = connected;
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnRoomUpdated(RoomInfo room)
    {
        CurrentRoom = room;
        return InvokeHandlersAsync(RoomUpdated, room);
    }

    [JSInvokable] public Task OnRoomListUpdated(List<RoomListItem> rooms) => InvokeHandlersAsync(RoomListUpdated, rooms);
    [JSInvokable] public Task OnPlayerJoined(PlayerSlot player) => InvokeHandlersAsync(PlayerJoined, player);
    [JSInvokable] public Task OnPlayerLeft(string participantId, int slot) => InvokeHandlersAsync(PlayerLeft, participantId, slot);
    [JSInvokable] public Task OnFrameStatsUpdated(long frameNumber) => InvokeHandlersAsync(FrameStatsUpdated, frameNumber);
    [JSInvokable] public Task OnHostChanged(string participantId) => InvokeHandlersAsync(HostChanged, participantId);

    [JSInvokable]
    public async Task OnKicked(string reason)
    {
        ClearCurrentRoom();
        await InvokeHandlersAsync(Kicked, reason);
    }

    [JSInvokable]
    public async Task OnRoomClosed(string reason)
    {
        ClearCurrentRoom();
        await InvokeHandlersAsync(RoomClosed, reason);
    }

    [JSInvokable] public Task OnGameStarted() => InvokeHandlersAsync(GameStarted);
    [JSInvokable] public Task OnGamePaused() => InvokeHandlersAsync(GamePaused);
    [JSInvokable] public Task OnGameResumed() => InvokeHandlersAsync(GameResumed);
    [JSInvokable] public Task OnGameReset() => InvokeHandlersAsync(GameReset);
    [JSInvokable] public Task OnError(string message) => InvokeHandlersAsync(Error, message);

    private void ClearCurrentRoom()
    {
        CurrentRoom = null;
        ParticipantId = null;
    }

    private static Task InvokeHandlersAsync(Func<Task>? handlers)
        => handlers is null ? Task.CompletedTask : Task.WhenAll(handlers.GetInvocationList().Cast<Func<Task>>().Select(h => h()));
    private static Task InvokeHandlersAsync<T>(Func<T, Task>? handlers, T arg)
        => handlers is null ? Task.CompletedTask : Task.WhenAll(handlers.GetInvocationList().Cast<Func<T, Task>>().Select(h => h(arg)));
    private static Task InvokeHandlersAsync<T1, T2>(Func<T1, T2, Task>? handlers, T1 arg1, T2 arg2)
        => handlers is null ? Task.CompletedTask : Task.WhenAll(handlers.GetInvocationList().Cast<Func<T1, T2, Task>>().Select(h => h(arg1, arg2)));

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_initialized) await _js.InvokeVoidAsync("multiplayerClient.dispose"); }
        catch (JSDisconnectedException) { }
        _self?.Dispose();
        _connectionGate.Dispose();
    }
}
