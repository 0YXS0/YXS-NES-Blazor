namespace YXS_NES_Blazor.Server.Services.Audio;

public interface IAudioService
{
    /// <summary>
    /// 客户端主音量（0-100）。浏览器的持久化值在 localStorage，本属性仅作同一电路内
    /// 页面重建后的会话镜像，避免导航返回时滑块回弹到 100。
    /// </summary>
    int MasterVolume { get; set; }

    void SetMute(int channel, bool muted);
    void SetVolume(int channel, int volume);
    byte[]? CollectSamples(int count);
    void ResetBuffer();
}
