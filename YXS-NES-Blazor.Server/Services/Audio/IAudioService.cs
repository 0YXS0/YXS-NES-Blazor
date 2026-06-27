namespace YXS_NES_Blazor.Server.Services.Audio;

public interface IAudioService
{
    void SetMute(int channel, bool muted);
    void SetVolume(int channel, int volume);
    byte[]? CollectSamples(int count);
    void ResetBuffer();
}
