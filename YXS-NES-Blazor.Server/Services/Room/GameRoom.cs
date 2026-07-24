using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using YXS_NES_Blazor.Server.Models.Game;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Room;

/// <summary>每房间独立运行时。所有成员和状态命令通过单消费者队列串行执行。</summary>
internal sealed class GameRoom : IAsyncDisposable
{
    private readonly Channel<Func<ValueTask>> _commands = Channel.CreateBounded<Func<ValueTask>>(
        new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Task _commandLoop;

    public string RoomId { get; }
    public string RoomGroupName => $"room_{RoomId}";
    public string PlayerGroupName => $"room_{RoomId}_players";
    public string SpectatorGroupName => $"room_{RoomId}_spectators";
    public string RoomName { get; set; }
    public int MaxPlayers { get; set; }
    public int MaxSpectators { get; set; }
    public bool IsPrivate => Password is not null;
    public PasswordCredential? Password { get; set; }
    public string? RomId { get; set; }
    public RoomState State { get; set; } = RoomState.Waiting;
    public long Version { get; set; }
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public DateTime? LastActiveAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosingAt { get; set; }
    public int Generation { get; set; }

    public string HostParticipantId { get; set; }
    public string HostUserName { get; set; }
    public string HostStorageKey { get; set; }
    public string OriginalHostUserId { get; set; } = "";

    public ConcurrentDictionary<string, RoomParticipant> Participants { get; } = new(StringComparer.Ordinal);
    public PlayerInputState[] InputStates { get; } = { new(), new(), new(), new() };
    public NESRunner? Runner { get; set; }
    public CancellationTokenSource? FrameCts { get; set; }
    public Task? FrameLoopTask { get; set; }
    public Channel<RawRoomFrame>? FrameChannel { get; set; }
    public Task? EncodeLoopTask { get; set; }
    public AsyncManualResetEvent PauseGate { get; } = new(initialState: true);
    public int ConnectedPlayers;
    public int ConnectedSpectators;

    public GameRoom(
        string roomId,
        string roomName,
        int maxPlayers,
        int maxSpectators,
        string hostParticipantId,
        string hostUserName,
        string hostStorageKey)
    {
        RoomId = roomId;
        RoomName = roomName;
        MaxPlayers = maxPlayers;
        MaxSpectators = maxSpectators;
        HostParticipantId = hostParticipantId;
        HostUserName = hostUserName;
        HostStorageKey = hostStorageKey;
        _commandLoop = Task.Run(RunCommandsAsync);
    }

    public async Task<T> EnqueueAsync<T>(Func<ValueTask<T>> command, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(async () =>
        {
            try { completion.TrySetResult(await command()); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, cancellationToken);
        return await completion.Task.WaitAsync(cancellationToken);
    }

    public Task<T> EnqueueAsync<T>(Func<T> command, CancellationToken cancellationToken = default)
        => EnqueueAsync(() => ValueTask.FromResult(command()), cancellationToken);

    public Task EnqueueAsync(Action command, CancellationToken cancellationToken = default)
        => EnqueueAsync(() =>
        {
            command();
            return true;
        }, cancellationToken);

    public RoomInfo CreateSnapshot()
    {
        var slots = Participants.Values
            .OrderBy(p => p.Role == PlayerRole.Spectator ? int.MaxValue : p.SlotIndex)
            .ThenBy(p => p.JoinedAt)
            .Select(p => new PlayerSlot
            {
                ParticipantId = p.ParticipantId,
                SlotIndex = p.SlotIndex,
                Nickname = p.UserName,
                IsConnected = p.IsConnected,
                LatencyMs = p.LatencyMs,
                Role = p.Role
            })
            .ToList();

        return new RoomInfo
        {
            RoomId = RoomId,
            RoomName = RoomName,
            MaxPlayers = MaxPlayers,
            CurrentPlayers = Volatile.Read(ref ConnectedPlayers),
            CurrentSpectators = Volatile.Read(ref ConnectedSpectators),
            IsPrivate = IsPrivate,
            GameName = null,  // 由 RoomService.UpdateSnapshot 通过 RomStorage 解析真实游戏名
            RomId = RomId,
            HostParticipantId = HostParticipantId,
            State = State,
            Slots = slots,
            CreatedAt = CreatedAt,
            Version = Version
        };
    }

    public ControllerState CollectInputs()
    {
        var state = new ControllerState();
        for (var i = 0; i < InputStates.Length; i++)
        {
            if (InputStates[i] == null) continue;
            var flags = Volatile.Read(ref InputStates[i].ButtonFlags);
            switch (i)
            {
                case 0: state.raw0 = flags; break;
                case 1: state.raw1 = flags; break;
                case 2: state.raw2 = flags; break;
                case 3: state.raw3 = flags; break;
            }
            state.valid |= flags != 0;
        }
        return state;
    }

    public void RefreshCounts()
    {
        Volatile.Write(ref ConnectedPlayers,
            Participants.Values.Count(p => p.IsConnected && p.Role != PlayerRole.Spectator));
        Volatile.Write(ref ConnectedSpectators,
            Participants.Values.Count(p => p.IsConnected && p.Role == PlayerRole.Spectator));
    }

    private async Task RunCommandsAsync()
    {
        try
        {
            await foreach (var command in _commands.Reader.ReadAllAsync(_lifetimeCts.Token))
                await command();
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _commands.Writer.TryComplete();
        _lifetimeCts.Cancel();
        try { await _commandLoop.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception) { }
        PauseGate.Dispose();
        _lifetimeCts.Dispose();
    }
}

internal sealed class RoomParticipant
{
    public required string ParticipantId { get; init; }
    public required string UserId { get; init; }
    public required string UserName { get; init; }
    public required string StorageKey { get; init; }
    public required string ConnectionId { get; set; }
    public required byte[] ReconnectTokenHash { get; set; }
    public DateTime ReconnectExpiresAt { get; set; }
    public int SlotIndex { get; set; }
    public PlayerRole Role { get; set; }
    public bool IsConnected { get; set; } = true;
    public int LatencyMs { get; set; } = -1;
    public DateTime JoinedAt { get; init; } = DateTime.UtcNow;
    public DateTime? DisconnectedAt { get; set; }
    public DateTime LastChatAt { get; set; }

    public bool VerifyReconnectToken(string token)
    {
        if (ReconnectExpiresAt <= DateTime.UtcNow || string.IsNullOrWhiteSpace(token)) return false;
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return CryptographicOperations.FixedTimeEquals(actual, ReconnectTokenHash);
    }

    public static (string Token, byte[] Hash) CreateReconnectToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (token, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}

internal sealed record PasswordCredential(byte[] Salt, byte[] Hash, int Iterations);
internal sealed record RawRoomFrame(long FrameNumber, byte[] Pixels, byte[]? AudioData, int PlayerCount);

internal sealed class AsyncManualResetEvent : IDisposable
{
    private volatile TaskCompletionSource<bool> _source = CreateSource();

    public AsyncManualResetEvent(bool initialState)
    {
        if (initialState) _source.TrySetResult(true);
    }

    public Task WaitAsync(CancellationToken cancellationToken)
        => _source.Task.WaitAsync(cancellationToken);

    public void Set() => _source.TrySetResult(true);

    public void Reset()
    {
        while (true)
        {
            var source = _source;
            if (!source.Task.IsCompleted) return;
            var replacement = CreateSource();
            if (ReferenceEquals(Interlocked.CompareExchange(ref _source, replacement, source), source))
                return;
        }
    }

    private static TaskCompletionSource<bool> CreateSource()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => _source.TrySetCanceled();
}
