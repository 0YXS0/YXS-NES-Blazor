using System.Threading.Channels;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Audio;

/// <summary>
/// 音频管理服务。
/// 管理 NES 音频采样采集、声道静音/音量控制、音频缓冲区重置。
/// 供 <see cref="AudioLoopService"/> 获取待推送的 PCM 音频块。
/// </summary>
public class AudioService : IAudioService
{
    private readonly WebSoundDataBuffer _soundBuffer;
    private readonly INESHostService _nesHost;

    /// <summary>声道静音标志（索引 0-15，对应 NES 5 声道 + 扩展声道）</summary>
    private readonly bool[] _muted = new bool[16];

    /// <summary>声道音量值（0-200），默认 100</summary>
    private readonly int[] _volumes = new int[16];

    public AudioService(WebSoundDataBuffer soundBuffer, INESHostService nesHost)
    {
        _soundBuffer = soundBuffer;
        _nesHost = nesHost;
        Array.Fill(_volumes, 100);
    }

    /// <summary>
    /// 设置指定声道的静音状态。
    /// 静音时保存当前音量，取消静音时恢复。
    /// </summary>
    /// <param name="channel">声道索引（0-15）</param>
    /// <param name="muted">true 静音，false 取消静音</param>
    public void SetMute(int channel, bool muted)
    {
        if (channel < 0 || channel >= 16)
            return;

        if (muted == _muted[channel])
            return;

        _muted[channel] = muted;
    }

    /// <summary>
    /// 设置指定声道的音量。
    /// </summary>
    /// <param name="channel">声道索引（0-15）</param>
    /// <param name="volume">音量值（0-200）</param>
    public void SetVolume(int channel, int volume)
    {
        if (channel < 0 || channel >= 16)
            return;

        _volumes[channel] = Math.Clamp(volume, 0, 200);
    }

    /// <summary>
    /// 获取声道静音状态。
    /// </summary>
    public bool IsMuted(int channel)
    {
        return channel >= 0 && channel < 16 && _muted[channel];
    }

    /// <summary>
    /// 获取声道音量。
    /// </summary>
    public int GetVolume(int channel)
    {
        return channel >= 0 && channel < 16 ? _volumes[channel] : 100;
    }

    /// <summary>
    /// 从音频缓冲区采集指定数量的 PCM 采样。
    /// 同步阻塞读取，由 AudioLoopService 后台线程调用。
    /// </summary>
    /// <param name="count">期望采集的采样数</param>
    /// <returns>PCM 采样字节数组，无数据时返回 null</returns>
    public byte[]? CollectSamples(int count)
    {
        if (count <= 0 || _soundBuffer.AvailableSamples == 0)
            return null;

        var readCount = Math.Min(count, _soundBuffer.AvailableSamples);
        return _soundBuffer.ReadSamplesAsync(readCount).Result;
    }

    /// <summary>
    /// 清空音频缓冲区（在 Reset/LoadState 时调用）。
    /// </summary>
    public void ResetBuffer()
    {
        _soundBuffer.ResetBuffer();
    }
}
