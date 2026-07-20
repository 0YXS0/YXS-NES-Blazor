using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.3：配置服务。
/// 测试配置加载/保存/重置、用户配置字段级复制、
/// 损坏文件恢复、GetConfig 引用同步。
/// 使用临时目录隔离磁盘副作用。
/// </summary>
public sealed class ConfigurationServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public ConfigurationServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-config-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private ConfigurationService CreateService()
    {
        var env = new FakeWebHostEnvironment(_tempRoot);
        var configDir = Path.Combine(_tempRoot, "data", "config");
        Directory.CreateDirectory(configDir);
        return new ConfigurationService(
            NullLogger<ConfigurationService>.Instance, env);
    }

    // === 首次启动 / 默认配置 ===

    [Fact]
    public void LoadConfig_WithoutExistingFile_CreatesDefault()
    {
        var svc = CreateService();
        svc.LoadConfig();

        var config = svc.GetConfig();
        Assert.NotNull(config);
        // 默认采样率 48000
        Assert.Equal(48000, config.sound.nRate);
    }

    [Fact]
    public void GetConfig_ReturnsSameReference()
    {
        var svc = CreateService();
        svc.LoadConfig();

        var a = svc.GetConfig();
        var b = svc.GetConfig();
        Assert.Same(a, b); // Core 层通过引用同步感知配置变更
    }

    // === 保存 / 加载 ===

    [Fact]
    public void SaveConfig_ThenLoadConfig_RestoresValues()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 修改配置
        svc.UpdateConfig(c => { c.sound.nRate = 22050; });
        svc.SaveConfig();

        // 新实例加载
        var svc2 = CreateService();
        svc2.LoadConfig();
        Assert.Equal(22050, svc2.GetConfig().sound.nRate);
    }

    [Fact]
    public void ResetToDefaults_RestoresDefaults_AndPersists()
    {
        var svc = CreateService();
        svc.LoadConfig();

        svc.UpdateConfig(c => { c.sound.nRate = 99999; });
        svc.ResetToDefaults();

        Assert.Equal(48000, svc.GetConfig().sound.nRate);
    }

    // === 损坏文件恢复 ===

    [Fact]
    public void LoadConfig_CorruptFile_ResetsToDefaults()
    {
        var configPath = Path.Combine(_tempRoot, "data", "config", "emulator.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath, "{ this is not valid json @#$% }");

        var svc = CreateService();
        svc.LoadConfig(); // 不应抛异常

        var config = svc.GetConfig();
        Assert.Equal(48000, config.sound.nRate); // 回退默认
    }

    // === LoadUserConfig 字段级复制 ===

    [Fact]
    public void LoadUserConfig_ExistingUser_CopiesFields()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 创建用户配置
        var userDir = Path.Combine(_tempRoot, "data", "users", "UserA");
        Directory.CreateDirectory(userDir);
        File.WriteAllText(Path.Combine(userDir, "config.json"),
            JsonSerializer.Serialize(new { sound = new { nRate = 11025 } }));

        svc.LoadUserConfig("UserA");

        // sound 字段被用户配置覆盖
        Assert.Equal(11025, svc.GetConfig().sound.nRate);
    }

    [Fact]
    public void LoadUserConfig_NonExistentUser_UsesGlobalDefault()
    {
        var svc = CreateService();
        svc.LoadConfig();

        svc.LoadUserConfig("NonExistentUser");

        // 仍为全局默认值
        Assert.Equal(48000, svc.GetConfig().sound.nRate);
    }

    [Fact]
    public void LoadUserConfig_MissingFile_NoEffect()
    {
        var svc = CreateService();
        svc.LoadConfig();
        svc.UpdateConfig(c => { c.sound.nRate = 32000; });

        // 用户目录存在但无 config 文件
        var userDir = Path.Combine(_tempRoot, "data", "users", "EmptyUser");
        Directory.CreateDirectory(userDir);

        svc.LoadUserConfig("EmptyUser");
        Assert.Equal(32000, svc.GetConfig().sound.nRate); // 不变
    }

    [Fact]
    public void LoadUserConfig_CorruptUserFile_ResetsToDefaults()
    {
        var svc = CreateService();
        svc.LoadConfig();

        var userDir = Path.Combine(_tempRoot, "data", "users", "BadUser");
        Directory.CreateDirectory(userDir);
        File.WriteAllText(Path.Combine(userDir, "config.json"), "not json");

        svc.LoadUserConfig("BadUser");

        // 损坏文件不应破坏配置，回退到默认值
        var config = svc.GetConfig();
        Assert.NotNull(config);
        Assert.Equal(48000, config.sound.nRate);
    }

    [Fact]
    public void UpdateConfig_Persists_AcrossInstances()
    {
        var svc1 = CreateService();
        svc1.LoadConfig();
        svc1.UpdateConfig(c => { c.sound.nRate = 33333; });
        svc1.SaveConfig();

        var svc2 = CreateService();
        svc2.LoadConfig();
        Assert.Equal(33333, svc2.GetConfig().sound.nRate);
    }

    // === Profiles / PortProfileAssignment 防御逻辑与深拷贝 ===

    [Fact]
    public void LoadConfig_DefaultProfiles_ContainsOneItem()
    {
        var svc = CreateService();
        svc.LoadConfig();

        var config = svc.GetConfig();
        Assert.NotNull(config.webKeyMap.Profiles);
        Assert.Single(config.webKeyMap.Profiles);
        Assert.Equal("默认", config.webKeyMap.Profiles[0].Name);
        Assert.True(config.webKeyMap.Profiles[0].KeyMap.ContainsKey("UP"));
    }

    [Fact]
    public void LoadConfig_DefaultPortProfileAssignment_HasLength4()
    {
        var svc = CreateService();
        svc.LoadConfig();

        var assignment = svc.GetConfig().webKeyMap.PortProfileAssignment;
        Assert.NotNull(assignment);
        Assert.Equal(4, assignment.Length);
        Assert.All(assignment, idx => Assert.Equal(0, idx));
    }

    [Fact]
    public void LoadConfig_CorruptJsonWithNullProfiles_FillsDefault()
    {
        var configPath = Path.Combine(_tempRoot, "data", "config", "emulator.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        // 写入 Profiles=null 的配置模拟损坏
        File.WriteAllText(configPath,
            """{"sound":{"nRate":44100},"webKeyMap":{"Profiles":null,"PortProfileAssignment":[0,0,0,0]}}""");

        var svc = CreateService();
        svc.LoadConfig();

        var config = svc.GetConfig();
        // 防御填充：Profiles 应包含默认方案
        Assert.NotNull(config.webKeyMap.Profiles);
        Assert.Single(config.webKeyMap.Profiles);
        Assert.Equal("默认", config.webKeyMap.Profiles[0].Name);
        // 非 webKeyMap 字段应保留（JSON 中的 sound 值）
        Assert.Equal(44100, config.sound.nRate);
    }

    [Fact]
    public void LoadUserConfig_DeepCopiesProfiles()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 确保 Profiles 至少有 1 项，然后修改
        if (svc.GetConfig().webKeyMap.Profiles.Count == 0)
            svc.GetConfig().webKeyMap.Profiles.Add(new CfgKeyProfile { Name = "Default" });
        svc.GetConfig().webKeyMap.Profiles[0].Name = "MyProfile";

        // 首次加载（用户不存在→SaveUserConfig 将当前 _config 写入文件）
        svc.LoadUserConfig("DeepCpyProfile");

        // 修改内存
        svc.GetConfig().webKeyMap.Profiles[0].Name = "Mutated";

        // 重新加载用户配置 → CopyConfigFields 从文件恢复 → "MyProfile"
        svc.LoadUserConfig("DeepCpyProfile");
        Assert.Equal("MyProfile", svc.GetConfig().webKeyMap.Profiles[0].Name);
    }

    [Fact]
    public void LoadUserConfig_DeepCopiesPortProfileAssignment()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 修改运行时配置中的端口分配
        svc.GetConfig().webKeyMap.PortProfileAssignment[0] = 1;
        svc.GetConfig().webKeyMap.PortProfileAssignment[2] = 2;

        // 首次加载 → 创建用户配置文件
        svc.LoadUserConfig("DeepCpyPort");

        Assert.Equal(1, svc.GetConfig().webKeyMap.PortProfileAssignment[0]);
        Assert.Equal(2, svc.GetConfig().webKeyMap.PortProfileAssignment[2]);

        // 修改内存中的副本
        svc.GetConfig().webKeyMap.PortProfileAssignment[0] = 99;

        // 重新加载应恢复
        svc.LoadUserConfig("DeepCpyPort");
        Assert.Equal(1, svc.GetConfig().webKeyMap.PortProfileAssignment[0]);
        Assert.Equal(2, svc.GetConfig().webKeyMap.PortProfileAssignment[2]);
    }

    [Fact]
    public void CopyConfigFields_ProfilesAndAssignment_ReferenceIndependent()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 设置自定义值
        svc.GetConfig().webKeyMap.Profiles[0].Name = "RefProfile";
        svc.GetConfig().webKeyMap.PortProfileAssignment[0] = 1;
        svc.GetConfig().webKeyMap.PortProfileAssignment[2] = 2;

        // 首次加载 → 创建用户配置文件
        svc.LoadUserConfig("RefIndep");

        Assert.Equal("RefProfile", svc.GetConfig().webKeyMap.Profiles[0].Name);
        Assert.Equal(1, svc.GetConfig().webKeyMap.PortProfileAssignment[0]);

        // 修改内存中副本
        svc.GetConfig().webKeyMap.Profiles[0].Name = "Changed";
        svc.GetConfig().webKeyMap.PortProfileAssignment[0] = 99;

        // 重新加载应恢复独立副本
        svc.LoadUserConfig("RefIndep");

        Assert.Equal("RefProfile", svc.GetConfig().webKeyMap.Profiles[0].Name);
        Assert.Equal(1, svc.GetConfig().webKeyMap.PortProfileAssignment[0]);
        Assert.Equal(2, svc.GetConfig().webKeyMap.PortProfileAssignment[2]);
    }

    [Fact]
    public void ResetToDefaults_HasDefaultProfile()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 模拟用户修改后重置
        svc.GetConfig().webKeyMap.Profiles.Clear();
        svc.ResetToDefaults();

        var profiles = svc.GetConfig().webKeyMap.Profiles;
        Assert.NotNull(profiles);
        Assert.NotEmpty(profiles);
        Assert.Equal("默认", profiles[0].Name);
        Assert.Equal("KeyW", profiles[0].KeyMap["UP"]);
    }

    [Fact]
    public void CopyConfigFields_NullPortProfileAssignment_DoesNotThrow()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 模拟 LoadUserConfig 从旧文件中读到一个无 PortProfileAssignment 的配置
        var src = new EmulatorConfig();
        src.webKeyMap.PortProfileAssignment = null!;
        src.webKeyMap.Profiles.Add(new CfgKeyProfile { Name = "test" });

        // 不应抛出
        var exception = Record.Exception(() =>
        {
            var dst = svc.GetConfig();
            // 通过反射调用 private static CopyConfigFields
            var method = typeof(ConfigurationService).GetMethod("CopyConfigFields",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            method.Invoke(null, [src, dst]);
        });
        Assert.Null(exception);
        Assert.NotEmpty(svc.GetConfig().webKeyMap.Profiles);
    }

    [Fact]
    public void CorruptConfig_Recovery_HasDefaultProfile()
    {
        var svc = CreateService();
        var configPath = Path.Combine(_tempRoot, "data", "config", "emulator.json");
        File.WriteAllText(configPath, "{corrupt json!!!");

        // 不应崩溃
        svc.LoadConfig();

        var profiles = svc.GetConfig().webKeyMap.Profiles;
        Assert.NotNull(profiles);
        Assert.NotEmpty(profiles);
        Assert.Equal("默认", profiles[0].Name);
    }

    [Fact]
    public void LoadUserConfig_NullProfiles_DefensiveDefault()
    {
        var svc = CreateService();
        svc.LoadConfig();

        // 写入一个 Profiles 为空的用户配置
        var userConfigPath = Path.Combine(_tempRoot, "data", "users", "NullProfileUser", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(userConfigPath)!);
        File.WriteAllText(userConfigPath, "{\"webKeyMap\":{\"Profiles\":null,\"PortProfileAssignment\":[0,0,0,0]}}");

        // 加载用户配置（不应崩溃）
        svc.LoadUserConfig("NullProfileUser");

        var profiles = svc.GetConfig().webKeyMap.Profiles;
        Assert.NotNull(profiles);
        Assert.NotEmpty(profiles);
        Assert.Equal("默认", profiles[0].Name);
    }
}
