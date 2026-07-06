using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using YXS_NES_Blazor.Server.Models.Profile;
using YXS_NES_Blazor.Server.Security;
using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Server.Services.Profile;

/// <summary>
/// 当前 Circuit 的用户管理服务（Scoped）。
/// 数据存储于服务端 data/users/，跨设备自动同步。
/// "Default" 用户始终存在、不可删除、不可设置 PIN。
/// </summary>
public class UserService
{
    private readonly ILogger<UserService> _logger;
    private readonly string _usersDir;

    /// <summary>允许的用户名字符（字母、数字、中文、下划线、连字符）</summary>
    private static readonly Regex _validNameRegex = new(@"^[\w一-鿿-]+$", RegexOptions.Compiled);

    private const int MaxNameLength = 32;
    private const string DefaultUserName = "Default";

    // === 状态 ===

    /// <summary>当前用户名</summary>
    public string CurrentUserName { get; private set; } = DefaultUserName;

    /// <summary>当前用户是否有 PIN</summary>
    public bool HasPin
    {
        get
        {
            var profile = LoadProfile(CurrentUserName);
            return profile != null && profile.PinHash != null;
        }
    }

    /// <summary>是否已初始化</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>用户切换时触发。订阅者重新加载配置/存档/收藏</summary>
    public event Action<string>? OnProfileChanged;

    public UserService(ILogger<UserService> logger, IWebHostEnvironment env)
    {
        _logger = logger;
        _usersDir = Path.Combine(env.ContentRootPath, "data", "users");
        EnsureDefaultUser();
    }

    // === 初始化 ===

    /// <summary>
    /// 从 Cookie（带 HMAC 签名验证）加载当前用户。
    /// Cookie 签名不匹配或用户不存在 → 回退 Default。
    /// </summary>
    public void InitializeFromCookie(string? cookieValue)
    {
        if (!string.IsNullOrEmpty(cookieValue))
        {
            if (CookieSigner.Verify(cookieValue, out var userName) &&
                ProfileExists(userName))
            {
                CurrentUserName = userName;
                TouchProfile(userName);
                IsLoaded = true;
                _logger.LogDebug("从 Cookie 加载用户：{UserName}", userName);
                OnProfileChanged?.Invoke(CurrentUserName);
                return;
            }

            _logger.LogInformation("Cookie 签名验证失败（服务重启或格式变更），回退 Default");
        }

        // Cookie 不存在或无效 → 使用 Default
        CurrentUserName = DefaultUserName;
        IsLoaded = true;
        _logger.LogDebug("使用默认用户：{UserName}", CurrentUserName);
    }

    // === 用户管理 ===

    /// <summary>获取服务端所有用户列表</summary>
    public List<UserInfo> GetAllProfiles()
    {
        var profiles = new List<UserInfo>();

        if (!Directory.Exists(_usersDir))
            return profiles;

        foreach (var file in Directory.GetFiles(_usersDir, "*.json"))
        {
            // 跳过子目录中的文件（如 config.json、rom_favorites.json）
            var fileName = Path.GetFileName(file);
            if (fileName.Contains('/') || fileName.Contains('\\')) continue;

            try
            {
                var profile = LoadProfileFromFile(file);
                if (profile != null)
                    profiles.Add(profile);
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

        if (!ProfileExists(userName))
            return Task.FromResult(UserResult.NotFound);

        var profile = LoadProfile(userName);
        if (profile == null)
            return Task.FromResult(UserResult.NotFound);

        // 有 PIN 则验证
        if (profile.PinHash != null)
        {
            if (string.IsNullOrEmpty(pin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, error) = UserPinHasher.VerifyWithLockout(pin, profile);
            SaveProfile(profile); // 保存锁定状态变更

            if (!success)
                return Task.FromResult(error?.Contains("锁定") == true
                    ? UserResult.PinLocked
                    : UserResult.InvalidPin);
        }

        // 切换成功
        CurrentUserName = userName;
        TouchProfile(userName);
        IsLoaded = true;

        _logger.LogInformation("已切换到用户：{UserName}", userName);
        OnProfileChanged?.Invoke(CurrentUserName);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>获取当前用户的签名 Cookie 值（供前端 JS 写入浏览器）</summary>
    public string GetSignedCookieValue()
    {
        // 返回原始值（冒号不编码），由 JS 端 encodeURIComponent 统一编码
        return $"{CurrentUserName}:{CookieSigner.Sign(CurrentUserName)}";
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
        var profilePath = GetProfilePath(userName);
        if (File.Exists(profilePath) || userName.Equals(DefaultUserName, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(UserResult.NameTaken);

        // Default 不可设置 PIN
        if (userName == DefaultUserName && !string.IsNullOrEmpty(pin))
            return Task.FromResult(UserResult.IsDefault);

        var profile = new UserInfo
        {
            Name = userName,
            PinHash = string.IsNullOrEmpty(pin) ? null : UserPinHasher.Hash(pin, userName),
            CreatedAt = DateTime.UtcNow,
            LastAccessedAt = DateTime.UtcNow
        };

        SaveProfile(profile);
        EnsureUserDirectory(userName);

        _logger.LogInformation("已创建用户：{UserName}（PIN={HasPin}）", userName, profile.PinHash != null);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>修改当前用户的 PIN（需旧 PIN 验证）。Default 不可修改 PIN。</summary>
    public Task<UserResult> ChangePin(string currentPin, string newPin)
    {
        if (CurrentUserName == DefaultUserName)
            return Task.FromResult(UserResult.IsDefault);

        var profile = LoadProfile(CurrentUserName);
        if (profile == null)
            return Task.FromResult(UserResult.NotFound);

        // 如果已有 PIN，需旧 PIN 验证
        if (profile.PinHash != null)
        {
            if (string.IsNullOrEmpty(currentPin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, _) = UserPinHasher.VerifyWithLockout(currentPin, profile);
            SaveProfile(profile);
            if (!success)
                return Task.FromResult(UserResult.InvalidPin);
        }

        // 更新 PIN
        profile.PinHash = string.IsNullOrEmpty(newPin) ? null : UserPinHasher.Hash(newPin, CurrentUserName);
        profile.FailedAttempts = 0;
        profile.LockedUntil = null;
        SaveProfile(profile);

        _logger.LogInformation("用户 {UserName} PIN 已更新（HasPin={HasPin}）",
            CurrentUserName, profile.PinHash != null);
        return Task.FromResult(UserResult.Success);
    }

    /// <summary>删除用户（需 PIN 验证，Default 不可删除）</summary>
    public Task<UserResult> Delete(string pin)
    {
        if (CurrentUserName == DefaultUserName)
            return Task.FromResult(UserResult.IsDefault);

        var profile = LoadProfile(CurrentUserName);
        if (profile == null)
            return Task.FromResult(UserResult.NotFound);

        // PIN 验证
        if (profile.PinHash != null)
        {
            if (string.IsNullOrEmpty(pin))
                return Task.FromResult(UserResult.InvalidPin);

            var (success, _) = UserPinHasher.VerifyWithLockout(pin, profile);
            SaveProfile(profile);
            if (!success)
                return Task.FromResult(UserResult.InvalidPin);
        }

        // 删除用户文件和目录
        try
        {
            var profilePath = GetProfilePath(CurrentUserName);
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
        OnProfileChanged?.Invoke(CurrentUserName);
        return Task.FromResult(UserResult.Success);
    }

    // === 私有辅助 ===

    /// <summary>确保 "Default" 用户始终存在</summary>
    private void EnsureDefaultUser()
    {
        if (!Directory.Exists(_usersDir))
            Directory.CreateDirectory(_usersDir);

        var defaultPath = GetProfilePath(DefaultUserName);
        if (!File.Exists(defaultPath))
        {
            var defaultProfile = new UserInfo
            {
                Name = DefaultUserName,
                PinHash = null,
                CreatedAt = DateTime.UtcNow,
                LastAccessedAt = DateTime.UtcNow
            };
            SaveProfile(defaultProfile);
            _logger.LogInformation("已创建 Default 用户");
        }
    }

    private string GetProfilePath(string userName) =>
        Path.Combine(_usersDir, $"{userName}.json");

    /// <summary>获取用户私有数据目录路径</summary>
    private string GetUserDir(string userName) =>
        Path.Combine(_usersDir, userName);

    private bool ProfileExists(string userName)
    {
        return File.Exists(GetProfilePath(userName));
    }

    private UserInfo? LoadProfile(string userName)
    {
        var path = GetProfilePath(userName);
        return File.Exists(path) ? LoadProfileFromFile(path) : null;
    }

    private static UserInfo? LoadProfileFromFile(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<UserInfo>(json);
    }

    private void SaveProfile(UserInfo profile)
    {
        var path = GetProfilePath(profile.Name);
        var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
        AtomicFileWriter.WriteAllText(path, json);
    }

    /// <summary>更新最后访问时间</summary>
    private void TouchProfile(string userName)
    {
        var profile = LoadProfile(userName);
        if (profile != null)
        {
            profile.LastAccessedAt = DateTime.UtcNow;
            SaveProfile(profile);
        }
    }

    /// <summary>确保用户私有数据目录存在</summary>
    private void EnsureUserDirectory(string userName)
    {
        var dir = GetUserDir(userName);
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }
}
