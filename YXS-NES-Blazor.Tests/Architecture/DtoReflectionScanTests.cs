using System.Reflection;
using System.Text.Json.Serialization;
using YXS_NES_Blazor.Server.Models;
using YXS_NES_Blazor.Server.Models.Room;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Models.User;

namespace YXS_NES_Blazor.Tests.Architecture;

/// <summary>
/// 对应《测试与验收策略》v3.0 §6.1：公开广播 DTO 不包含秘密字段。
/// 保持与 <see cref="PublicRoomContractTests"/> 一致的口径：
/// 广播给所有客户端的公开 DTO 不泄漏密码摘要、票据、重连令牌、
/// ConnectionId 或绝对路径。
///
/// 输入模型（<c>*Request</c>）和服务端内部模型（<c>MultiplayerActor</c>、
/// <c>UserInfo</c>）不在扫描范围——它们按设计需要接收/持有凭据。
/// </summary>
public sealed class DtoReflectionScanTests
{
    /// <summary>
    /// 扫描需要安全检查的广播 DTO 列表。
    /// 规则：只有会进入房间广播 / 列表推送 / 快照的公开 DTO 才在扫描范围。
    /// </summary>
    private static readonly Type[] BroadcastDtoTypes =
    [
        typeof(RoomInfo),
        typeof(RoomListItem),
        typeof(PlayerSlot),
        typeof(RomFileInfo),
        typeof(RomHeaderInfo),
        typeof(RomUploadResult),
        typeof(SaveSlotInfo),
        typeof(PlayHistoryEntry),
    ];

    private static readonly string[] SensitiveNamePatterns =
    [
        "Password", "Token", "ConnectionId", "Pin",
        "Secret", "AbsolutePath",
    ];

    /// <summary>
    /// 允许的布尔标志名——虽然包含敏感子字符串，但只是前端指示器，不传输实际凭据。
    /// </summary>
    private static readonly HashSet<string> AllowedBooleanIndicators =
        ["HasPassword"];

    /// <summary>
    /// 所有广播 DTO 的公开属性不含敏感名称。
    /// "Hash" 和 "Salt" 不在模式列表中：<c>UserInfo.PinHash</c> 是服务端内部字段，
    /// <c>RomHeaderInfo</c> 可能包含 ROM CRC 哈希（非安全凭据）。
    /// "Password" 仅允许布尔标志（如 <c>HasPassword</c>），拒绝字符串 password 属性。
    /// </summary>
    [Fact]
    public void BroadcastDtoProperties_DoNotContainSensitiveNamePatterns()
    {
        var violations = new List<string>();

        foreach (var type in BroadcastDtoTypes)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                foreach (var pattern in SensitiveNamePatterns)
                {
                    if (!prop.Name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                        continue;

                    // 允许布尔指示器（如 HasPassword）
                    if (AllowedBooleanIndicators.Contains(prop.Name)
                        && prop.PropertyType == typeof(bool))
                        continue;

                    violations.Add($"{type.Name}.{prop.Name} 包含敏感名称模式 '{pattern}'");
                }
            }
        }

        Assert.Empty(violations);
    }

    /// <summary>
    /// 广播 DTO 中的 string 属性不以后缀 "Path" 结尾（防止暴露服务器文件路径）。
    /// 标记了 [JsonIgnore] 的属性跳过检查（仅服务端内部使用，不序列化到客户端）。
    /// </summary>
    [Fact]
    public void BroadcastDtoProperties_NoFilePathExposure()
    {
        var violations = new List<string>();

        foreach (var type in BroadcastDtoTypes)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                // 跳过标记了 [JsonIgnore] 的属性（仅服务端内部使用）
                if (prop.GetCustomAttribute<JsonIgnoreAttribute>() != null)
                    continue;

                if (prop.PropertyType == typeof(string)
                    && (prop.Name.EndsWith("Path") || prop.Name.EndsWith("path")))
                {
                    violations.Add($"{type.Name}.{prop.Name} 疑似暴露文件路径");
                }
            }
        }

        Assert.Empty(violations);
    }

    /// <summary>
    /// <see cref="RoomInfo"/> ——最重要的广播 DTO——不含任何常见的秘密字段名。
    /// </summary>
    [Fact]
    public void RoomInfo_Properties_AreClean()
    {
        var props = typeof(RoomInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet();

        Assert.DoesNotContain("Password", props);
        Assert.DoesNotContain("ReconnectToken", props);
        Assert.DoesNotContain("Token", props);
        Assert.DoesNotContain("ConnectionId", props);
        Assert.DoesNotContain("PinHash", props);
    }

    /// <summary>
    /// <see cref="RoomListItem"/> 的 <c>HasPassword</c> 是布尔标志，
    /// 不是实际的密码字符串（大厅列表需要显示"有密码"锁图标）。
    /// </summary>
    [Fact]
    public void RoomListItem_HasPassword_IsBooleanNotString()
    {
        var prop = typeof(RoomListItem).GetProperty("HasPassword");
        Assert.NotNull(prop);
        Assert.Equal(typeof(bool), prop.PropertyType);
    }

    /// <summary>
    /// <see cref="PlayerSlot"/> ——玩家槽位广播 DTO——不暴露 ConnectionId。
    /// </summary>
    [Fact]
    public void PlayerSlot_DoesNotExposeConnectionId()
    {
        var props = typeof(PlayerSlot).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet();

        Assert.DoesNotContain("ConnectionId", props);
    }
}
