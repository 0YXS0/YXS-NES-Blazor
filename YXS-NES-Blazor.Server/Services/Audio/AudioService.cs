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
    private readonly ILogger<AudioService> _logger;
    private readonly WebSoundDataBuffer _soundBuffer;
    private readonly INESHostService _nesHost;

    /// <summary>声道音量值（0-200），默认 100</summary>
    private readonly int[] _volumes = new int[16];

    private int _masterVolume = 100;

    /// <inheritdoc />
    public int MasterVolume
    {
        get => _masterVolume;
        set => _masterVolume = Math.Clamp(value, 0, 100);
    }

    public AudioService(ILogger<AudioService> logger, INESHostService nesHost)
    {
        _logger = logger;
        _nesHost = nesHost;
        _soundBuffer = nesHost.SoundBuffer;
        Array.Fill(_volumes, 100);
    }

    /// <summary>
    /// 设置指定声道的静音状态。直接写入 APU 层（APU 为唯一权威源）。
    /// </summary>
    /// <param name="channel">声道索引（0-15）</param>
    /// <param name="muted">true 静音，false 取消静音</param>
    public void SetMute(int channel, bool muted)
    {
        if (channel < 0 || channel >= 16)
            return;

        _nesHost.SetChannelMute(channel, muted);
        _logger.LogDebug("声道 #{Channel} {Action}", channel, muted ? "静音" : "取消静音");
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

        var clamped = Math.Clamp(volume, 0, 200);
        _volumes[channel] = clamped;
        _logger.LogDebug("声道 #{Channel} 音量设为 {Volume}", channel, clamped);
    }

    /// <summary>
    /// 获取声道静音状态。直接从 APU 读取（APU 为唯一权威源）。
    /// </summary>
    public bool IsMuted(int channel)
    {
        return _nesHost.GetChannelMute(channel);
    }

    /// <summary>
    /// 获取声道音量。
    /// </summary>
    public int GetVolume(int channel)
    {
        return channel >= 0 && channel < 16 ? _volumes[channel] : 100;
    }

    /// <summary>
    /// 从音频缓冲区非阻塞采集最多 <paramref name="maxSamples"/> 个 PCM 采样。
    /// 由 <see cref="AudioLoopService"/> 后台线程以 ~42ms 间隔调用。
    /// </summary>
    /// <param name="maxSamples">最多采集的采样数</param>
    /// <returns>PCM 采样字节数组，无数据时返回 null</returns>
    public byte[]? CollectSamples(int maxSamples)
    {
        if (maxSamples <= 0)
            return null;

        var data = _soundBuffer.TryCollectSamples(maxSamples);
        return data.Length > 0 ? data : null;
    }

    /// <summary>
    /// 清空音频缓冲区（在 Reset/LoadState 时调用）。
    /// </summary>
    public void ResetBuffer()
    {
        _soundBuffer.ResetBuffer();
        _logger.LogDebug("音频缓冲区已通过 AudioService 重置");
    }
}
