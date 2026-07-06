using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Services.Configuration;

public interface IConfigurationService
{
    EmulatorConfig GetConfig();
    void SaveConfig();
    void LoadConfig();

    /// <summary>切换用户时调用——原地更新配置为指定用户的设置</summary>
    void LoadProfileConfig(string userName);

    void ResetToDefaults();
    void UpdateConfig(Action<EmulatorConfig> apply);
}
