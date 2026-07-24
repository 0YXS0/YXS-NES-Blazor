using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.User;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.User;

/// <summary>
/// 当前 Circuit 的用户管理服务（Scoped）。
/// 数据存储于服务端 data/users/，跨设备自动同步。
/// "Default" 用户始终存在、不可删除、不可设置 PIN。
/// </summary>
public class UserService
{
    private readonly ILogger<UserService> _logger;
    private readonly string _usersDir;
    private readonly CookieSigner _cookieSigner;
    private readonly string _anonymousSessionId = Guid.NewGuid().ToString("N");

    /// <summary>当前设备标识（来自 nes_device Cookie）</summary>
    private string _currentDeviceId = "";

    /// <summary>允许的用户名字符（字母、数字、中文、下划线、连字符）</summary>
    private static readonly Regex _validNameRegex = new(@"^[\w一-鿿-]+$", RegexOptions.Compiled);

    private const int MaxNameLength = 32;
    public static readonly string DefaultUserName = "Default";

    // === 状态 ===

    /// <summary>当前用户名</summary>
    public string CurrentUserName { get; private set; } = DefaultUserName;

    /// <summary>联机身份使用的稳定 ID。Default 用户按设备/会话隔离，避免所有访客共享同一主体。</summary>
    public string CurrentUserId
    {
        get
        {
            if (CurrentUserName == DefaultUserName)
            {
                var source = string.IsNullOrWhiteSpace(_currentDeviceId) ? _anonymousSessionId : _currentDeviceId;
                return $"default-{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source)))[..24]}";
            }

            var user = LoadUser(CurrentUserName);
            return user?.Id ?? throw new InvalidOperationException("当前用户不存在");
        }
    }

    /// <summary>当前用户是否有 PIN</summary>
    public bool HasPin
    {
        get
        {
            var user = LoadUser(CurrentUserName);
            return user != null && user.PinHash != null;
        }
    }

    /// <summary>是否已初始化</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>用户切换时触发。订阅者重新加载配置/存档/收藏</summary>
    public event Action<string>? OnUserChanged;

    public UserService(ILogger<UserService> logger, IWebHostEnvironment env, CookieSigner cookieSigner)
    {
        _logger = logger;
        _cookieSigner = cookieSigner;
        _usersDir = Path.Combine(env.ContentRootPath, "data", "users");
        EnsureDefaultUser();
    }

    // === 初始化 ===

    /// <summary>
    /// 从 Cookie（由 ASP.NET Core Data Protection 保护）加载当前用户。
    /// Cookie 签名不匹配或用户不存在 → 回退 Default。
    /// </summary>
    public void InitializeFromCookie(string? cookieValue, string? deviceId = null)
    {
        _currentDeviceId = deviceId ?? "";

        if (!string.IsNullOrEmpty(cookieValue))
        {
            if (_cookieSigner.Verify(cookieValue, out var userName) &&
                UserExists(userName))
            {
                CurrentUserName = userName;
                TouchUser(userName);
                IsLoaded = true;
                _logger.LogDebug("从 Cookie 加载用户：{UserName}", userName);
                OnUserChanged?.Invoke(CurrentUserName);
                return;
            }

            _logger.LogInformation("Cookie 签名验证失败（服务重启或格式变更），回退 Default");
        }

        // Cookie 不存在或无效 → 使用 Default
        var previousUser = CurrentUserName;
        CurrentUserName = DefaultUserName;
        IsLoaded = true;
        _logger.LogDebug("使用默认用户：{UserName}", CurrentUserName);

        // 回退到 Default 时，若先前用户非 Default 则通知订阅者（确保 UI 同步）
        if (previousUser != DefaultUserName)
        {
            OnUserChanged?.Invoke(CurrentUserName);
        }
    }

    // === 用户管理 ===

    /// <summary>
    /// 获取当前设备可见的用户列表。
    /// Default 始终可见；其他用户仅显示在此设备上登录过的。
    /// </summary>
    public List<UserInfo> GetAllUsers()
    {
        var profiles = new List<UserInfo>();

        if (!Directory.Exists(_usersDir))
            return profiles;

        foreach (var file in Directory.GetFiles(_usersDir, "*.json"))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Contains('/') || fileName.Contains('\\')) continue;

            try
            {
                var user = LoadUserFromFile(file);
                if (user == null) continue;

                // Default 始终可见；其他用户按设备过滤
                if (user.Name == DefaultUserName ||
                    (user.DeviceIds.Count > 0 && user.DeviceIds.Contains(_currentDeviceId)))
                {
                    profiles.Add(user);
                }
                else if (string.IsNullOrEmpty(_currentDeviceId))
                {
                    // 无设备 ID（旧版或 Cookie 未就绪）：显示旧用户（无 DeviceIds 记录的）以兼容
                    if (user.DeviceIds.Count == 0)
                        profiles.Add(user);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "加载用户文件失败：{File}", file);
            }
        }

        return profiles;
    }

    /// <summary>
    /// 切换到指定用户。如有 PIN 则验证（含重试锁定制）。
    /// </summary>
    public Task<UserResult> SwitchTo(string userName, string? pin = null)
    {
        if (string.IsNullOrEmpty(userName))
            return Task.FromResult(UserResult.InvalidName);

        if (!UserExists(userName))
            return Task.FromResult(UserResult.NotFound);

        var user = LoadUser(userName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        // 有 PIN 则验证
        if (user.PinHash != null)
        {
            if (string.IsNullOrEmpty(pin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, error) = UserPinHasher.VerifyWithLockout(pin, user);
            SaveUser(user); // 保存锁定状态变更

            if (!success)
                return Task.FromResult(error?.Contains("锁定") == true
                    ? UserResult.PinLocked
                    : UserResult.InvalidPin);
        }

        // 切换成功
        CurrentUserName = userName;
        RegisterDeviceToUser(user);
        TouchUser(userName);
        IsLoaded = true;

        _logger.LogInformation("已切换到用户：{UserName}", userName);
        OnUserChanged?.Invoke(CurrentUserName);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>获取当前用户的签名 Cookie 值（供前端 JS 写入浏览器）</summary>
    public string GetSignedCookieValue()
    {
        // 返回原始值（冒号不编码），由 JS 端 encodeURIComponent 统一编码
        return $"{CurrentUserName}:{_cookieSigner.Sign(CurrentUserName)}";
    }

    /// <summary>创建新用户。Default 不可设置 PIN。</summary>
    public Task<UserResult> Create(string userName, string? pin = null)
    {
        // 验证名称
        if (string.IsNullOrEmpty(userName))
            return Task.FromResult(UserResult.InvalidName);

        if (userName.Length > MaxNameLength)
            return Task.FromResult(UserResult.InvalidName);

        if (!_validNameRegex.IsMatch(userName))
            return Task.FromResult(UserResult.InvalidName);

        // 名称冲突
        var profilePath = GetUserFilePath(userName);
        if (File.Exists(profilePath) || userName.Equals(DefaultUserName, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(UserResult.NameTaken);

        // Default 不可设置 PIN
        if (userName == DefaultUserName && !string.IsNullOrEmpty(pin))
            return Task.FromResult(UserResult.IsDefault);

        var user = new UserInfo
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = userName,
            PinHash = string.IsNullOrEmpty(pin) ? null : UserPinHasher.Hash(pin, userName),
            CreatedAt = DateTime.UtcNow,
            LastAccessedAt = DateTime.UtcNow
        };

        RegisterDeviceToUser(user);
        SaveUser(user);
        EnsureUserDirectory(userName);

        _logger.LogInformation("已创建用户：{UserName}（PIN={HasPin}）", userName, user.PinHash != null);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>修改当前用户的 PIN（需旧 PIN 验证）。Default 不可修改 PIN。</summary>
    public Task<UserResult> ChangePin(string currentPin, string newPin)
    {
        if (CurrentUserName == DefaultUserName)
            return Task.FromResult(UserResult.IsDefault);

        var user = LoadUser(CurrentUserName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        // 如果已有 PIN，需旧 PIN 验证
        if (user.PinHash != null)
        {
            if (string.IsNullOrEmpty(currentPin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, _) = UserPinHasher.VerifyWithLockout(currentPin, user);
            SaveUser(user);
            if (!success)
                return Task.FromResult(UserResult.InvalidPin);
        }

        // 更新 PIN
        user.PinHash = string.IsNullOrEmpty(newPin) ? null : UserPinHasher.Hash(newPin, CurrentUserName);
        user.FailedAttempts = 0;
        user.LockedUntil = null;
        SaveUser(user);

        _logger.LogInformation("用户 {UserName} PIN 已更新（HasPin={HasPin}）",
            CurrentUserName, user.PinHash != null);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>删除用户（需 PIN 验证，Default 不可删除）</summary>
    public Task<UserResult> Delete(string pin)
    {
        if (CurrentUserName == DefaultUserName)
            return Task.FromResult(UserResult.IsDefault);

        var user = LoadUser(CurrentUserName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        // PIN 验证
        if (user.PinHash != null)
        {
            if (string.IsNullOrEmpty(pin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, _) = UserPinHasher.VerifyWithLockout(pin, user);
            SaveUser(user);
            if (!success)
                return Task.FromResult(UserResult.InvalidPin);
        }

        // 删除用户文件和目录
        try
        {
            var profilePath = GetUserFilePath(CurrentUserName);
            if (File.Exists(profilePath))
                File.Delete(profilePath);

            var userDir = GetUserDir(CurrentUserName);
            if (Directory.Exists(userDir))
                Directory.Delete(userDir, recursive: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "删除用户文件失败：{UserName}", CurrentUserName);
        }

        _logger.LogInformation("已删除用户：{UserName}", CurrentUserName);

        // 回退到 Default
        CurrentUserName = DefaultUserName;
        OnUserChanged?.Invoke(CurrentUserName);
        return Task.FromResult(UserResult.Success);
    }

    // === 私有辅助 ===

    /// <summary>确保 "Default" 用户始终存在</summary>
    private void EnsureDefaultUser()
    {
        if (!Directory.Exists(_usersDir))
            Directory.CreateDirectory(_usersDir);

        var defaultPath = GetUserFilePath(DefaultUserName);
        if (!File.Exists(defaultPath))
        {
            var defaultUser = new UserInfo
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = DefaultUserName,
                PinHash = null,
                CreatedAt = DateTime.UtcNow,
                LastAccessedAt = DateTime.UtcNow
            };
            SaveUser(defaultUser);
            _logger.LogInformation("已创建 Default 用户");
        }
    }

    private string GetUserFilePath(string userName) =>
        Path.Combine(_usersDir, $"{userName}.json");

    /// <summary>获取用户私有数据目录路径</summary>
    private string GetUserDir(string userName) =>
        SafeStoragePath.CombineUnderRoot(_usersDir, userName);

    private bool UserExists(string userName)
    {
        return File.Exists(GetUserFilePath(userName));
    }

    /// <summary>查询全局用户是否存在（不受设备过滤限制）</summary>
    public bool GlobalUserExists(string userName)
    {
        return UserExists(userName);
    }

    /// <summary>获取全局用户信息（不受设备过滤限制）</summary>
    public UserInfo? GetGlobalUser(string userName)
    {
        return LoadUser(userName);
    }

    private UserInfo? LoadUser(string userName)
    {
        var path = GetUserFilePath(userName);
        return File.Exists(path) ? LoadUserFromFile(path) : null;
    }

    private UserInfo? LoadUserFromFile(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            var user = JsonSerializer.Deserialize<UserInfo>(json);
            if (user is not null && string.IsNullOrWhiteSpace(user.Id))
            {
                user.Id = Guid.NewGuid().ToString("N");
                SaveUser(user);
            }
            return user;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning(ex, "用户文件读取失败：Path={Path}", path);
            return null;
        }
    }

    private void SaveUser(UserInfo user)
    {
        var path = GetUserFilePath(user.Name);
        var json = JsonSerializer.Serialize(user, new JsonSerializerOptions { WriteIndented = true });
        AtomicFileWriter.WriteAllText(path, json);
    }

    /// <summary>更新最后访问时间</summary>
    private void TouchUser(string userName)
    {
        var user = LoadUser(userName);
        if (user != null)
        {
            user.LastAccessedAt = DateTime.UtcNow;
            SaveUser(user);
        }
    }

    /// <summary>确保用户私有数据目录存在</summary>
    private void EnsureUserDirectory(string userName)
    {
        var dir = GetUserDir(userName);
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }

    /// <summary>
    /// 将当前设备 ID 关联到用户。Default 用户不记录设备信息。
    /// </summary>
    private void RegisterDeviceToUser(UserInfo user)
    {
        if (user.Name == DefaultUserName || string.IsNullOrEmpty(_currentDeviceId))
            return;

        if (!user.DeviceIds.Contains(_currentDeviceId))
        {
            user.DeviceIds.Add(_currentDeviceId);
            SaveUser(user);
        }
    }
}
