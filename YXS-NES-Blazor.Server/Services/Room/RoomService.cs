using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// 房间管理服务（Singleton）。管理联机房间 CRUD、游戏流程及帧循环广播。
/// 设计文档 v1.4 对齐：_connToRoom 映射、观战支持、房间限制/清理、房主验证、延迟上报。
/// </summary>
public class RoomService : IRoomService, IDisposable
{
    private readonly ConcurrentDictionary<string, GameRoom> _rooms = new();
    private readonly ConcurrentDictionary<string, string> _connToRoom = new();
    private readonly IHubContext<MultiplayerHub, IMultiplayerClient> _hubContext;
    private readonly INESInstanceManager _nesInstanceManager;
    private readonly ISaveStateService _saveStateService;
    private readonly ILogger<RoomService> _logger;

    // 帧预算补偿
    private const int MaxFrameDebt = 10;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    // 房间限制与清理
    private const int MaxRooms = 20;
    private const int IdleRoomTimeoutMinutes = 30;
    private const int HostReconnectGraceSeconds = 30;
    private static readonly TimeSpan ClosingDestroyTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);

    // === 服务端事件（供 Blazor 页面直接订阅） ===
    public event Action<RoomInfo>? OnRoomUpdated;
    public event Action<List<RoomListItem>>? OnRoomListUpdated;
    public event Action<string, PlayerSlot>? OnPlayerJoined;
    public event Action<string, int>? OnPlayerLeft;
    public event Action<string, string>? OnHostChanged;
    public event Action<string, string>? OnRoomClosed;
    public event Action<string>? OnGameStarted;
    public event Action<string>? OnGamePaused;
    public event Action<string>? OnGameResumed;
    public event Action<string>? OnGameReset;
    public event Action<string, byte[], byte[]?>? OnFrameReady;
    public event Action<string, string, string>? OnChatMessage;

    private void NotifyRoomUpdated(GameRoom room) => OnRoomUpdated?.Invoke(room.Info);

    private readonly CancellationTokenSource _cleanupCts = new();
    private readonly Task _cleanupTask;

    public RoomService(
        IHubContext<MultiplayerHub, IMultiplayerClient> hubContext,
        INESInstanceManager nesInstanceManager,
        ISaveStateService saveStateService,
        ILogger<RoomService> logger)
    {
        _hubContext = hubContext;
        _nesInstanceManager = nesInstanceManager;
        _saveStateService = saveStateService;
        _logger = logger;

        // 启动定期清理任务
        _cleanupTask = Task.Run(() => RunCleanupLoop(_cleanupCts.Token));
    }

    public void Dispose()
    {
        _cleanupCts.Cancel();
        _cleanupCts.Dispose();
    }

    // === 房间 CRUD ===

    public Task<RoomInfo> CreateRoomAsync(string connectionId, CreateRoomRequest request, string hostUserName)
    {
        // 房间数量硬限制
        if (_rooms.Count >= MaxRooms)
            throw new InvalidOperationException($"房间数已达上限（{MaxRooms}），请稍后再试");

        var roomId = Guid.NewGuid().ToString("N")[..8];
        var info = new RoomInfo
        {
            RoomId = roomId,
            RoomName = request.RoomName,
            MaxPlayers = Math.Clamp(request.MaxPlayers, 2, 4),
            IsPrivate = request.IsPrivate,
            PasswordHash = request.IsPrivate ? HashPassword(request.Password ?? "", roomId) : null,
            RomId = request.RomId,
            HostConnectionId = connectionId,
            CreatedAt = DateTime.UtcNow,
            State = RoomState.Waiting
        };

        var room = new GameRoom(info)
        {
            HostUserName = hostUserName,
            RomId = request.RomId ?? ""
        };

        room.Players[connectionId] = new PlayerSlot
        {
            SlotIndex = 0,
            ConnectionId = connectionId,
            Nickname = hostUserName,
            IsConnected = true,
            Role = PlayerRole.Host
        };
        info.CurrentPlayers = 1;

        _rooms[roomId] = room;
        _connToRoom[connectionId] = roomId;

        _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            info.Slots = room.Players.Values.ToList();
        _logger.LogInformation("房间已创建：{RoomId}，房主={Host}", roomId, hostUserName);
        return Task.FromResult(info);
    }

    public async Task<RoomInfo> JoinRoomAsync(string connectionId, JoinRoomRequest request)
    {
        // ★ 防止重复加入：已在任何房间中则返回当前房间信息
        if (_connToRoom.TryGetValue(connectionId, out var currentRoomId))
        {
            if (_rooms.TryGetValue(currentRoomId, out var currentRoom))
                return currentRoom.Info;
        }

        if (!_rooms.TryGetValue(request.RoomId, out var room))
            throw new InvalidOperationException("房间不存在");

        var info = room.Info;

        if (info.State == RoomState.Closing)
            throw new InvalidOperationException("房间正在关闭");

        // 密码验证
        if (info.IsPrivate)
        {
            if (string.IsNullOrEmpty(info.PasswordHash))
                throw new InvalidOperationException("房间密码未设置");
            if (string.IsNullOrEmpty(request.Password) ||
                HashPassword(request.Password, request.RoomId) != info.PasswordHash)
                throw new InvalidOperationException("密码错误");
        }

        if (info.State != RoomState.Waiting)
        {
            // 游戏进行中——观战模式
            var spectatorSlot = new PlayerSlot
            {
                SlotIndex = 4, // 观战槽位
                ConnectionId = connectionId,
                Nickname = $"Spectator",
                IsConnected = true,
                Role = PlayerRole.Spectator
            };
            room.Players[connectionId] = spectatorSlot;
            _connToRoom[connectionId] = request.RoomId;
            await _hubContext.Clients.Group(room.RoomGroupName).PlayerJoined(spectatorSlot);
            OnPlayerJoined?.Invoke(room.RoomId, spectatorSlot);
            _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            info.Slots = room.Players.Values.ToList();
            _logger.LogInformation("观战者加入房间 {RoomId}：ConnId={ConnId}", request.RoomId, connectionId);
            return info;
        }

        // 检查是否为房主回连（从 Lobby 创建房间后，房主以 Hub 真实连接加入）
        if (!string.IsNullOrEmpty(request.UserName)
            && room.HostUserName == request.UserName
            && info.HostConnectionId != connectionId
            && room.Players.TryGetValue(info.HostConnectionId, out var hostSlot)
            && hostSlot.Role == PlayerRole.Host)
        {
            // 移除旧的占位连接映射，更新为真实连接
            _connToRoom.TryRemove(info.HostConnectionId, out _);
            room.Players.Remove(info.HostConnectionId);
            hostSlot.ConnectionId = connectionId;
            room.Players[connectionId] = hostSlot;
            info.HostConnectionId = connectionId;
            _connToRoom[connectionId] = request.RoomId;
            room.HostDisconnectedAt = null; // 清除断线标记
            OnHostChanged?.Invoke(room.RoomId, connectionId);

            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(info);
            _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            info.Slots = room.Players.Values.ToList();
            _logger.LogInformation("房主回连 {RoomId}：ConnId={ConnId}", request.RoomId, connectionId);
            return info;
        }

        // 满员检查（非观战）
        if (info.CurrentPlayers >= info.MaxPlayers)
            throw new InvalidOperationException("房间已满");

        // 分配下一个槽位
        int slotIndex = Enumerable.Range(0, info.MaxPlayers)
            .First(i => !room.Players.Values.Any(p => p.SlotIndex == i));

        var player = new PlayerSlot
        {
            SlotIndex = slotIndex,
            ConnectionId = connectionId,
            Nickname = $"Player{slotIndex + 1}",
            IsConnected = true,
            Role = PlayerRole.Guest
        };
        room.Players[connectionId] = player;
        _connToRoom[connectionId] = request.RoomId;
        info.CurrentPlayers = room.ConnectedPlayerCount;

        // 初始化对应槽位的输入状态（防止 ProcessPlayerInput 空引用）
        room.InputStates[slotIndex] = new PlayerInputState();

        await _hubContext.Clients.Group(room.RoomGroupName).PlayerJoined(player);
            OnPlayerJoined?.Invoke(room.RoomId, player);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(info);
        _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            info.Slots = room.Players.Values.ToList();

        _logger.LogInformation("玩家加入 {RoomId}：Slot={Slot}", request.RoomId, slotIndex);
        return info;
    }

    public async Task LeaveRoomAsync(string connectionId)
    {
        if (!_connToRoom.TryRemove(connectionId, out var roomId))
            return;
        if (!_rooms.TryGetValue(roomId, out var room))
            return;

        room.Players.TryGetValue(connectionId, out var leavingPlayer);
        int slotIndex = leavingPlayer?.SlotIndex ?? -1;
        room.Players.Remove(connectionId);

        var info = room.Info;
        if (leavingPlayer?.Role != PlayerRole.Spectator)
            info.CurrentPlayers = room.ConnectedPlayerCount;

        // 清除输入
        if (slotIndex >= 0 && slotIndex < 4)
            room.InputStates[slotIndex] = new PlayerInputState();

        await _hubContext.Clients.Group(room.RoomGroupName)
            .PlayerLeft(connectionId, slotIndex);

        // 房主离开 → 主机迁移
        if (connectionId == info.HostConnectionId)
        {
            var nextHost = room.Players.Values
                .FirstOrDefault(p => p.IsConnected && p.Role != PlayerRole.Host && p.Role != PlayerRole.Spectator);
            if (nextHost != null)
            {
                nextHost.Role = PlayerRole.Host;
                info.HostConnectionId = nextHost.ConnectionId;
                room.HostUserName = nextHost.Nickname ?? "Default";
                await _hubContext.Clients.Group(room.RoomGroupName)
                    .HostChanged(nextHost.ConnectionId!);
                _logger.LogInformation("房主转移：{Old} → {New}", connectionId, nextHost.ConnectionId);
            }
            else
            {
                // 房主断线但无其他玩家 → 标记断线等待重连，而非立即销毁
                // 清理循环会在 HostReconnectGraceSeconds 后检查并销毁
                room.HostDisconnectedAt = DateTime.UtcNow;
                _logger.LogInformation("房主断线，等待 {Grace}s 重连：Room={RoomId}", HostReconnectGraceSeconds, roomId);
                await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(info);
                _ = BroadcastRoomListUpdated();
                NotifyRoomUpdated(room);
            info.Slots = room.Players.Values.ToList();
                return;
            }
        }

        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(info);
        _ = BroadcastRoomListUpdated();
        NotifyRoomUpdated(room);
        info.Slots = room.Players.Values.ToList();

        // ★ 清理已断开连接的残留条目
        var disconnected = room.Players.Where(p => !p.Value.IsConnected).Select(p => p.Key).ToList();
        foreach (var dc in disconnected)
            room.Players.Remove(dc);

        // 如果房间已无玩家，立即销毁
        if (!room.HasPlayers)
        {
            _logger.LogInformation("所有玩家已离开，自动销毁房间：Room={RoomId}", roomId);
            _ = DestroyRoom(roomId, "所有玩家已离开");
        }
    }

    public List<RoomListItem> GetRoomList()
    {
        return _rooms.Values
            .Where(r => r.Info.State != RoomState.Closing)
            .Select(r => new RoomListItem
            {
                RoomId = r.Info.RoomId,
                RoomName = r.Info.RoomName,
                Players = r.ConnectedPlayerCount,
                MaxPlayers = r.Info.MaxPlayers,
                HasPassword = r.Info.IsPrivate,
                GameName = r.Info.RomId,
                CreatedAt = r.CreatedAt,
                LatencyMs = 0,
                HostName = r.HostUserName,
                IsPlaying = r.IsRunning
            })
            .ToList();
    }

    public RoomInfo? GetRoomInfo(string roomId)
        => _rooms.TryGetValue(roomId, out var room) ? room.Info : null;

    public string? FindRoomIdByConnection(string connectionId)
        => _connToRoom.TryGetValue(connectionId, out var roomId) ? roomId : null;

    public async Task KickPlayerAsync(string roomId, string targetConnectionId, string requestorConnectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;
        if (requestorConnectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可踢出玩家");

        if (!room.Players.TryGetValue(targetConnectionId, out var player)) return;

        await _hubContext.Clients.Client(targetConnectionId).Kicked("你已被房主移出房间");
        await _hubContext.Clients.Group(room.RoomGroupName)
            .PlayerLeft(targetConnectionId, player.SlotIndex);

        room.Players.Remove(targetConnectionId);
        _connToRoom.TryRemove(targetConnectionId, out _);

        if (player.Role != PlayerRole.Spectator)
            room.Info.CurrentPlayers = room.ConnectedPlayerCount;

        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(room.Info);
        _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            room.Info.Slots = room.Players.Values.ToList();
    }

    // === 游戏流程 ===

    public async Task StartGameAsync(string roomId, string connectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room))
            throw new InvalidOperationException("房间不存在");
        if (connectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可开始游戏");
        if (string.IsNullOrEmpty(room.RomId))
            throw new InvalidOperationException("未选择 ROM");

        if (room.ConnectedPlayerCount < 2)
            throw new InvalidOperationException("至少需要 2 名玩家才能开始游戏");

        var runner = await _nesInstanceManager.CreateAsync(roomId, room.RomId, fourPlayer: room.Info.MaxPlayers > 2);
        if (runner == null)
            throw new InvalidOperationException("NES 引擎创建失败");

        room.Runner = runner;
        room.Info.State = RoomState.Playing;
        room.IsRunning = true;
        room.GameStartedAt = DateTime.UtcNow;
        room.PauseEvent.Set();

        room.FrameCts = new CancellationTokenSource();
        room.FrameLoopTask = Task.Run(() => RunFrameLoop(roomId, room.FrameCts.Token));

        await _hubContext.Clients.Group(room.RoomGroupName).GameStarted();
            OnGameStarted?.Invoke(roomId);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(room.Info);
        _logger.LogInformation("游戏开始：Room={RoomId}，ROM={RomId}，Players={Count}",
            roomId, room.RomId, room.ConnectedPlayerCount);
    }

    public async Task PauseGameAsync(string roomId, string connectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;
        if (connectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可暂停游戏");
        room.PauseEvent.Reset();
        room.Info.State = RoomState.Paused;
        await _hubContext.Clients.Group(room.RoomGroupName).GamePaused();
            OnGamePaused?.Invoke(roomId);
        _logger.LogInformation("游戏暂停：Room={RoomId}", roomId);
    }

    public async Task ResumeGameAsync(string roomId, string connectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;
        if (connectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可恢复游戏");
        room.PauseEvent.Set();
        room.Info.State = RoomState.Playing;
        await _hubContext.Clients.Group(room.RoomGroupName).GameResumed();
            OnGameResumed?.Invoke(roomId);
        _logger.LogInformation("游戏恢复：Room={RoomId}", roomId);
    }

    public async Task ResetGameAsync(string roomId, string connectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;
        if (connectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可复位游戏");
        room.Runner?.Reset();
        await _hubContext.Clients.Group(room.RoomGroupName).GameReset();
            OnGameReset?.Invoke(roomId);
        _logger.LogInformation("游戏复位：Room={RoomId}", roomId);
    }

    public async Task ChangeGameAsync(string roomId, string connectionId, string romId)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;
        if (connectionId != room.Info.HostConnectionId)
            throw new InvalidOperationException("仅房主可更换游戏");

        await StopFrameLoop(room);

        // 切换 ROM 前迁移旧 ROM 的 SRAM 存档到房主（防止进度丢失）
        if (room.Runner != null && !string.IsNullOrEmpty(room.RomId))
            _saveStateService.MigrateRoomSavesToUser(roomId, room.RomId, room.HostUserName);

        _nesInstanceManager.Destroy(roomId);
        room.RomId = romId;

        var runner = await _nesInstanceManager.CreateAsync(roomId, romId, fourPlayer: room.Info.MaxPlayers > 2);
        if (runner == null)
            throw new InvalidOperationException($"ROM 加载失败：{romId}");

        room.Runner = runner;
        room.Info.RomId = romId;
        // 重置输入状态
        for (int i = 0; i < 4; i++)
            room.InputStates[i] = new PlayerInputState();
        room.FrameCts = new CancellationTokenSource();
        room.FrameLoopTask = Task.Run(() => RunFrameLoop(roomId, room.FrameCts.Token));

        _logger.LogInformation("更换游戏：Room={RoomId}，ROM={RomId}", roomId, romId);

        // 通知客户端游戏已开始
        room.Info.State = RoomState.Playing;
        OnGameStarted?.Invoke(roomId);
        OnRoomUpdated?.Invoke(room.Info);
    }

    // === 输入 ===

    public Task ProcessPlayerInput(string roomId, string connectionId, GameInputPayload input)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return Task.CompletedTask;
        if (!room.Players.TryGetValue(connectionId, out var player)) return Task.CompletedTask;
        if (player.Role == PlayerRole.Spectator) return Task.CompletedTask; // 观战者输入忽略

        int slot = player.SlotIndex;
        if (slot < 0 || slot >= 4) return Task.CompletedTask;

        room.InputStates[slot].ButtonFlags = input.ButtonFlags;
        room.InputStates[slot].LastInputTicks = Stopwatch.GetTimestamp();

        return Task.CompletedTask;
    }

    // === 聊天 ===

    public void SendChatMessage(string roomId, string sender, string text)
    {
        OnChatMessage?.Invoke(roomId, sender, text);
    }

    // === 延迟 ===

    public Task UpdateLatency(string roomId, string connectionId, int latencyMs)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return Task.CompletedTask;
        if (!room.Players.TryGetValue(connectionId, out var player)) return Task.CompletedTask;

        player.LatencyMs = latencyMs;
        if (player.SlotIndex >= 0 && player.SlotIndex < 4)
            room.InputStates[player.SlotIndex].LatencyMs = latencyMs;

        return Task.CompletedTask;
    }

    // === 存档 ===

    public byte[]? GetRoomSaveState(string roomId)
    {
        if (!_rooms.TryGetValue(roomId, out var room) || room.Runner == null) return null;
        return room.Runner.GetState();
    }

    public void LoadRoomSaveState(string roomId, byte[] stateData)
    {
        if (!_rooms.TryGetValue(roomId, out var room) || room.Runner == null) return;
        room.Runner.LoadState(stateData);
    }

    // === 帧循环 ===

    private async Task RunFrameLoop(string roomId, CancellationToken ct)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;

        using var _ = Serilog.Context.LogContext.PushProperty("InstanceTag", $"Room {roomId}");
        using var timer = new PeriodicTimer(FrameInterval);
        var stopwatch = new Stopwatch();
        double frameDebt = 0;
        var frameBudget = FrameInterval;

        _logger.LogInformation("联机帧循环启动：Room={RoomId}", roomId);

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    room.PauseEvent.Wait(ct);
                }
                catch (OperationCanceledException) { break; }

                if (frameDebt >= 1.0)
                {
                    frameDebt -= 1.0;
                    continue;
                }

                var runner = room.Runner;
                if (runner == null || !room.IsRunning) continue;

                try
                {
                    stopwatch.Restart();

                    var state = room.CollectInputs();
                    runner.Tick(state);

                    var framePixels = runner.GetFramePixels();
                    byte[]? jpegBytes = null;
                    if (framePixels != null)
                    {
                        jpegBytes = await Task.Run(
                            () => FrameBufferEncoder.EncodeJpeg(framePixels), ct).ConfigureAwait(false);
                    }

                    var audioBlock = runner.SoundBuffer.TryCollectSamples(2048);

                    await _hubContext.Clients.Group(room.RoomGroupName).ReceiveFrame(
                        new FrameDataPayload
                        {
                            RoomId = roomId,
                            FrameNumber = runner.FrameCount,
                            FrameJpeg = jpegBytes,
                            AudioData = audioBlock.Length > 0 ? audioBlock : null,
                            PlayerCount = room.ConnectedPlayerCount
                        }).ConfigureAwait(false);

                    // 触发服务端帧事件（供 Blazor 页面订阅）
                    OnFrameReady?.Invoke(roomId, jpegBytes, audioBlock.Length > 0 ? audioBlock : null);

                    stopwatch.Stop();
                    var elapsed = stopwatch.Elapsed;
                    if (elapsed > frameBudget)
                    {
                        frameDebt += elapsed.TotalMilliseconds / frameBudget.TotalMilliseconds;
                        if (frameDebt > MaxFrameDebt) frameDebt = MaxFrameDebt;
                    }
                    else if (frameDebt > 0)
                    {
                        frameDebt = Math.Max(0, frameDebt - 1.0);
                    }

                    // 每 60 帧输出一次帧统计（~每秒一次）
                    if (runner.FrameCount % 60 == 0)
                    {
                        var fps = room.GameStartedAt.HasValue
                            ? (int)(runner.FrameCount / (DateTime.UtcNow - room.GameStartedAt.Value).TotalSeconds)
                            : 0;
                        _logger.LogDebug("帧统计 {FrameCount} {Fps} {JpegBytes} {AudioSamples}",
                            runner.FrameCount, fps, jpegBytes?.Length ?? 0, audioBlock.Length);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "联机帧循环异常：Room={RoomId}", roomId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("联机帧循环取消：Room={RoomId}", roomId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "联机帧循环终止：Room={RoomId}", roomId);
        }
        finally
        {
            _logger.LogInformation("联机帧循环退出：Room={RoomId}", roomId);
        }
    }

    // === 房间生命周期 ===

    private async Task StopFrameLoop(GameRoom room)
    {
        room.IsRunning = false;
        try { room.FrameCts?.Cancel(); }
        catch (ObjectDisposedException) { }

        if (room.FrameLoopTask != null)
        {
            try
            {
                // 3 秒超时等待帧循环退出
                var timeoutTask = Task.Delay(TimeSpan.FromSeconds(3));
                var completed = await Task.WhenAny(room.FrameLoopTask, timeoutTask).ConfigureAwait(false);
                if (completed == timeoutTask)
                    _logger.LogWarning("StopFrameLoop 超时：Room={RoomId}", room.RoomId);
            }
            catch (OperationCanceledException) { }
        }

        room.FrameCts?.Dispose();
        room.FrameCts = null;
    }

    private async Task DestroyRoom(string roomId, string reason)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return;

        _logger.LogInformation("正在销毁房间 {RoomId}：{Reason}", roomId, reason);

        room.Info.State = RoomState.Closing;
        room.ClosingAt = DateTime.UtcNow;
        OnRoomClosed?.Invoke(roomId, reason);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomClosed(reason);
        await Task.Delay(100);

        await StopFrameLoop(room);

        if (room.Runner != null && !string.IsNullOrEmpty(room.RomId))
            _saveStateService.MigrateRoomSavesToUser(roomId, room.RomId, room.HostUserName);

        _nesInstanceManager.Destroy(roomId);

        // 清理 _connToRoom 映射
        foreach (var connId in room.Players.Keys)
            _connToRoom.TryRemove(connId, out _);

        _rooms.TryRemove(roomId, out _);
        _ = BroadcastRoomListUpdated();
            NotifyRoomUpdated(room);
            room.Info.Slots = room.Players.Values.ToList();
        _logger.LogInformation("房间已销毁：{RoomId}", roomId);
    }

    // === 定期清理 ===

    private async Task RunCleanupLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(CleanupInterval, ct).ConfigureAwait(false);
                PerformCleanup();
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private void PerformCleanup()
    {
        var now = DateTime.UtcNow;

        foreach (var (roomId, room) in _rooms)
        {
            try
            {
                // Closing 状态超时 → 强制销毁
                if (room.Info.State == RoomState.Closing &&
                    room.ClosingAt.HasValue &&
                    now - room.ClosingAt.Value > ClosingDestroyTimeout)
                {
                    _ = DestroyRoom(roomId, "Closing 超时强制销毁");
                    continue;
                }

                // Waiting 状态超过空闲时间且无玩家 → 自动关闭
                if (room.Info.State == RoomState.Waiting &&
                    !room.HasPlayers &&
                    now - room.CreatedAt > TimeSpan.FromMinutes(IdleRoomTimeoutMinutes))
                {
                    _ = DestroyRoom(roomId, "空闲超时自动关闭");
                    continue;
                }

                // 房主断线超时无重连 → 销毁房间
                if (room.HostDisconnectedAt.HasValue &&
                    room.Info.State == RoomState.Waiting &&
                    now - room.HostDisconnectedAt.Value > TimeSpan.FromSeconds(HostReconnectGraceSeconds))
                {
                    _ = DestroyRoom(roomId, "房主断线超时未重连");
                    continue;
                }

                // 所有玩家断开超过 2 分钟 → 自动关闭
                if (room.Info.State is RoomState.Playing or RoomState.Paused &&
                    !room.HasPlayers &&
                    room.GameStartedAt.HasValue &&
                    now - room.GameStartedAt.Value > TimeSpan.FromMinutes(2))
                {
                    _ = DestroyRoom(roomId, "所有玩家断线超时");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清理房间异常：Room={RoomId}", roomId);
            }
        }
    }

    // === 广播 ===

    /// <summary>SHA256(password + ":" + roomId) 房间密码哈希</summary>
    private static string HashPassword(string password, string roomId)
    {
        var input = Encoding.UTF8.GetBytes(password + ":" + roomId);
        var hash = SHA256.HashData(input);
        return Convert.ToHexStringLower(hash);
    }

    private async Task BroadcastRoomListUpdated()
    {
        try
        {
            var list = GetRoomList();
            await _hubContext.Clients.All.RoomListUpdated(list);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "广播房间列表失败");
        }
    }
}
