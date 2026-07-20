using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.Configuration;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 内存 Fake <see cref="IConfigurationService"/>：由测试直接设置 <see cref="EmulatorConfig"/>，
/// 不触碰磁盘或真实配置。
/// </summary>
internal sealed class FakeConfigurationService : IConfigurationService
{
    private EmulatorConfig _config;

    public FakeConfigurationService(EmulatorConfig? config = null)
    {
        _config = config ?? new EmulatorConfig();
    }

    public EmulatorConfig GetConfig() => _config;

    public void SetConfig(EmulatorConfig config) => _config = config;

    public void SaveConfig() { }
    public void LoadConfig() { }
    public void LoadUserConfig(string userName) { }
    public void ResetToDefaults() { }
    public void UpdateConfig(Action<EmulatorConfig> apply)
    {
        apply(_config);
    }
}
