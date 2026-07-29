namespace YXS_NES_Blazor.Server.Models.User;

/// <summary>
/// 用户元信息。存储名称、PIN 哈希、时间戳及锁定状态。
/// 序列化为 JSON 文件存储于 data/users/{Name}.json。
/// </summary>
public class UserInfo
{
    /// <summary>服务器生成的稳定用户 ID，不用于界面展示或直接拼接路径。</summary>
    public string Id { get; set; } = "";

    /// <summary>用户名称（唯一标识，大小写敏感）</summary>
    public string Name { get; set; } = "";

    /// <summary>PIN 哈希："PBKDF2:120000:{salt_base64}:{hash_base64}"（新格式）或旧 SHA256 十六进制格式。null 表示无 PIN 保护</summary>
    public string? PinHash { get; set; }

    /// <summary>创建时间（UTC）</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>最后访问时间（UTC）</summary>
    public DateTime LastAccessedAt { get; set; }

    /// <summary>连续 PIN 验证失败次数（成功登录后归零）</summary>
    public int FailedAttempts { get; set; }

    /// <summary>PIN 锁定到期时间（UTC）。null 表示未锁定</summary>
    public DateTime? LockedUntil { get; set; }

    /// <summary>在此设备上登录过的设备 ID 列表。Default 用户不记录设备信息</summary>
    public List<string> DeviceIds { get; set; } = new();

    /// <summary>用户角色：Admin 或 User（默认 User）</summary>
    public string Role { get; set; } = "User";
}
