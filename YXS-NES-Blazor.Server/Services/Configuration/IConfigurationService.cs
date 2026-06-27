using VirtualNes.Core;

namespace YXS_NES_Blazor.Server.Services.Configuration;

public interface IConfigurationService
{
    EmulatorConfig GetConfig();
    void SaveConfig();
    void LoadConfig();
    void ResetToDefaults();
    void UpdateConfig(Action<EmulatorConfig> apply);
}
