using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Services.Configuration;

/// <summary>
/// 模拟器配置管理服务。
/// 负责 emulator.json 的持久化读写，运行时通过 <see cref="GetConfig"/> 返回同一引用，
/// Core 层对配置字段的修改可立即生效。
/// </summary>
public class ConfigurationService : IConfigurationService
{
    private readonly ILogger<ConfigurationService> _logger;
    private EmulatorConfig _config = new();
    private readonly string _configFilePath;

    /// <summary>
    /// JSON 序列化选项：缩进输出 + 包含字段（CfgPath/CfgController 等使用 public field 而非 property）+
    /// Populate 模式（Core 配置类 property 使用 private set，要求填充已有实例而非创建新实例）。
    /// </summary>
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate
    };

    public ConfigurationService(ILogger<ConfigurationService> logger, IWebHostEnvironment env)
    {
        _logger = logger;
        _configFilePath = Path.Combine(env.ContentRootPath, "data", "config", "emulator.json");
    }

    /// <summary>
    /// 返回当前运行时配置的同一引用。Core 层通过 SupporterImpl.Config 获取此引用，
    /// 对配置字段的修改立即生效，无需重新加载。
    /// </summary>
    public EmulatorConfig GetConfig() => _config;

    /// <summary>
    /// 从 {ContentRoot}/data/config/emulator.json 反序列化配置。
    /// 若文件不存在则保存默认配置；若文件损坏则重置为默认并覆盖写入。
    /// </summary>
    public void LoadConfig()
    {
        EnsureConfigDirectory();

        if (File.Exists(_configFilePath))
        {
            try
            {
                var json = File.ReadAllText(_configFilePath);
                _config = JsonSerializer.Deserialize<EmulatorConfig>(json, s_jsonOptions) ?? new EmulatorConfig();

                // F4: 防御代码——Profiles/PortProfileAssignment 默认值填充
                EnsureDefaultWebKeyMap();

                _logger.LogInformation("配置已加载：{Path}（{Size} 字节）", _configFilePath, json.Length);
            }
            catch (Exception ex)
            {
                // 配置文件损坏，回退为默认配置并立即覆盖写入
                _logger.LogWarning(ex, "配置文件损坏，已重置为默认配置：{Path}", _configFilePath);
                _config = new EmulatorConfig();
                EnsureDefaultWebKeyMap();
                SaveConfig();
            }
        }
        else
        {
            // 首次启动，应用防御填充后写入默认配置
            _logger.LogInformation("首次启动，创建默认配置：{Path}", _configFilePath);
            EnsureDefaultWebKeyMap();
            SaveConfig();
        }
    }

    /// <summary>
    /// 将当前运行时配置序列化写入 emulator.json。
    /// </summary>
    public void SaveConfig()
    {
        EnsureConfigDirectory();

        try
        {
            var json = JsonSerializer.Serialize(_config, s_jsonOptions);
            File.WriteAllText(_configFilePath, json);
            _logger.LogDebug("配置已保存：{Path}", _configFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "配置保存失败：{Path}", _configFilePath);
        }
    }

    /// <summary>
    /// 重置运行时配置为全新默认值（不自动写入文件，调用 SaveConfig 后才持久化）。
    /// </summary>
    public void ResetToDefaults()
    {
        _config = new EmulatorConfig();
        EnsureDefaultWebKeyMap();
        SaveConfig();
        _logger.LogInformation("配置已重置为默认值");
    }

    /// <inheritdoc />
    public void LoadUserConfig(string userName)
    {
        var userConfigPath = Path.Combine(
            Path.GetDirectoryName(_configFilePath)!, "..", "users", userName, "config.json");

        if (File.Exists(userConfigPath))
        {
            try
            {
                var json = File.ReadAllText(userConfigPath);
                var newConfig = JsonSerializer.Deserialize<EmulatorConfig>(json, s_jsonOptions);
                if (newConfig != null)
                {
                    // ★ 原地更新字段值，保持 _config 引用不变（Core 层 Supporter.S.Config 持有此引用）
                    CopyConfigFields(newConfig, _config);
                    _logger.LogInformation("已加载用户配置：{User} → {Path}", userName, userConfigPath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "加载用户配置失败：{Path}", userConfigPath);
            }
        }
        else
        {
            // 用户首次配置：保存当前默认配置为用户的初始配置
            _logger.LogInformation("用户首次配置：{User}，使用全局默认", userName);
            SaveUserConfig(userName);
        }
    }

    /// <summary>保存当前配置到用户专属文件</summary>
    private void SaveUserConfig(string userName)
    {
        var userConfigPath = Path.Combine(
            Path.GetDirectoryName(_configFilePath)!, "..", "users", userName, "config.json");
        var dir = Path.GetDirectoryName(userConfigPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        try
        {
            var json = JsonSerializer.Serialize(_config, s_jsonOptions);
            File.WriteAllText(userConfigPath, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "保存用户配置失败：{Path}", userConfigPath);
        }
    }

    /// <summary>确保 webKeyMap.Profiles 和 PortProfileAssignment 有合理的默认值</summary>
    private void EnsureDefaultWebKeyMap()
    {
        if (_config.webKeyMap.Profiles == null || _config.webKeyMap.Profiles.Count == 0)
        {
            _config.webKeyMap.Profiles = new List<CfgKeyProfile>
            {
                new CfgKeyProfile
                {
                    Name = "默认",
                    KeyMap = new Dictionary<string, string>
                    {
                        ["UP"] = "KeyW", ["DOWN"] = "KeyS", ["LEFT"] = "KeyA", ["RIGHT"] = "KeyD",
                        ["A"] = "KeyK", ["B"] = "KeyJ", ["SELECT"] = "ShiftLeft", ["START"] = "Enter",
                    }
                }
            };
        }

        if (_config.webKeyMap.PortProfileAssignment == null || _config.webKeyMap.PortProfileAssignment.Length != 4)
        {
            _config.webKeyMap.PortProfileAssignment = new int[] { 0, 0, 0, 0 };
        }
    }

    /// <summary>将 src 的配置字段原地复制到 dst（不替换 dst 引用）</summary>
    private static void CopyConfigFields(EmulatorConfig src, EmulatorConfig dst)
    {
        // Emulator
        dst.emulator.bAutoFrameSkip = src.emulator.bAutoFrameSkip;
        dst.emulator.bFourPlayer = src.emulator.bFourPlayer;
        dst.emulator.bThrottle = src.emulator.bThrottle;
        dst.emulator.nThrottleFPS = src.emulator.nThrottleFPS;
        dst.emulator.bCrcCheck = src.emulator.bCrcCheck;
        dst.emulator.bDiskThrottle = src.emulator.bDiskThrottle;

        // Sound
        dst.sound.bEnable = src.sound.bEnable;
        dst.sound.nRate = src.sound.nRate;
        dst.sound.nBits = src.sound.nBits;
        dst.sound.nBufferSize = src.sound.nBufferSize;
        dst.sound.nFilterType = src.sound.nFilterType;
        Array.Copy(src.sound.nVolume, dst.sound.nVolume, Math.Min(src.sound.nVolume.Length, dst.sound.nVolume.Length));

        // Graphics
        dst.graphics.bAspect = src.graphics.bAspect;
        dst.graphics.bScanline = src.graphics.bScanline;
        dst.graphics.bDoubleSize = src.graphics.bDoubleSize;
        dst.graphics.nGraphicsFilter = src.graphics.nGraphicsFilter;
        dst.graphics.dwDisplayWidth = src.graphics.dwDisplayWidth;
        dst.graphics.dwDisplayHeight = src.graphics.dwDisplayHeight;

        // WebKeyMap — Profiles 深拷贝 + PortProfileAssignment
        var newProfiles = new List<CfgKeyProfile>(src.webKeyMap.Profiles.Count);
        foreach (var profile in src.webKeyMap.Profiles)
        {
            var copy = new CfgKeyProfile { Name = profile.Name };
            copy.KeyMap.Clear();
            foreach (var kv in profile.KeyMap)
                copy.KeyMap[kv.Key] = kv.Value;
            newProfiles.Add(copy);
        }
        dst.webKeyMap.Profiles = newProfiles;
        if (src.webKeyMap.PortProfileAssignment?.Length == 4)
            Array.Copy(src.webKeyMap.PortProfileAssignment, dst.webKeyMap.PortProfileAssignment, 4);
    }

    /// <summary>
    /// 批量更新配置并自动持久化。
    /// </summary>
    /// <param name="apply">对 <see cref="EmulatorConfig"/> 实例执行变更的委托</param>
    public void UpdateConfig(Action<EmulatorConfig> apply)
    {
        apply(_config);
        SaveConfig();
        _logger.LogDebug("配置已更新并持久化");
    }

    /// <summary>
    /// 确保 data/config/ 目录存在。
    /// </summary>
    private void EnsureConfigDirectory()
    {
        var dir = Path.GetDirectoryName(_configFilePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
