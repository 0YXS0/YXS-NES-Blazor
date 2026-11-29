using System.Text;
using System.Text.Json;
using MessagePack;
using Microsoft.AspNetCore.SignalR;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Services.Room;

namespace YXS_NES_Blazor.Tests.Room;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.1 / §12.1：公开房间 DTO 广播契约。
/// JSON 与 MessagePack 双通道验证：序列化样本不得包含密码、Salt、票据、
/// 重连令牌、ConnectionId 或绝对路径；默认值、枚举和 null 稳定往返。
/// MessagePack 使用与 AddNesSignalR().AddMessagePackProtocol() 相同的默认协议选项。
/// </summary>
public sealed class PublicRoomContractTests
{
    /// <summary>项目实际使用的 MessagePack Hub 协议序列化选项（AddMessagePackProtocol 默认值）。</summary>
    private static readonly MessagePackSerializerOptions MsgPackOptions =
        new MessagePackHubProtocolOptions().SerializerOptions;

    private static readonly DateTime FixedUtc = new(2026, 7, 16, 12, 0, 0, DateTimeKind.Utc);

    // 敏感标记：任何一个出现在广播序列化样本中即为泄露
    private const string SecretPassword = "P@ssw0rd-secret-marker";
    private const string SecretConnectionId = "conn-secret-marker-9f8e7d";
    private const string SecretUserId = "userid-secret-marker-1a2b3c";

    // === 结构契约：属性面不允许出现敏感字段 ===

    [Fact]
    public void PublicDtos_DoNotExposeSecretsOrTransportConnectionIds()
    {
        var forbiddenFragments = new[]
            { "Password", "Salt", "Ticket", "Token", "ConnectionId", "Secret", "Pin", "Hash" };

        foreach (var type in new[] { typeof(RoomInfo), typeof(PlayerSlot) })
        {
            var offending = type.GetProperties()
                .Where(p => forbiddenFragments.Any(f =>
                    p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{type.Name}.{p.Name}")
                .ToArray();
            Assert.Empty(offending);
        }
    }

    // === 序列化样本：广播快照中不得出现任何秘密字节 ===

    private static async Task<(RoomInfo Snapshot, string ReconnectToken, byte[] Salt, byte[] TokenHash)>
        CreateSnapshotWithSecretsInRoomAsync()
    {
        var room = new GameRoom("abcdef123456", "契约测试房", 4, 2, "host-p1", "房主", "房主");

        // 房间持有秘密：密码凭据（Salt+Hash）、参与者 ConnectionId、重连令牌摘要
        var salt = Encoding.UTF8.GetBytes(SecretPassword + "-salt-0123456789");
        var passwordHash = Encoding.UTF8.GetBytes(SecretPassword + "-hash-9876543210");
        room.Password = new PasswordCredential(salt, passwordHash, 100_000);

        var (token, tokenHash) = RoomParticipant.CreateReconnectToken();
        room.Participants["host-p1"] = new RoomParticipant
        {
            ParticipantId = "host-p1",
            UserId = SecretUserId,
            UserName = "房主",
            StorageKey = "房主",
            ConnectionId = SecretConnectionId,
            ReconnectTokenHash = tokenHash,
            ReconnectExpiresAt = FixedUtc.AddMinutes(5),
            Role = PlayerRole.Host
        };
        room.RefreshCounts();

        var snapshot = room.CreateSnapshot();
        await room.DisposeAsync();
        return (snapshot, token, salt, tokenHash);
    }

    [Fact]
    public async Task Snapshot_JsonPayload_ContainsNoSecretsOrAbsolutePaths()
    {
        var (snapshot, token, _, tokenHash) = await CreateSnapshotWithSecretsInRoomAsync();

        var json = JsonSerializer.Serialize(snapshot);

        Assert.DoesNotContain(SecretPassword, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SecretConnectionId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SecretUserId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(tokenHash), json, StringComparison.Ordinal);

        // 不允许出现 Windows / POSIX 绝对路径痕迹
        Assert.DoesNotMatch(@"[A-Za-z]:\\", json);
        Assert.DoesNotContain("/home/", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetTempPath(), json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Snapshot_MessagePackPayload_ContainsNoSecretBytes()
    {
        var (snapshot, token, salt, tokenHash) = await CreateSnapshotWithSecretsInRoomAsync();

        var payload = MessagePackSerializer.Serialize(snapshot, MsgPackOptions);

        AssertBytesAbsent(payload, Encoding.UTF8.GetBytes(SecretPassword));
        AssertBytesAbsent(payload, Encoding.UTF8.GetBytes(SecretConnectionId));
        AssertBytesAbsent(payload, Encoding.UTF8.GetBytes(SecretUserId));
        AssertBytesAbsent(payload, Encoding.UTF8.GetBytes(token));
        AssertBytesAbsent(payload, salt);
        AssertBytesAbsent(payload, tokenHash);
    }

    private static void AssertBytesAbsent(byte[] haystack, byte[] needle)
    {
        Assert.True(haystack.AsSpan().IndexOf(needle) < 0, "序列化字节中出现敏感数据片段");
    }

    // === 往返稳定性：默认值、枚举、null ===

    private static RoomInfo CreatePopulatedRoomInfo() => new()
    {
        RoomId = "abcdef123456",
        RoomName = "契约测试房",
        MaxPlayers = 4,
        CurrentPlayers = 2,
        CurrentSpectators = 1,
        IsPrivate = true,
        GameName = "Super Game",
        RomId = "rom-42",
        HostParticipantId = "host-p1",
        HostUserName = "host-user",
        State = RoomState.Playing,
        CreatedAt = FixedUtc,
        Version = 7,
        Slots =
        [
            new PlayerSlot
            {
                SlotIndex = 0, ParticipantId = "host-p1", Nickname = "房主",
                IsConnected = true, LatencyMs = 23, Role = PlayerRole.Host
            },
            new PlayerSlot
            {
                SlotIndex = 1, ParticipantId = "guest-p2", Nickname = null,
                IsConnected = false, LatencyMs = -1, Role = PlayerRole.Spectator
            }
        ]
    };

    private static void AssertRoomInfoEqual(RoomInfo expected, RoomInfo actual)
    {
        Assert.Equal(expected.RoomId, actual.RoomId);
        Assert.Equal(expected.RoomName, actual.RoomName);
        Assert.Equal(expected.MaxPlayers, actual.MaxPlayers);
        Assert.Equal(expected.CurrentPlayers, actual.CurrentPlayers);
        Assert.Equal(expected.CurrentSpectators, actual.CurrentSpectators);
        Assert.Equal(expected.IsPrivate, actual.IsPrivate);
        Assert.Equal(expected.GameName, actual.GameName);
        Assert.Equal(expected.RomId, actual.RomId);
        Assert.Equal(expected.HostParticipantId, actual.HostParticipantId);
        Assert.Equal(expected.HostUserName, actual.HostUserName);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Slots.Count, actual.Slots.Count);
        for (var i = 0; i < expected.Slots.Count; i++)
        {
            Assert.Equal(expected.Slots[i].SlotIndex, actual.Slots[i].SlotIndex);
            Assert.Equal(expected.Slots[i].ParticipantId, actual.Slots[i].ParticipantId);
            Assert.Equal(expected.Slots[i].Nickname, actual.Slots[i].Nickname);
            Assert.Equal(expected.Slots[i].IsConnected, actual.Slots[i].IsConnected);
            Assert.Equal(expected.Slots[i].LatencyMs, actual.Slots[i].LatencyMs);
            Assert.Equal(expected.Slots[i].Role, actual.Slots[i].Role);
        }
    }

    [Fact]
    public void RoomInfo_JsonRoundTrip_PreservesDefaultsEnumsAndNulls()
    {
        // 默认值实例（GameName/RomId 为 null，State 为 Waiting）
        var defaults = new RoomInfo();
        var defaultsBack = JsonSerializer.Deserialize<RoomInfo>(JsonSerializer.Serialize(defaults))!;
        AssertRoomInfoEqual(defaults, defaultsBack);

        // 满字段实例
        var populated = CreatePopulatedRoomInfo();
        var json = JsonSerializer.Serialize(populated);
        AssertRoomInfoEqual(populated, JsonSerializer.Deserialize<RoomInfo>(json)!);

        // 枚举以字符串形式广播（JS 端 normalizeEnumValues 依赖 PascalCase 名称）
        Assert.Contains("\"Playing\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Host\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Spectator\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void RoomInfo_MessagePackRoundTrip_PreservesDefaultsEnumsAndNulls()
    {
        var defaults = new RoomInfo();
        var defaultsBack = MessagePackSerializer.Deserialize<RoomInfo>(
            MessagePackSerializer.Serialize(defaults, MsgPackOptions), MsgPackOptions);
        AssertRoomInfoEqual(defaults, defaultsBack);

        var populated = CreatePopulatedRoomInfo();
        var populatedBack = MessagePackSerializer.Deserialize<RoomInfo>(
            MessagePackSerializer.Serialize(populated, MsgPackOptions), MsgPackOptions);
        AssertRoomInfoEqual(populated, populatedBack);
    }

    // === JoinRoomResult：调用者私有令牌不得进入 RoomInfo 广播快照 ===

    [Fact]
    public async Task JoinRoomResult_ReconnectToken_NeverEntersRoomInfoBroadcast()
    {
        var (snapshot, token, _, _) = await CreateSnapshotWithSecretsInRoomAsync();
        var result = new JoinRoomResult
        {
            Room = snapshot,
            ParticipantId = "host-p1",
            ReconnectToken = token,
            ReconnectExpiresAt = FixedUtc.AddSeconds(30)
        };

        // RoomInfo 广播面（JSON + MessagePack）都不包含调用者私有令牌
        var roomJson = JsonSerializer.Serialize(result.Room);
        Assert.DoesNotContain(token, roomJson, StringComparison.Ordinal);
        AssertBytesAbsent(
            MessagePackSerializer.Serialize(result.Room, MsgPackOptions),
            Encoding.UTF8.GetBytes(token));

        // RoomInfo 的属性图（含嵌套 PlayerSlot）不存在能承载令牌的字段
        var graphProperties = typeof(RoomInfo).GetProperties()
            .Concat(typeof(PlayerSlot).GetProperties())
            .Select(p => p.Name);
        Assert.DoesNotContain(graphProperties,
            name => name.Contains("Token", StringComparison.OrdinalIgnoreCase));
    }
}
