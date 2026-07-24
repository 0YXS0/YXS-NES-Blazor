namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// PCM 16-bit 主音量缩放工具。
/// 对 little-endian 16-bit PCM 字节数组原地缩放，由 EmulatorPageBase 的音频管线调用。
/// </summary>
public static class AudioVolumeUtility
{
    /// <summary>
    /// 原地缩放 16-bit PCM 采样值。音量钳制在 [0, 100]。
    /// </summary>
    /// <param name="pcmData">16-bit little-endian PCM 字节数组。长度应为偶数。</param>
    /// <param name="volume">音量 0-100（静音-最大）。超出范围自动钳制。</param>
    public static void ScaleVolume(byte[] pcmData, int volume)
    {
        volume = Math.Clamp(volume, 0, 100);

        if (volume == 100) return;
        if (pcmData.Length < 2) return;

        for (int i = 0; i < pcmData.Length - 1; i += 2)
        {
            short sample = (short)(pcmData[i] | (pcmData[i + 1] << 8));
            sample = (short)(sample * volume / 100);
            pcmData[i] = (byte)(sample & 0xFF);
            pcmData[i + 1] = (byte)((sample >> 8) & 0xFF);
        }
    }
}
