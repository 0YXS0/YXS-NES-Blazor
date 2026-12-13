using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.User;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.SaveState;
using YXS_NES_Blazor.Server.Utilities;
using YXS_NES_Blazor.Server.Logging.Audit;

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
    private readonly ISaveStateService _saveStateService;
    private readonly IConfigurationService _configService;
    private readonly IAuditLogger _audit;
    private readonly string _anonymousSessionId = Guid.NewGuid().ToString("N");

    /// <summary>当前设备标识（来自 nes_device Cookie）</summary>
    private string _currentDeviceId = "";

    /// <summary>CurrentUserId 缓存，减少磁盘 I/O</summary>
    private string? _cachedUserId;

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
            if (_cachedUserId != null)
                return _cachedUserId;

            if (CurrentUserName == DefaultUserName)
            {
                var source = string.IsNullOrWhiteSpace(_currentDeviceId) ? _anonymousSessionId : _currentDeviceId;
                _cachedUserId = $"default-{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source)))[..24]}";
                return _cachedUserId;
            }

            var user = LoadUser(CurrentUserName);
            _cachedUserId = user?.Id ?? throw new InvalidOperationException("当前用户不存在");
            return _cachedUserId;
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

    public UserService(ILogger<UserService> logger, IWebHostEnvironment env, CookieSigner cookieSigner,
        ISaveStateService saveStateService, IConfigurationService configService,
        IAuditLogger? audit = null)
    {
        _logger = logger;
        _cookieSigner = cookieSigner;
        _saveStateService = saveStateService;
        _configService = configService;
        _audit = audit ?? NullAuditLogger.Instance;
        _usersDir = Path.Combine(env.ContentRootPath, "data", "users");
        EnsureDefaultUser();
    }

    private void Audit(AuditEvent auditEvent)
    {
        try { _audit.Write(auditEvent); }
        catch { /* 审计失败不影响业务 */ }
    }

    private void AuditLoginFailed(UserInfo user, string reason, string fromUser)
        => Audit(new AuditEvent
        {
            EventType = "user.login_failed",
            Category = AuditCategory.User,
            Outcome = AuditOutcome.Failure,
            Reason = reason,
            ActorUserId = user.Id,
            ActorUserName = user.Name,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"from\":\"{fromUser}\"}}"
        });

    // === 初始化 ===

    /// <summary>
    /// 从 Cookie（由 ASP.NET Core Data Protection 保护）加载当前用户。
    /// Cookie 签名不匹配或用户不存在 → 回退 Default。
    /// </summary>
    public void InitializeFromCookie(string? cookieValue, string? deviceId = null)
    {
        _currentDeviceId = deviceId ?? "";
        _cachedUserId = null;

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

        var fromUser = CurrentUserName;

        // 有 PIN 则验证
        if (user.PinHash != null)
        {
            if (string.IsNullOrEmpty(pin))
            {
                AuditLoginFailed(user, "需要 PIN", fromUser);
                return Task.FromResult(UserResult.InvalidPin);
            }

            var (success, error) = UserPinHasher.VerifyWithLockout(pin, user);
            SaveUser(user); // 保存锁定状态变更

            if (!success)
            {
                AuditLoginFailed(user, error ?? "PIN 错误", fromUser);
                return Task.FromResult(error?.Contains("锁定") == true
                    ? UserResult.PinLocked
                    : UserResult.InvalidPin);
            }
        }

        // 切换成功
        CurrentUserName = userName;
        _cachedUserId = null;
        RegisterDeviceToUser(user);
        TouchUser(userName);
        IsLoaded = true;

        _logger.LogInformation("已切换到用户：{UserName}", userName);
        Audit(new AuditEvent
        {
            EventType = "user.login_succeeded",
            Category = AuditCategory.User,
            ActorUserId = user.Id,
            ActorUserName = user.Name,
            ActorRole = user.Role,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"from\":\"{fromUser}\",\"hasPin\":{(user.PinHash != null ? "true" : "false")}}}"
        });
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

        // PIN 最小长度
        if (!string.IsNullOrEmpty(pin) && pin.Length < 4)
            return Task.FromResult(UserResult.InvalidPin);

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

        // 写入后检查，用于捕获并发写入冲突（TOCTOU 防护）
        if (!File.Exists(profilePath) || LoadUserFromFile(profilePath) == null)
        {
            _logger.LogWarning("用户文件写入后验证失败，可能存在并发冲突：{UserName}", userName);
            return Task.FromResult(UserResult.NameTaken);
        }

        EnsureUserDirectory(userName);

        _logger.LogInformation("已创建用户：{UserName}（PIN={HasPin}）", userName, user.PinHash != null);
        Audit(new AuditEvent
        {
            EventType = "user.created",
            Category = AuditCategory.User,
            ActorUserName = CurrentUserName,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"hasPin\":{(user.PinHash != null ? "true" : "false")}}}"
        });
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

        // PIN 最小长度（允许空串 = 移除 PIN）
        if (!string.IsNullOrEmpty(newPin) && newPin.Length < 4)
            return Task.FromResult(UserResult.InvalidPin);

        // 更新 PIN
        user.PinHash = string.IsNullOrEmpty(newPin) ? null : UserPinHasher.Hash(newPin, CurrentUserName);
        user.FailedAttempts = 0;
        user.LockedUntil = null;
        SaveUser(user);

        _logger.LogInformation("用户 {UserName} PIN 已更新（HasPin={HasPin}）",
            CurrentUserName, user.PinHash != null);
        Audit(new AuditEvent
        {
            EventType = "user.pin_changed",
            Category = AuditCategory.User,
            ActorUserId = user.Id,
            ActorUserName = user.Name,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"hasPin\":{(user.PinHash != null ? "true" : "false")}}}"
        });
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
            // 清理存档
            _saveStateService.DeleteUserStates(CurrentUserName);
            _saveStateService.DeleteUserSram(CurrentUserName);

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
        Audit(new AuditEvent
        {
            EventType = "user.deleted",
            Category = AuditCategory.User,
            ActorUserName = CurrentUserName,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = "{\"self\":true}"
        });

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

    // === 角色管理 ===

    /// <summary>
    /// 检查指定用户是否为管理员。未指定 userName 时检查当前用户。
    /// </summary>
    public bool IsAdmin(string? userName = null)
    {
        var name = userName ?? CurrentUserName;
        var user = LoadUser(name);
        return user?.Role == "Admin";
    }

    /// <summary>
    /// 设置用户角色（Admin/User）。
    /// 校验：不降级自己、不降级最后一个 Administrator。
    /// </summary>
    public Task<UserResult> SetUserRole(string userName, string role)
    {
        if (!IsAdmin())
            return Task.FromResult(UserResult.NotAdmin);

        if (string.IsNullOrEmpty(userName))
            return Task.FromResult(UserResult.NotFound);

        var user = LoadUser(userName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        var newRole = role == "Admin" ? "Admin" : "User";

        // 不能降级自己
        if (userName == CurrentUserName && newRole != "Admin")
            return Task.FromResult(UserResult.CannotModifySelf);

        // 不能降级最后一个 Admin
        if (newRole != "Admin" && CountAdmins() <= 1 && IsAdmin(userName))
            return Task.FromResult(UserResult.LastAdmin);

        var oldRole = user.Role;
        user.Role = newRole;
        SaveUser(user);

        _logger.LogInformation("[审计] 用户角色变更：{UserName} {OldRole} → {NewRole}（操作者：{Operator}）",
            userName, oldRole, newRole, CurrentUserName);
        Audit(new AuditEvent
        {
            EventType = "user.role_changed",
            Category = AuditCategory.User,
            ActorUserName = CurrentUserName,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"oldRole\":\"{oldRole}\",\"newRole\":\"{newRole}\"}}"
        });

        return Task.FromResult(UserResult.Success);
    }

    /// <summary>
    /// 设置用户角色（Admin/User），不检查调用者身份。
    /// 供系统引导启动时使用，跳过 IsAdmin 和"不降级自己"检查。
    /// </summary>
    internal Task<UserResult> InternalSetUserRole(string userName, string role)
    {
        if (string.IsNullOrEmpty(userName))
            return Task.FromResult(UserResult.NotFound);

        var user = LoadUser(userName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        var newRole = role == "Admin" ? "Admin" : "User";

        // 不能降级最后一个 Admin
        if (newRole != "Admin" && CountAdmins() <= 1 && IsAdmin(userName))
            return Task.FromResult(UserResult.LastAdmin);

        var oldRole = user.Role;
        user.Role = newRole;
        SaveUser(user);

        _logger.LogInformation("[审计] 用户角色变更：{UserName} {OldRole} → {NewRole}（操作者：系统引导）",
            userName, oldRole, newRole);
        Audit(new AuditEvent
        {
            EventType = "user.role_changed",
            Category = AuditCategory.User,
            ActorUserName = "系统",
            ActorRole = "System",
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = $"{{\"oldRole\":\"{oldRole}\",\"newRole\":\"{newRole}\",\"bootstrap\":true}}"
        });

        return Task.FromResult(UserResult.Success);
    }

    /// <summary>
    /// 管理员删除用户。不要求 PIN 验证。
    /// 清理用户的即时存档、SRAM 存档、配置文件和用户目录。
    /// 校验：不删除 Default、不删除最后一个 Administrator。
    /// </summary>
    public Task<UserResult> AdminDeleteUser(string userName)
    {
        if (userName == DefaultUserName)
            return Task.FromResult(UserResult.IsDefault);

        var user = LoadUser(userName);
        if (user == null)
            return Task.FromResult(UserResult.NotFound);

        // 不能删除自己
        if (userName == CurrentUserName)
            return Task.FromResult(UserResult.CannotDeleteSelf);

        // 不能删除最后一个 Admin
        if (IsAdmin(userName) && CountAdmins() <= 1)
            return Task.FromResult(UserResult.LastAdmin);

        try
        {
            // 清理存档
            _saveStateService.DeleteUserStates(userName);
            _saveStateService.DeleteUserSram(userName);

            // 删除用户 JSON 文件
            var profilePath = GetUserFilePath(userName);
            if (File.Exists(profilePath))
                File.Delete(profilePath);

            // 删除用户目录
            var userDir = GetUserDir(userName);
            if (Directory.Exists(userDir))
                Directory.Delete(userDir, recursive: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "管理员删除用户时出错：{UserName}", userName);
        }

        _logger.LogInformation("[审计] 管理员删除用户：{UserName}（操作者：{Operator}）",
            userName, CurrentUserName);
        Audit(new AuditEvent
        {
            EventType = "user.deleted",
            Category = AuditCategory.User,
            ActorUserName = CurrentUserName,
            TargetType = "user",
            TargetId = user.Id,
            TargetName = user.Name,
            Detail = "{\"admin\":true}"
        });

        return Task.FromResult(UserResult.Success);
    }

    /// <summary>
    /// 获取全局用户列表，不做设备过滤，返回所有用户。
    /// </summary>
    public List<UserInfo> GetAllUsersGlobal()
    {
        var profiles = new List<UserInfo>();

        if (!Directory.Exists(_usersDir))
            return profiles;

        foreach (var file in Directory.GetFiles(_usersDir, "*.json"))
        {
            try
            {
                var user = LoadUserFromFile(file);
                if (user != null)
                    profiles.Add(user);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "加载用户文件失败：{File}", file);
            }
        }

        return profiles;
    }

    /// <summary>统计当前 Admin 用户数量</summary>
    private int CountAdmins()
    {
        if (!Directory.Exists(_usersDir))
            return 0;

        var count = 0;
        foreach (var file in Directory.GetFiles(_usersDir, "*.json"))
        {
            try
            {
                var user = LoadUserFromFile(file);
                if (user?.Role == "Admin")
                    count++;
            }
            catch
            {
                // 单个文件读取失败不影响计数
            }
        }

        _logger.LogDebug("当前管理员数量：{Count}", count);
        return count;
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
