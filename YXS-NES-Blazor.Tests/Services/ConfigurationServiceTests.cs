using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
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
}
