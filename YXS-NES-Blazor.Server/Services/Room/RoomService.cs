using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Logging;
using YXS_NES_Blazor.Server.Logging.Audit;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>
/// 联机房间领域服务。房间内部采用单消费者命令队列；SignalR 是唯一客户端入口。
/// 模拟、编码和发送分离，帧队列满时只保留最新帧。
/// </summary>
public sealed class RoomService : IRoomService, IHostedService, IAsyncDisposable
{
    private const int MaxRooms = 20;
    private const int MaxSpectatorsPerRoom = 8;
    private const uint AllowedButtonMask = 0x1FF;
    private const int PasswordIterations = 120_000;
    private static readonly TimeSpan ReconnectGrace = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan ReconnectTokenLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan EmptyRoomTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan IdleWaitingRoomTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    private readonly ConcurrentDictionary<string, GameRoom> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RoomInfo> _snapshots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _connectionToRoom = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _userToRoom = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _registryGate = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly IHubContext<MultiplayerHub, IMultiplayerClient> _hubContext;
    private readonly INESInstanceManager _nesInstanceManager;
    private readonly IRomStorageService _romStorage;
    private readonly IAuditLogger _audit;
    private readonly ILogger<RoomService> _logger;
    private Task? _cleanupTask;

    private Serilog.ILogger RoomLog(string roomId) =>
        Serilog.Log.Logger
            .ForContext("SourceContext", typeof(RoomService).FullName!)
            .ForContext("LogCategory", "Multiplayer")
            .ForContext("InstanceTag", $"Room {roomId}");

    /// <summary>审计写入统一兜底：存储失败不影响房间业务。</summary>
    private void Audit(AuditEvent auditEvent)
    {
        try { _audit.Write(auditEvent); }
        catch { /* ignore */ }
    }

    private string? GetRomName(string? romId)
    {
        if (string.IsNullOrWhiteSpace(romId)) return null;
        try { return _romStorage.GetRomInfo(romId)?.GameName; }
        catch { return null; }
    }

    private void AuditHostTransferred(GameRoom room, RoomParticipant? newHost, string cause)
        => Audit(new AuditEvent
        {
            EventType = "room.host_transferred",
            Category = AuditCategory.Room,
            ActorUserName = "系统",
            ActorRole = "System",
            TargetType = "user",
            TargetId = newHost?.UserId,
            TargetName = newHost?.UserName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            Detail = $"{{\"cause\":\"{cause}\"}}"
        });

    public RoomService(
        IHubContext<MultiplayerHub, IMultiplayerClient> hubContext,
        INESInstanceManager nesInstanceManager,
        IRomStorageService romStorage,
        IAuditLogger audit,
        ILogger<RoomService> logger)
    {
        _hubContext = hubContext;
        _nesInstanceManager = nesInstanceManager;
        _romStorage = romStorage;
        _audit = audit;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RoomService 已启动");
        _cleanupTask = RunCleanupLoopAsync(_lifetimeCts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RoomService 已停止");
        _lifetimeCts.Cancel();
        if (_cleanupTask is not null)
        {
            try { await _cleanupTask.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { }
        }

        foreach (var roomId in _rooms.Keys.ToArray())
            await DestroyRoomAsync(roomId, "服务器正在关闭", cancellationToken);
    }

    public async Task<JoinRoomResult> CreateRoomAsync(
        MultiplayerActor actor,
        CreateRoomRequest request,
        CancellationToken ct = default)
    {
        ValidateActor(actor);
        ValidateCreateRequest(request);
        if (string.Equals(actor.UserName, "Default", StringComparison.Ordinal))
            throw new InvalidOperationException("Default 用户不可联机，请先登录或注册");

        await _registryGate.WaitAsync(ct);
        GameRoom room = null!;
        RoomParticipant host = null!;
        string reconnectToken;

        try
        {
            if (_rooms.Count >= MaxRooms)
                throw new InvalidOperationException($"房间数已达上限（{MaxRooms}）");
            if (_userToRoom.TryGetValue(actor.UserId, out var existingRoomId)
                && _rooms.ContainsKey(existingRoomId))
                throw new InvalidOperationException("当前用户已在另一个房间中");

            string roomId;
            var participantId = Guid.NewGuid().ToString("N");
            var tokenPair = RoomParticipant.CreateReconnectToken();
            reconnectToken = tokenPair.Token;
            host = new RoomParticipant
            {
                ParticipantId = participantId,
                UserId = actor.UserId,
                UserName = actor.UserName,
                StorageKey = actor.UserName,
                ConnectionId = actor.ConnectionId,
                ReconnectTokenHash = tokenPair.Hash,
                ReconnectExpiresAt = DateTime.UtcNow.Add(ReconnectTokenLifetime),
                SlotIndex = 0,
                Role = PlayerRole.Host
            };

            // 重试循环避免碰撞（6位数字最多100万组合，20个房间极低概率碰撞）
            for (int retry = 0; ; retry++)
            {
                roomId = CreateRoomId();
                room = new GameRoom(
                    roomId,
                    request.RoomName.Trim(),
                    Math.Clamp(request.MaxPlayers, 2, 4),
                    MaxSpectatorsPerRoom,
                    participantId,
                    actor.UserName,
                    actor.UserName)
                {
                    RomId = string.IsNullOrWhiteSpace(request.RomId) ? null : request.RomId,
                    Password = request.IsPrivate ? HashPassword(request.Password!) : null
                };
                room.Participants.TryAdd(participantId, host);
                room.OriginalHostUserId = actor.UserId;
                room.RefreshCounts();
                room.Version++;

                if (_rooms.TryAdd(roomId, room))
                    break;
                // 碰撞：释放废弃的 GameRoom 资源避免泄漏
                _ = room.DisposeAsync();
                if (retry >= 5)
                    throw new InvalidOperationException("创建房间失败，请重试");
            }
            _connectionToRoom[actor.ConnectionId] = roomId;
            _userToRoom[actor.UserId] = roomId;
            UpdateSnapshot(room);
        }
        catch
        {
            _userToRoom.TryRemove(actor.UserId, out _);
            _connectionToRoom.TryRemove(actor.ConnectionId, out _);
            if (room is not null && room.RoomId is not null)
                if (_rooms.TryRemove(room.RoomId, out _))
                    _snapshots.TryRemove(room.RoomId, out _);
            throw;
        }
        finally
        {
            _registryGate.Release();
        }

        try
        {
            await BroadcastRoomListUpdatedAsync();
        }
        catch
        {
            await _registryGate.WaitAsync(CancellationToken.None);
            try
            {
                _userToRoom.TryRemove(actor.UserId, out _);
                _connectionToRoom.TryRemove(actor.ConnectionId, out _);
                if (_rooms.TryRemove(room.RoomId, out _))
                    _snapshots.TryRemove(room.RoomId, out _);
            }
            finally
            {
                _registryGate.Release();
            }
            RoomLog(room.RoomId).Warning("创建房间失败（广播异常），已回滚：Room={RoomId}", room.RoomId);
            throw;
        }
        RoomLog(room.RoomId).Information("创建房间：Room={RoomId} HostUserId={UserId}", room.RoomId, actor.UserId);
        Audit(new AuditEvent
        {
            EventType = "room.created",
            Category = AuditCategory.Room,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = PlayerRole.Host.ToString(),
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId),
            Detail = $"{{\"maxPlayers\":{room.MaxPlayers},\"private\":{(room.IsPrivate ? "true" : "false")}}}"
        });
        return CreateJoinResult(room, host, reconnectToken);
    }

    public async Task<JoinRoomResult> JoinRoomAsync(
        MultiplayerActor actor,
        JoinRoomRequest request,
        CancellationToken ct = default)
    {
        ValidateActor(actor);
        ValidateIdentifier(request.RoomId, nameof(request.RoomId));
        if (string.Equals(actor.UserName, "Default", StringComparison.Ordinal))
            throw new InvalidOperationException("Default 用户不可联机，请先登录或注册");

        if (!_rooms.TryGetValue(request.RoomId, out var room))
            throw new InvalidOperationException("房间不存在");
        
        await _registryGate.WaitAsync(ct);
        try
        {
            if (_userToRoom.TryGetValue(actor.UserId, out var currentRoomId)
                && currentRoomId != request.RoomId
                && _rooms.ContainsKey(currentRoomId))
                throw new InvalidOperationException("当前用户已在另一个房间中");
            _userToRoom[actor.UserId] = request.RoomId;
        }
        finally
        {
            _registryGate.Release();
        }

        try
        {
            var join = await room.EnqueueAsync(() =>
            {
                if (room.State is RoomState.Closing or RoomState.Closed)
                    throw new InvalidOperationException("房间正在关闭");

                var reconnecting = room.Participants.Values.FirstOrDefault(p =>
                    p.UserId == actor.UserId
                    && !p.IsConnected
                    && p.DisconnectedAt.HasValue
                    && DateTime.UtcNow - p.DisconnectedAt.Value <= ReconnectGrace
                    && p.VerifyReconnectToken(request.ReconnectToken ?? ""));

                if (reconnecting is not null)
                {
                    _connectionToRoom.TryRemove(reconnecting.ConnectionId, out _);
                    var reconnectTokenPair = RoomParticipant.CreateReconnectToken();
                    reconnecting.ConnectionId = actor.ConnectionId;
                    reconnecting.ReconnectTokenHash = reconnectTokenPair.Hash;
                    reconnecting.ReconnectExpiresAt = DateTime.UtcNow.Add(ReconnectTokenLifetime);
                    reconnecting.IsConnected = true;
                    reconnecting.DisconnectedAt = null;
                    room.LastActiveAt = DateTime.UtcNow;
                    room.RefreshCounts();
                    room.Version++;
                    return (Participant: reconnecting, Token: reconnectTokenPair.Token, IsReconnect: true);
                }

                var existingConnected = room.Participants.Values.FirstOrDefault(p => p.UserId == actor.UserId && p.IsConnected);
                if (existingConnected is not null)
                {
                    if (existingConnected.ConnectionId == actor.ConnectionId)
                    {
                        // 同连接重入——CreateRoom 客户端反序列化失败后的正常恢复路径
                        var freshToken = RoomParticipant.CreateReconnectToken();
                        existingConnected.ReconnectTokenHash = freshToken.Hash;
                        existingConnected.ReconnectExpiresAt = DateTime.UtcNow.Add(ReconnectTokenLifetime);
                        room.LastActiveAt = DateTime.UtcNow;
                        return (Participant: existingConnected, Token: freshToken.Token, IsReconnect: true);
                    }

                    // Same user but different connection — treat as stale connection migration
                    _connectionToRoom.TryRemove(existingConnected.ConnectionId, out _);
                    var reconnectTokenPair = RoomParticipant.CreateReconnectToken();
                    existingConnected.ConnectionId = actor.ConnectionId;
                    existingConnected.ReconnectTokenHash = reconnectTokenPair.Hash;
                    existingConnected.ReconnectExpiresAt = DateTime.UtcNow.Add(ReconnectTokenLifetime);
                    room.LastActiveAt = DateTime.UtcNow;
                    room.RefreshCounts();
                    room.Version++;
                    return (Participant: existingConnected, Token: reconnectTokenPair.Token, IsReconnect: true);
                }

                if (room.IsPrivate && !VerifyPassword(request.Password, room.Password!))
                    throw new InvalidOperationException("密码错误");

                // 原房主重连恢复：若当前无在线房主，恢复 Host 角色
                var role = room.State == RoomState.Waiting ? PlayerRole.Guest : PlayerRole.Spectator;
                var restoreHost = actor.UserId == room.OriginalHostUserId
                    && room.Participants.Values.All(p => p.Role != PlayerRole.Host || !p.IsConnected);
                if (restoreHost)
                    role = PlayerRole.Host;
                int slotIndex;
                if (role == PlayerRole.Spectator)
                {
                    if (room.Participants.Values.Count(p => p.IsConnected && p.Role == PlayerRole.Spectator)
                        >= room.MaxSpectators)
                        throw new InvalidOperationException("观战人数已达上限");
                    slotIndex = 4;
                }
                else
                {
                    // ★ 与槽位分配保持同一口径：断线但仍在重连宽限期内的参与者同样占用槽位。
                    //   只统计在线人数会在“全员断线但槽位占满”时漏判，使下面的 First 抛 LINQ 异常。
                    var occupiedSlots = room.Participants.Values.Count(p =>
                        p.Role != PlayerRole.Spectator
                        && p.SlotIndex >= 0 && p.SlotIndex < room.MaxPlayers);
                    if (occupiedSlots >= room.MaxPlayers)
                        throw new InvalidOperationException("房间已满");

                    slotIndex = Enumerable.Range(0, room.MaxPlayers)
                        .FirstOrDefault(i => room.Participants.Values.All(p =>
                            p.Role == PlayerRole.Spectator || p.SlotIndex != i), -1);
                    if (slotIndex < 0)
                        throw new InvalidOperationException("房间已满");
                }

                var participantId = Guid.NewGuid().ToString("N");
                var tokenPair = RoomParticipant.CreateReconnectToken();
                var participant = new RoomParticipant
                {
                    ParticipantId = participantId,
                    UserId = actor.UserId,
                    UserName = actor.UserName,
                    StorageKey = actor.UserName,
                    ConnectionId = actor.ConnectionId,
                    ReconnectTokenHash = tokenPair.Hash,
                    ReconnectExpiresAt = DateTime.UtcNow.Add(ReconnectTokenLifetime),
                    SlotIndex = slotIndex,
                    Role = role
                };
                room.Participants.TryAdd(participantId, participant);
                if (restoreHost)
                {
                    room.HostParticipantId = participantId;
                    room.HostUserName = participant.UserName;
                    room.HostStorageKey = participant.StorageKey;
                }
                if (slotIndex is >= 0 and < 4)
                    room.InputStates[slotIndex] = new PlayerInputState();
                room.LastActiveAt = DateTime.UtcNow;
                room.RefreshCounts();
                room.Version++;
                return (Participant: participant, Token: tokenPair.Token, IsReconnect: false);
            }, ct);

            _connectionToRoom[actor.ConnectionId] = room.RoomId;
            var snapshot = UpdateSnapshot(room);
            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
            if (!join.IsReconnect)
                await _hubContext.Clients.Group(room.RoomGroupName).PlayerJoined(ToSnapshot(join.Participant));
            await BroadcastRoomListUpdatedAsync();

            RoomLog(room.RoomId).Information("加入房间：Room={RoomId} Participant={ParticipantId} Reconnect={Reconnect}",
                room.RoomId, join.Participant.ParticipantId, join.IsReconnect);

            Audit(new AuditEvent
            {
                EventType = join.IsReconnect ? "room.reconnected" : "room.joined",
                Category = AuditCategory.Room,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = join.Participant.Role.ToString(),
                ConnectionId = actor.ConnectionId,
                TargetType = "room",
                TargetId = room.RoomId,
                TargetName = room.RoomName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                ParticipantId = join.Participant.ParticipantId,
                SlotIndex = join.Participant.SlotIndex,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId)
            });
            return new JoinRoomResult
            {
                Room = snapshot,
                ParticipantId = join.Participant.ParticipantId,
                ReconnectToken = join.Token,
                ReconnectExpiresAt = join.Participant.ReconnectExpiresAt
            };
        }
        catch (Exception ex)
        {
            Audit(new AuditEvent
            {
                EventType = "room.join_failed",
                Category = AuditCategory.Room,
                Outcome = AuditOutcome.Failure,
                Reason = ex.Message,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ConnectionId = actor.ConnectionId,
                TargetType = "room",
                TargetId = request.RoomId,
                RoomId = request.RoomId
            });

            await _registryGate.WaitAsync(ct);
            try
            {
                if (_userToRoom.TryGetValue(actor.UserId, out var current)
                    && current == request.RoomId)
                    _userToRoom.TryRemove(actor.UserId, out _);
            }
            finally
            {
                _registryGate.Release();
            }
            throw;
        }
    }

    public async Task LeaveRoomAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
        
        var result = await room.EnqueueAsync(() =>
        {
            var participant = FindByConnection(room, actor.ConnectionId);
            if (participant is null) return (Participant: (RoomParticipant?)null, NewHost: (RoomParticipant?)null, Destroy: false);

            room.Participants.TryRemove(participant.ParticipantId, out _);
            ClearInput(room, participant);
            RoomParticipant? newHost = null;
            var destroy = false;
            if (participant.ParticipantId == room.HostParticipantId)
            {
                newHost = PromoteNextHost(room);
                if (newHost is not null)
                {
                    RoomLog(room.RoomId).Information("房主已迁移（离开）：Room={RoomId} NewHost={NewHost}",
                        room.RoomId, newHost.UserName);
                    AuditHostTransferred(room, newHost, "left");
                }
                destroy = newHost is null;
            }
            room.LastActiveAt = DateTime.UtcNow;
            room.RefreshCounts();
            room.Version++;
            return (Participant: participant, NewHost: newHost, Destroy: destroy);
        }, ct);

        if (result.Participant is null) return;
        RoomLog(room.RoomId).Information("玩家离开房间：Room={RoomId} UserName={UserName} SlotIndex={SlotIndex}",
            room.RoomId, result.Participant.UserName, result.Participant.SlotIndex);
        Audit(new AuditEvent
        {
            EventType = "room.left",
            Category = AuditCategory.Room,
            ActorUserId = result.Participant.UserId,
            ActorUserName = result.Participant.UserName,
            ActorRole = result.Participant.Role.ToString(),
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            ParticipantId = result.Participant.ParticipantId,
            SlotIndex = result.Participant.SlotIndex,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId),
            Detail = result.Destroy ? "{\"destroy\":true}" : null
        });
        RemoveParticipantMappings(result.Participant);
        await RemoveTransportGroupsAsync(room, result.Participant, ct);
        await _hubContext.Clients.Group(room.RoomGroupName)
            .PlayerLeft(result.Participant.ParticipantId, result.Participant.SlotIndex);
        if (result.NewHost is not null)
            await _hubContext.Clients.Group(room.RoomGroupName).HostChanged(result.NewHost.ParticipantId);

        if (result.Destroy)
        {
            await DestroyRoomAsync(room.RoomId, "房主离开且没有可迁移玩家", ct);
            return;
        }

        var snapshot = UpdateSnapshot(room);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        await BroadcastRoomListUpdatedAsync();
    }

    public async Task MarkDisconnectedAsync(string connectionId, CancellationToken ct = default)
    {
        if (!_connectionToRoom.TryGetValue(connectionId, out var roomId)
            || !_rooms.TryGetValue(roomId, out var room)) return;
        
        var (changed, newHost) = await room.EnqueueAsync<(bool Changed, RoomParticipant? NewHost)>(() =>
        {
            var participant = FindByConnection(room, connectionId);
            if (participant is null || !participant.IsConnected) return (false, null);
            participant.IsConnected = false;
            participant.DisconnectedAt = DateTime.UtcNow;
            ClearInput(room, participant);

            Audit(new AuditEvent
            {
                EventType = "room.disconnected",
                Category = AuditCategory.Room,
                ActorUserId = participant.UserId,
                ActorUserName = participant.UserName,
                ActorRole = participant.Role.ToString(),
                ConnectionId = participant.ConnectionId,
                TargetType = "room",
                TargetId = room.RoomId,
                TargetName = room.RoomName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                ParticipantId = participant.ParticipantId,
                SlotIndex = participant.SlotIndex,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId)
            });

            RoomParticipant? newHost = null;
            if (participant.ParticipantId == room.HostParticipantId)
            {
                newHost = PromoteNextHost(room);
                if (newHost is not null)
                {
                    RoomLog(room.RoomId).Information("房主已迁移（断线）：Room={RoomId} NewHost={NewHost}",
                        room.RoomId, newHost.UserName);
                    AuditHostTransferred(room, newHost, "disconnected");
                }
            }

            room.RefreshCounts();
            room.Version++;
            return (true, newHost);
        }, ct);

        if (!changed) return;
        var snapshot = UpdateSnapshot(room);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        if (newHost is not null)
            await _hubContext.Clients.Group(room.RoomGroupName).HostChanged(newHost.ParticipantId);
        await BroadcastRoomListUpdatedAsync();
    }

    public IReadOnlyList<RoomListItem> GetRoomList()
        => _snapshots.Values
            .Where(r => r.State is not RoomState.Closing and not RoomState.Closed)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new RoomListItem
            {
                RoomId = r.RoomId,
                RoomName = r.RoomName,
                Players = r.CurrentPlayers,
                MaxPlayers = r.MaxPlayers,
                HasPassword = r.IsPrivate,
                GameName = r.GameName,
                CreatedAt = r.CreatedAt,
                LatencyMs = 0,
                HostName = r.Slots.FirstOrDefault(p => p.ParticipantId == r.HostParticipantId)?.Nickname ?? "---",
                IsPlaying = r.State is RoomState.Starting or RoomState.Playing or RoomState.Paused
            })
            .ToList();

    public Task<RoomInfo?> GetRoomInfoAsync(
        string roomId,
        MultiplayerActor actor,
        CancellationToken ct = default)
    {
        ValidateActor(actor);
        if (!_snapshots.TryGetValue(roomId, out var snapshot))
            return Task.FromResult<RoomInfo?>(null);

        // 私密房间仅成员可查看详情
        if (snapshot.IsPrivate
            && (!_userToRoom.TryGetValue(actor.UserId, out var actorRoom) || actorRoom != roomId))
            return Task.FromResult<RoomInfo?>(null);

        return Task.FromResult<RoomInfo?>(CloneSnapshot(snapshot));
    }

    public string? FindRoomIdByConnection(string connectionId)
        => _connectionToRoom.TryGetValue(connectionId, out var roomId) ? roomId : null;

    public async Task KickPlayerAsync(
        MultiplayerActor actor,
        string targetParticipantId,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
                var kicked = await room.EnqueueAsync(() =>
        {
            var requestor = RequireParticipant(room, actor.ConnectionId);
            RequireHost(room, requestor);
            if (requestor.ParticipantId == targetParticipantId)
                throw new InvalidOperationException("房主不能踢出自己，请使用离开或关闭房间");
            if (!room.Participants.TryGetValue(targetParticipantId, out var target))
                throw new InvalidOperationException("目标玩家不存在");
            if (target.Role == PlayerRole.Host)
                throw new InvalidOperationException("不能踢出房主");

            room.Participants.TryRemove(targetParticipantId, out _);
            ClearInput(room, target);
            room.RefreshCounts();
            room.Version++;
            return target;
        }, ct);

        RoomLog(room.RoomId).Information("踢出玩家：Room={RoomId} KickedUser={UserName} Operator={OperatorUserName}",
            room.RoomId, kicked.UserName, actor.UserName);
        Audit(new AuditEvent
        {
            EventType = "room.kicked",
            Category = AuditCategory.Room,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "user",
            TargetId = kicked.UserId,
            TargetName = kicked.UserName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            ParticipantId = kicked.ParticipantId,
            SlotIndex = kicked.SlotIndex,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId)
        });
        RemoveParticipantMappings(kicked);
        await RemoveTransportGroupsAsync(room, kicked, ct);
        await _hubContext.Clients.Client(kicked.ConnectionId).Kicked("你已被房主移出房间");
        await _hubContext.Clients.Group(room.RoomGroupName).PlayerLeft(kicked.ParticipantId, kicked.SlotIndex);
        var snapshot = UpdateSnapshot(room);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        await BroadcastRoomListUpdatedAsync();
    }

    public async Task PromoteSpectatorAsync(
        MultiplayerActor actor,
        string targetParticipantId,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
        
        var (success, connId, userName, slotIndex) = await room.EnqueueAsync(() =>
        {
            var requestor = RequireParticipant(room, actor.ConnectionId);
            RequireHost(room, requestor);

            if (!room.Participants.TryGetValue(targetParticipantId, out var target))
                throw new InvalidOperationException("目标玩家不存在");
            if (target.Role != PlayerRole.Spectator)
                throw new InvalidOperationException("目标玩家不是观战者");

            var playerCount = room.Participants.Values.Count(p => p.Role != PlayerRole.Spectator);
            if (playerCount >= room.MaxPlayers)
                throw new InvalidOperationException("房间已满，无法提升观战者为玩家");

            var usedSlots = room.Participants.Values
                .Where(p => p.Role != PlayerRole.Spectator)
                .Select(p => p.SlotIndex).ToHashSet();
            var freeSlot = -1;
            for (int i = 0; i < room.MaxPlayers; i++)
            {
                if (!usedSlots.Contains(i)) { freeSlot = i; break; }
            }
            if (freeSlot < 0)
                throw new InvalidOperationException("没有可用槽位");

            target.Role = PlayerRole.Guest;
            target.SlotIndex = freeSlot;
            room.InputStates[freeSlot] = new PlayerInputState();
            room.RefreshCounts();
            room.Version++;
            return (true, target.ConnectionId, target.UserName, freeSlot);
        }, ct);

        if (success)
        {
            RoomLog(room.RoomId).Information("提升观战者为玩家：Room={RoomId} UserName={UserName} Slot={SlotIndex}",
                room.RoomId, userName, slotIndex);
            Audit(new AuditEvent
            {
                EventType = "room.spectator_promoted",
                Category = AuditCategory.Room,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = "Host",
                ConnectionId = actor.ConnectionId,
                TargetType = "user",
                TargetId = targetParticipantId,
                TargetName = userName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                SlotIndex = slotIndex,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId)
            });
        }
        if (success && connId is not null)
        {
            await _hubContext.Groups.RemoveFromGroupAsync(connId, room.SpectatorGroupName, ct);
            await _hubContext.Groups.AddToGroupAsync(connId, room.PlayerGroupName, ct);
        }
        if (success)
        {
            var snapshot = UpdateSnapshot(room);
            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
            await BroadcastRoomListUpdatedAsync();
        }
    }

    public async Task DemotePlayerAsync(
        MultiplayerActor actor,
        string targetParticipantId,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
        
        var (success, connId, userName, oldSlot) = await room.EnqueueAsync(() =>
        {
            var requestor = RequireParticipant(room, actor.ConnectionId);
            RequireHost(room, requestor);

            if (!room.Participants.TryGetValue(targetParticipantId, out var target))
                throw new InvalidOperationException("目标玩家不存在");
            if (target.Role != PlayerRole.Guest)
                throw new InvalidOperationException("只能降级普通玩家");
            if (target.ParticipantId == room.HostParticipantId)
                throw new InvalidOperationException("不能降级房主");

            ClearInput(room, target);
            var oldSlot = target.SlotIndex;
            target.Role = PlayerRole.Spectator;
            target.SlotIndex = 4;
            if (oldSlot is >= 0 and < 4)
                room.InputStates[oldSlot] = new PlayerInputState();
            room.RefreshCounts();
            room.Version++;
            return (true, target.ConnectionId, target.UserName, oldSlot);
        }, ct);

        if (success)
        {
            RoomLog(room.RoomId).Information("降级玩家为观战者：Room={RoomId} UserName={UserName} OldSlot={OldSlot}",
                room.RoomId, userName, oldSlot);
            Audit(new AuditEvent
            {
                EventType = "room.spectator_demoted",
                Category = AuditCategory.Room,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = "Host",
                ConnectionId = actor.ConnectionId,
                TargetType = "user",
                TargetId = targetParticipantId,
                TargetName = userName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                SlotIndex = oldSlot,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId)
            });
        }
        if (success && connId is not null)
        {
            await _hubContext.Groups.RemoveFromGroupAsync(connId, room.PlayerGroupName, ct);
            await _hubContext.Groups.AddToGroupAsync(connId, room.SpectatorGroupName, ct);
        }
        if (success)
        {
            var snapshot = UpdateSnapshot(room);
            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
            await BroadcastRoomListUpdatedAsync();
        }
    }

    public async Task ReassignSlotAsync(
        MultiplayerActor actor,
        string targetParticipantId,
        int newSlotIndex,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
                await room.EnqueueAsync(() =>
        {
            var requestor = RequireParticipant(room, actor.ConnectionId);
            RequireHost(room, requestor);
            if (!room.Participants.TryGetValue(targetParticipantId, out var target))
                throw new InvalidOperationException("目标玩家不存在");
            if (newSlotIndex is < 0 or > 3)
                throw new InvalidOperationException("槽位必须在 0-3 之间");
            if (newSlotIndex >= room.MaxPlayers)
                throw new InvalidOperationException($"当前房间最多 {room.MaxPlayers} 名玩家，不能分配到槽位 {newSlotIndex + 1}P");
            if (target.Role == PlayerRole.Spectator)
                throw new InvalidOperationException("不能重分配观战者的槽位");
            if (target.SlotIndex == newSlotIndex)
                return;

            var oldSlotIndex = target.SlotIndex;
            ClearInput(room, target);

            var occupant = room.Participants.Values
                .FirstOrDefault(p => p.ParticipantId != targetParticipantId
                    && p.SlotIndex == newSlotIndex
                    && p.Role != PlayerRole.Spectator);

            if (occupant is not null)
            {
                ClearInput(room, occupant);
                occupant.SlotIndex = oldSlotIndex;
            }

            if (oldSlotIndex is >= 0 and < 4)
                room.InputStates[oldSlotIndex] = new PlayerInputState();
            room.InputStates[newSlotIndex] = new PlayerInputState();
            target.SlotIndex = newSlotIndex;
            room.Version++;
                RoomLog(room.RoomId).Information("槽位重分配：Room={RoomId} Participant={ParticipantId} OldSlot={OldSlot} NewSlot={NewSlot} Occupant={Occupant}",
                    room.RoomId, targetParticipantId, oldSlotIndex, newSlotIndex, occupant?.ParticipantId ?? "(无)");
                Audit(new AuditEvent
                {
                    EventType = "room.slot_reassigned",
                    Category = AuditCategory.Room,
                    ActorUserId = actor.UserId,
                    ActorUserName = actor.UserName,
                    ActorRole = "Host",
                    ConnectionId = actor.ConnectionId,
                    TargetType = "user",
                    TargetId = targetParticipantId,
                    TargetName = target.UserName,
                    RoomId = room.RoomId,
                    RoomName = room.RoomName,
                    SlotIndex = newSlotIndex,
                    RomId = room.RomId,
                    RomName = GetRomName(room.RomId),
                    Detail = $"{{\"oldSlot\":{oldSlotIndex},\"newSlot\":{newSlotIndex}}}"
                });
            }, ct);

            var snapshot = UpdateSnapshot(room);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        await BroadcastRoomListUpdatedAsync();
    }

    public async Task StartGameAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
                await room.EnqueueAsync(async () =>
        {
            var participant = RequireParticipant(room, actor.ConnectionId);
            RequireHost(room, participant);
            if (room.State != RoomState.Waiting)
                throw new InvalidOperationException("当前房间状态不能开始游戏");
            if (string.IsNullOrWhiteSpace(room.RomId))
                throw new InvalidOperationException("未选择 ROM");
            if (room.ConnectedPlayers < 2)
                throw new InvalidOperationException("至少需要 2 名玩家才能开始游戏");

            room.State = RoomState.Starting;
            room.Version++;
            var runner = await _nesInstanceManager.CreateAsync(
                room.RoomId, room.RomId, fourPlayer: room.MaxPlayers > 2);
            if (runner is null)
            {
                room.State = RoomState.Waiting;
                room.Version++;
                throw new InvalidOperationException("NES 引擎创建失败");
            }

            runner.SetUserName(room.HostStorageKey);
            room.Runner = runner;
            room.State = RoomState.Playing;
            room.PauseGate.Set();
            room.Version++;

            // ★ 先广播 GameStarted 让客户端有时间创建 Canvas，再启动帧管线
            var snapshot = UpdateSnapshot(room);
            await _hubContext.Clients.Group(room.RoomGroupName).GameStarted();
            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
            await BroadcastRoomListUpdatedAsync();

            StartFramePipelines(room);
            RoomLog(room.RoomId).Information("游戏已启动：Room={RoomId} RomId={RomId} MaxPlayers={MaxPlayers}",
                room.RoomId, room.RomId, room.MaxPlayers);
            Audit(new AuditEvent
            {
                EventType = "room.game_started",
                Category = AuditCategory.Game,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = "Host",
                ConnectionId = actor.ConnectionId,
                TargetType = "room",
                TargetId = room.RoomId,
                TargetName = room.RoomName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId)
            });
            return true;
        }, ct);
    }

    public async Task PauseGameAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
        var changed = await room.EnqueueAsync(() =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            if (room.State == RoomState.Paused) return false; // 幂等：重复暂停不算错误
            if (room.State != RoomState.Playing)
                throw new InvalidOperationException("游戏当前未运行");
            room.State = RoomState.Paused;
            room.PauseGate.Reset();
            room.Version++;
            return true;
        }, ct);
        if (!changed) return;
        RoomLog(room.RoomId).Information("游戏已暂停：Room={RoomId} Operator={UserName}", room.RoomId, actor.UserName);
        Audit(new AuditEvent
        {
            EventType = "room.paused",
            Category = AuditCategory.Game,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId)
        });
        await BroadcastStateAsync(room, c => c.GamePaused());
    }

    public async Task ResumeGameAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
        var changed = await room.EnqueueAsync(() =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            if (room.State == RoomState.Playing) return false; // 幂等：重复恢复不算错误
            if (room.State != RoomState.Paused)
                throw new InvalidOperationException("游戏当前未运行");
            room.State = RoomState.Playing;
            room.PauseGate.Set();
            room.Version++;
            return true;
        }, ct);
        if (!changed) return;
        RoomLog(room.RoomId).Information("游戏已恢复：Room={RoomId} Operator={UserName}", room.RoomId, actor.UserName);
        Audit(new AuditEvent
        {
            EventType = "room.resumed",
            Category = AuditCategory.Game,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId)
        });
        await BroadcastStateAsync(room, c => c.GameResumed());
    }

    public async Task ResetGameAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
                await room.EnqueueAsync(() =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            if (room.State is not RoomState.Playing and not RoomState.Paused)
                throw new InvalidOperationException("游戏尚未开始");
            room.Runner?.Reset();
        }, ct);
        RoomLog(room.RoomId).Information("游戏已复位：Room={RoomId} Operator={UserName}", room.RoomId, actor.UserName);
        Audit(new AuditEvent
        {
            EventType = "room.reset",
            Category = AuditCategory.Game,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId)
        });
        await _hubContext.Clients.Group(room.RoomGroupName).GameReset();
    }

    public async Task ChangeGameAsync(
        MultiplayerActor actor,
        string romId,
        CancellationToken ct = default)
    {
        ValidateIdentifier(romId, nameof(romId));
        if (!TryGetActorRoom(actor, out var room)) return;
                var oldRomId = room.RomId ?? "(无)";
        await room.EnqueueAsync(async () =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            if (room.State is RoomState.Closing or RoomState.Closed or RoomState.Starting)
                throw new InvalidOperationException("当前房间状态不能更换游戏");

            await StopFramePipelinesAsync(room);
            _nesInstanceManager.Destroy(room.RoomId);
            room.Runner = null;
            room.RomId = romId;

            var runner = await _nesInstanceManager.CreateAsync(
                room.RoomId, romId, fourPlayer: room.MaxPlayers > 2);
            if (runner is null)
            {
                room.State = RoomState.Waiting;
                room.Version++;
                throw new InvalidOperationException($"ROM 加载失败：{romId}");
            }
            runner.SetUserName(room.HostStorageKey);
            room.Runner = runner;
            for (var i = 0; i < room.InputStates.Length; i++) room.InputStates[i] = new PlayerInputState();
            room.State = RoomState.Playing;
            room.PauseGate.Set();
            room.Version++;

            // ★ 先广播 GameStarted 让客户端有时间创建 Canvas，再启动帧管线
            var snapshot = UpdateSnapshot(room);
            await _hubContext.Clients.Group(room.RoomGroupName).GameStarted();
            await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
            await BroadcastRoomListUpdatedAsync();

            StartFramePipelines(room);
            return true;
        }, ct);
        RoomLog(room.RoomId).Information("更换游戏：Room={RoomId} OldRomId={OldRomId} NewRomId={NewRomId}",
            room.RoomId, oldRomId, romId);
        Audit(new AuditEvent
        {
            EventType = "room.game_changed",
            Category = AuditCategory.Game,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = romId,
            RomName = GetRomName(romId),
            Detail = $"{{\"oldRomId\":\"{oldRomId}\"}}"
        });
    }

    public Task ProcessPlayerInputAsync(
        MultiplayerActor actor,
        GameInputPayload input,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return Task.CompletedTask;
        if ((input.ButtonFlags & ~AllowedButtonMask) != 0)
            throw new InvalidOperationException("输入包含未定义的按钮标志");

        return room.EnqueueAsync(() =>
        {
            var participant = RequireParticipant(room, actor.ConnectionId);
            if (!participant.IsConnected || participant.Role == PlayerRole.Spectator) return;
            if (participant.SlotIndex is < 0 or >= 4) return;
            var state = room.InputStates[participant.SlotIndex];
            Volatile.Write(ref state.ButtonFlags, input.ButtonFlags);
            Interlocked.Exchange(ref state.LastInputTicks, Stopwatch.GetTimestamp());
        }, ct);
    }

    public async Task UpdateLatencyAsync(
        MultiplayerActor actor,
        int latencyMs,
        CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return;
                await room.EnqueueAsync(() =>
        {
            var participant = RequireParticipant(room, actor.ConnectionId);
            participant.LatencyMs = Math.Clamp(latencyMs, 0, 60_000);
            if (participant.SlotIndex is >= 0 and < 4)
                Volatile.Write(ref room.InputStates[participant.SlotIndex].LatencyMs, participant.LatencyMs);
            room.Version++;
        }, ct);
        // 广播房间更新以刷新客户端信号显示
        var snapshot = UpdateSnapshot(room);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
    }

    public async Task<byte[]?> GetRoomSaveStateAsync(MultiplayerActor actor, CancellationToken ct = default)
    {
        if (!TryGetActorRoom(actor, out var room)) return null;
        var data = await room.EnqueueAsync(() =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            return room.Runner?.GetState();
        }, ct);

        if (data is not null)
        {
            Audit(new AuditEvent
            {
                EventType = "room.save_requested",
                Category = AuditCategory.Save,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = "Host",
                ConnectionId = actor.ConnectionId,
                TargetType = "room",
                TargetId = room.RoomId,
                TargetName = room.RoomName,
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId),
                Detail = $"{{\"sizeBytes\":{data.Length}}}"
            });
        }

        return data;
    }

    public Task LoadRoomSaveStateAsync(
        MultiplayerActor actor,
        byte[] stateData,
        CancellationToken ct = default)
    {
        if (stateData is null or { Length: 0 })
            throw new ArgumentException("存档数据为空", nameof(stateData));
        if (stateData.Length > 8 * 1024 * 1024)
            throw new InvalidOperationException("存档数据超过 8 MiB 上限");

        if (!TryGetActorRoom(actor, out var room)) return Task.CompletedTask;
                return room.EnqueueAsync(() =>
        {
            RequireHost(room, RequireParticipant(room, actor.ConnectionId));
            if (room.Runner is null) throw new InvalidOperationException("游戏尚未开始");
            room.Runner.LoadState(stateData);
            RoomLog(room.RoomId).Information("存档已加载：Room={RoomId} Size={SizeBytes} Operator={UserName}", room.RoomId, stateData.Length, actor.UserName);
        Audit(new AuditEvent
        {
            EventType = "save.loaded",
            Category = AuditCategory.Save,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = "Host",
            ConnectionId = actor.ConnectionId,
            TargetType = "room",
            TargetId = room.RoomId,
            TargetName = room.RoomName,
            RoomId = room.RoomId,
            RoomName = room.RoomName,
            RomId = room.RomId,
            RomName = GetRomName(room.RomId),
            Detail = $"{{\"sizeBytes\":{stateData.Length}}}"
        });
        }, ct);
    }

    private void StartFramePipelines(GameRoom room)
    {
        room.Generation++;
        var generation = room.Generation;
        room.FrameCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        room.FrameChannel = Channel.CreateBounded<RawRoomFrame>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        room.FrameLoopTask = RunFrameLoopAsync(room, generation, room.FrameCts.Token);
        room.EncodeLoopTask = RunEncodeLoopAsync(room, generation, room.FrameCts.Token);
    }

    private async Task RunFrameLoopAsync(GameRoom room, int generation, CancellationToken ct)
    {
        var intervalTicks = (long)(Stopwatch.Frequency / 60.0);
        var clock = Stopwatch.StartNew();
        long nextTick = clock.ElapsedTicks;

        try
        {
            while (!ct.IsCancellationRequested && room.Generation == generation)
            {
                await room.PauseGate.WaitAsync(ct);
                var now = clock.ElapsedTicks;
                if (now < nextTick)
                {
                    var delay = TimeSpan.FromSeconds((nextTick - now) / (double)Stopwatch.Frequency);
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                    now = clock.ElapsedTicks;
                }

                var overdue = Math.Max(0, now - nextTick);
                var steps = Math.Clamp(1 + (int)(overdue / intervalTicks), 1, 10);
                var runner = room.Runner;
                if (runner is null) break;
                var input = room.CollectInputs();
                for (var i = 0; i < steps; i++) runner.Tick(input);
                nextTick += intervalTicks * steps;
                if (clock.ElapsedTicks - nextTick > intervalTicks * 10) nextTick = clock.ElapsedTicks;

                var rle = runner.GetFrameRle();
                if (rle is null) continue;
                var audio = runner.SoundBuffer.TryCollectSamples(2048);
                room.FrameChannel?.Writer.TryWrite(new RawRoomFrame(
                    runner.FrameCount,
                    rle,
                    audio.Length == 0 ? null : audio,
                    Volatile.Read(ref room.ConnectedPlayers)));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RoomLog(room.RoomId).Error(ex, "联机模拟循环异常：Room={RoomId}", room.RoomId);
        }
        finally
        {
            room.FrameChannel?.Writer.TryComplete();
        }
    }

    private async Task RunEncodeLoopAsync(GameRoom room, int generation, CancellationToken ct)
    {
        if (room.FrameChannel is null) return;
        // 观战者音频累积：奇帧不发送视频，但累积音频到偶帧合并发送，保证 60Hz 音频速率
        var pendingSpectatorAudio = new List<byte>();
        await foreach (var raw in room.FrameChannel.Reader.ReadAllAsync(ct))
        {
            if (room.Generation != generation) break;
            try
            {
                // ★ raw.Pixels 已包含锁内编码的 RLE16 数据，无需二次编码
                var playerFrame = new FrameDataPayload
                {
                    RoomId = room.RoomId,
                    FrameNumber = raw.FrameNumber,
                    FrameData = raw.Pixels,
                    AudioData = raw.AudioData,
                    PlayerCount = raw.PlayerCount,
                    Timestamp = DateTime.UtcNow
                };
                var sends = new List<Task>
                {
                    _hubContext.Clients.Group(room.PlayerGroupName).ReceiveFrame(playerFrame)
                };
                // 观众视频 30 FPS（偶帧发送），音频合并奇帧累积的数据以保持 60Hz 速率
                if (Volatile.Read(ref room.ConnectedSpectators) > 0)
                {
                    if (raw.AudioData is { Length: > 0 })
                        pendingSpectatorAudio.AddRange(raw.AudioData);

                    if ((raw.FrameNumber & 1) == 0)
                    {
                        var combinedAudio = pendingSpectatorAudio.Count > 0
                            ? pendingSpectatorAudio.ToArray()
                            : null;
                        pendingSpectatorAudio.Clear();

                        sends.Add(_hubContext.Clients.Group(room.SpectatorGroupName).ReceiveFrame(new FrameDataPayload
                        {
                            RoomId = room.RoomId,
                            FrameNumber = raw.FrameNumber,
                            FrameData = raw.Pixels,
                            AudioData = combinedAudio,
                            PlayerCount = raw.PlayerCount,
                            Timestamp = playerFrame.Timestamp
                        }));
                    }
                }
                else
                {
                    // 无观战者时清空累积音频，避免重新加入后混入旧音频
                    pendingSpectatorAudio.Clear();
                }
                await Task.WhenAll(sends);
            }
            catch (Exception ex)
            {
                RoomLog(room.RoomId).Warning(ex, "联机帧编码/发送失败：Room={RoomId} Frame={FrameNumber}", room.RoomId, raw.FrameNumber);
            }
        }
    }

    private async Task StopFramePipelinesAsync(GameRoom room)
    {
        room.Generation++;
        room.FrameCts?.Cancel();
        room.PauseGate.Set();
        room.FrameChannel?.Writer.TryComplete();

        var tasks = new[] { room.FrameLoopTask, room.EncodeLoopTask }.Where(t => t is not null).Cast<Task>();
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (OperationCanceledException) { } // 预期：取消令牌触发的正常退出
        catch (TimeoutException) { RoomLog(room.RoomId).Warning("停止房间管线超时：Room={RoomId}", room.RoomId); }
        catch (Exception ex) when (ex is not OperationCanceledException) { RoomLog(room.RoomId).Warning(ex, "停止房间管线异常：Room={RoomId}", room.RoomId); }

        room.FrameCts?.Dispose();
        room.FrameCts = null;
        room.FrameLoopTask = null;
        room.EncodeLoopTask = null;
        room.FrameChannel = null;
    }

    private async Task DestroyRoomAsync(string roomId, string reason, CancellationToken ct = default)
    {
        if (!_rooms.TryRemove(roomId, out var room)) return;
                var participantCount = room.Participants.Count;
        var connectedPlayers = room.ConnectedPlayers;
        var connectedSpectators = room.ConnectedSpectators;
        var gameState = room.State;
        var gameDuration = room.State is RoomState.Playing or RoomState.Paused
            ? (int)(DateTime.UtcNow - room.CreatedAt).TotalSeconds
            : 0;
        _snapshots.TryRemove(roomId, out _);

        try
        {
            await room.EnqueueAsync(async () =>
            {
                if (room.State == RoomState.Closed) return true;
                room.State = RoomState.Closing;
                room.ClosingAt = DateTime.UtcNow;
                room.Version++;
                await StopFramePipelinesAsync(room);
                _nesInstanceManager.Destroy(room.RoomId);
                room.Runner = null;
                room.State = RoomState.Closed;
                room.Version++;
                return true;
            }, ct);

            foreach (var participant in room.Participants.Values)
                RemoveParticipantMappings(participant);
            await _hubContext.Clients.Group(room.RoomGroupName).RoomClosed(reason);
        }
        finally
        {
            await room.DisposeAsync();
            await BroadcastRoomListUpdatedAsync();
            RoomLog(room.RoomId).Information("房间已销毁：Room={RoomId} Reason={Reason} Participants={Participants} Players={Players} Spectators={Spectators} State={State} Duration={Duration}s",
                roomId, reason, participantCount, connectedPlayers, connectedSpectators, gameState, gameDuration);
            Audit(new AuditEvent
            {
                EventType = "room.destroyed",
                Category = AuditCategory.Room,
                ActorUserName = "系统",
                ActorRole = "System",
                TargetType = "room",
                TargetId = roomId,
                TargetName = room.RoomName,
                RoomId = roomId,
                RoomName = room.RoomName,
                RomId = room.RomId,
                RomName = GetRomName(room.RomId),
                Reason = reason,
                Detail = $"{{\"participants\":{participantCount},\"players\":{connectedPlayers},\"spectators\":{connectedSpectators},\"state\":\"{gameState}\",\"durationSeconds\":{gameDuration}}}"
            });
        }
    }

    private async Task RunCleanupLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CleanupInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var room in _rooms.Values.ToArray())
                    await CleanupRoomAsync(room, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task CleanupRoomAsync(GameRoom room, CancellationToken ct)
    {
        var cleanup = await room.EnqueueAsync(() =>
        {
            var now = DateTime.UtcNow;
            var removed = room.Participants.Values
                .Where(p => !p.IsConnected && p.DisconnectedAt.HasValue
                    && now - p.DisconnectedAt.Value > ReconnectGrace)
                .ToList();
            foreach (var participant in removed)
            {
                room.Participants.TryRemove(participant.ParticipantId, out _);
                ClearInput(room, participant);
            }

            RoomParticipant? newHost = null;
            if (removed.Any(p => p.ParticipantId == room.HostParticipantId))
            {
                newHost = PromoteNextHost(room);
                if (newHost is not null)
                    RoomLog(room.RoomId).Information("房主已迁移（清理移除）：Room={RoomId} NewHost={NewHost}",
                        room.RoomId, newHost.UserName);
            }

            // 检测房主是否存在且连接——房主断线且无可用 Guest 晋升时销毁房间
            var hostMissing = false;
            if (newHost is null)
            {
                var currentHost = room.Participants.Values
                    .FirstOrDefault(p => p.ParticipantId == room.HostParticipantId);
                hostMissing = currentHost is not { IsConnected: true };
                if (hostMissing)
                {
                    newHost = PromoteNextHost(room);
                    if (newHost is not null)
                        RoomLog(room.RoomId).Information("房主已迁移（房主缺失）：Room={RoomId} NewHost={NewHost}",
                            room.RoomId, newHost.UserName);
                }
            }

            room.RefreshCounts();
            if (removed.Count > 0) room.Version++;
            var noConnected = room.ConnectedPlayers == 0 && room.ConnectedSpectators == 0;
            var destroy = room.State is RoomState.Closing or RoomState.Closed
                || (noConnected && room.LastActiveAt.HasValue && now - room.LastActiveAt.Value > EmptyRoomTimeout)
                || (room.State == RoomState.Waiting && now - room.CreatedAt > IdleWaitingRoomTimeout)
                // 房主缺失且无可用晋升者 → 销毁
                || (hostMissing && newHost is null && !noConnected);
            return (Removed: removed, NewHost: newHost, Destroy: destroy);
        }, ct);

        foreach (var participant in cleanup.Removed) RemoveParticipantMappings(participant);
        if (cleanup.Destroy)
        {
            await DestroyRoomAsync(room.RoomId, "房间空闲或断线超时", ct);
            return;
        }
        if (cleanup.Removed.Count == 0) return;

        var snapshot = UpdateSnapshot(room);
        if (cleanup.NewHost is not null)
            await _hubContext.Clients.Group(room.RoomGroupName).HostChanged(cleanup.NewHost.ParticipantId);
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        await BroadcastRoomListUpdatedAsync();
    }

    private async Task BroadcastStateAsync(GameRoom room, Func<IMultiplayerClient, Task> notification)
    {
        var snapshot = UpdateSnapshot(room);
        await notification(_hubContext.Clients.Group(room.RoomGroupName));
        await _hubContext.Clients.Group(room.RoomGroupName).RoomUpdated(snapshot);
        await BroadcastRoomListUpdatedAsync();
    }

    private async Task BroadcastRoomListUpdatedAsync()
    {
        try { await _hubContext.Clients.All.RoomListUpdated(GetRoomList().ToList()); }
        catch (Exception ex) { _logger.LogWarning(ex, "广播房间列表失败"); }
    }

    private RoomInfo UpdateSnapshot(GameRoom room)
    {
        var snapshot = room.CreateSnapshot();
        if (!string.IsNullOrEmpty(room.RomId))
        {
            var romInfo = _romStorage.GetRomInfo(room.RomId);
            snapshot.GameName = romInfo?.GameName ?? room.RomId;
        }
        _snapshots[room.RoomId] = snapshot;
        return CloneSnapshot(snapshot);
    }

    private static RoomInfo CloneSnapshot(RoomInfo source) => new()
    {
        RoomId = source.RoomId,
        RoomName = source.RoomName,
        MaxPlayers = source.MaxPlayers,
        CurrentPlayers = source.CurrentPlayers,
        CurrentSpectators = source.CurrentSpectators,
        IsPrivate = source.IsPrivate,
        GameName = source.GameName,
        RomId = source.RomId,
        HostParticipantId = source.HostParticipantId,
        HostUserName = source.HostUserName,
        State = source.State,
        CreatedAt = source.CreatedAt,
        Version = source.Version,
        Slots = source.Slots.Select(p => new PlayerSlot
        {
            ParticipantId = p.ParticipantId,
            SlotIndex = p.SlotIndex,
            Nickname = p.Nickname,
            IsConnected = p.IsConnected,
            LatencyMs = p.LatencyMs,
            Role = p.Role
        }).ToList()
    };

    private static JoinRoomResult CreateJoinResult(GameRoom room, RoomParticipant participant, string token)
        => new()
        {
            Room = room.CreateSnapshot(),
            ParticipantId = participant.ParticipantId,
            ReconnectToken = token,
            ReconnectExpiresAt = participant.ReconnectExpiresAt
        };

    private static PlayerSlot ToSnapshot(RoomParticipant participant) => new()
    {
        ParticipantId = participant.ParticipantId,
        SlotIndex = participant.SlotIndex,
        Nickname = participant.UserName,
        IsConnected = participant.IsConnected,
        LatencyMs = participant.LatencyMs,
        Role = participant.Role
    };

    private GameRoom GetActorRoom(MultiplayerActor actor)
    {
        ValidateActor(actor);
        if (!TryGetActorRoom(actor, out var room))
            throw new InvalidOperationException("当前连接不在房间中");
        return room;
    }

    private bool TryGetActorRoom(MultiplayerActor actor, out GameRoom room)
    {
        if (_connectionToRoom.TryGetValue(actor.ConnectionId, out var roomId)
            && _rooms.TryGetValue(roomId, out var found))
        {
            room = found;
            return true;
        }
        room = null!;
        return false;
    }

    private static RoomParticipant RequireParticipant(GameRoom room, string connectionId)
        => FindByConnection(room, connectionId)
            ?? throw new InvalidOperationException("当前连接不是房间成员");

    private static RoomParticipant? FindByConnection(GameRoom room, string connectionId)
        => room.Participants.Values.FirstOrDefault(p => p.ConnectionId == connectionId);

    private static void RequireHost(GameRoom room, RoomParticipant participant)
    {
        if (participant.ParticipantId != room.HostParticipantId || participant.Role != PlayerRole.Host)
            throw new InvalidOperationException("仅房主可执行此操作");
    }

    private static RoomParticipant? PromoteNextHost(GameRoom room)
    {
        var next = room.Participants.Values
            .Where(p => p.IsConnected && p.Role == PlayerRole.Guest)
            .OrderBy(p => p.JoinedAt)
            .FirstOrDefault();
        if (next is null) return null;

        next.Role = PlayerRole.Host;
        room.HostParticipantId = next.ParticipantId;
        room.HostUserName = next.UserName;
        room.HostStorageKey = next.StorageKey;
        room.Runner?.SetUserName(next.StorageKey);
        return next;
    }

    private void RemoveParticipantMappings(RoomParticipant participant)
    {
        _connectionToRoom.TryRemove(participant.ConnectionId, out _);
        if (_userToRoom.TryGetValue(participant.UserId, out var mappedRoomId)
            && (!_rooms.TryGetValue(mappedRoomId, out var mappedRoom)
                || !mappedRoom.Participants.Values.Any(p => p.UserId == participant.UserId)))
            _userToRoom.TryRemove(participant.UserId, out _);
    }

    private Task RemoveTransportGroupsAsync(
        GameRoom room,
        RoomParticipant participant,
        CancellationToken ct)
        => Task.WhenAll(
            _hubContext.Groups.RemoveFromGroupAsync(participant.ConnectionId, room.RoomGroupName, ct),
            _hubContext.Groups.RemoveFromGroupAsync(
                participant.ConnectionId,
                participant.Role == PlayerRole.Spectator
                    ? room.SpectatorGroupName
                    : room.PlayerGroupName,
                ct));

    private static void ClearInput(GameRoom room, RoomParticipant participant)
    {
        if (participant.SlotIndex is < 0 or >= 4) return;
        Volatile.Write(ref room.InputStates[participant.SlotIndex].ButtonFlags, 0);
        Interlocked.Exchange(ref room.InputStates[participant.SlotIndex].LastInputTicks, 0);
    }

    private static PasswordCredential HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, PasswordIterations, HashAlgorithmName.SHA256, 32);
        return new PasswordCredential(salt, hash, PasswordIterations);
    }

    private static bool VerifyPassword(string? password, PasswordCredential credential)
    {
        if (string.IsNullOrEmpty(password)) return false;
        var actual = Rfc2898DeriveBytes.Pbkdf2(
            password, credential.Salt, credential.Iterations, HashAlgorithmName.SHA256, credential.Hash.Length);
        return CryptographicOperations.FixedTimeEquals(actual, credential.Hash);
    }

    private static void ValidateCreateRequest(CreateRoomRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RoomName) || request.RoomName.Trim().Length > 32)
            throw new InvalidOperationException("房间名称长度必须在 1-32 字符之间");
        // 禁止控制字符和换行符，防止日志注入与 UI 异常
        if (request.RoomName.Any(c => c < 0x20 || c == 0x7F))
            throw new InvalidOperationException("房间名称包含无效字符");
        if (request.IsPrivate && (string.IsNullOrEmpty(request.Password) || request.Password.Length > 64))
            throw new InvalidOperationException("私密房间密码长度必须在 1-64 字符之间");
        if (!string.IsNullOrWhiteSpace(request.RomId)) ValidateIdentifier(request.RomId, nameof(request.RomId));
    }

    private static void ValidateActor(MultiplayerActor actor)
    {
        if (string.IsNullOrWhiteSpace(actor.UserId)
            || string.IsNullOrWhiteSpace(actor.UserName)
            || string.IsNullOrWhiteSpace(actor.ConnectionId))
            throw new InvalidOperationException("联机身份无效");
        ValidateIdentifier(actor.UserName, nameof(actor.UserName));
    }

    private static void ValidateIdentifier(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 64
            || value is "." or ".."
            || Path.IsPathRooted(value)
            || value.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
            throw new ArgumentException("标识格式无效", name);
    }

    private static string CreateRoomId()
    {
        var bytes = RandomNumberGenerator.GetBytes(4);
        var value = (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24)) % 1_000_000;
        return value.ToString("D6");
    }

    public async ValueTask DisposeAsync()
    {
        _logger.LogInformation("RoomService 已释放");
        if (!_lifetimeCts.IsCancellationRequested)
            await StopAsync(CancellationToken.None);
        _registryGate.Dispose();
        _lifetimeCts.Dispose();
    }
}
