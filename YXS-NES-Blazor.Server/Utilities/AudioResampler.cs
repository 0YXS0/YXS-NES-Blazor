namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 音频采样率转换器。使用线性插值将 PCM 音频从一个采样率转换到另一个。
/// 典型用例：将 APU 输出的 48000Hz 降采样到 44100Hz 以适应浏览器 AudioContext。
/// </summary>
public static class AudioResampler
{
    /// <summary>
    /// 线性插值重采样。将 8-bit PCM 数据从 <paramref name="sourceRate"/> 转换到 <paramref name="targetRate"/>。
    /// </summary>
    /// <param name="samples">源 PCM 采样（8-bit，无符号，0=中点）</param>
    /// <param name="sourceRate">源采样率（Hz）</param>
    /// <param name="targetRate">目标采样率（Hz）</param>
    /// <returns>重采样后的 PCM 数据</returns>
    public static byte[] Resample(byte[] samples, int sourceRate, int targetRate)
    {
        if (samples.Length == 0 || sourceRate <= 0 || targetRate <= 0)
            return [];

        if (sourceRate == targetRate)
            return [..samples];

        double ratio = (double)sourceRate / targetRate;
        int outputLength = (int)(samples.Length / ratio);
        var output = new byte[outputLength];

        for (int i = 0; i < outputLength; i++)
        {
            double srcIndex = i * ratio;
            int idx = (int)srcIndex;
            double frac = srcIndex - idx;

            if (idx + 1 < samples.Length)
            {
                // 线性插值
                output[i] = (byte)(samples[idx] * (1.0 - frac) + samples[idx + 1] * frac);
            }
            else if (idx < samples.Length)
            {
                output[i] = samples[idx];
            }
        }

        return output;
    }

    /// <summary>
    /// 最近邻重采样（无插值，最快但质量最低）。
    /// </summary>
    public static byte[] ResampleNearest(byte[] samples, int sourceRate, int targetRate)
    {
        if (samples.Length == 0 || sourceRate <= 0 || targetRate <= 0)
            return [];

        if (sourceRate == targetRate)
            return [..samples];

        double ratio = (double)sourceRate / targetRate;
        int outputLength = (int)(samples.Length / ratio);
        var output = new byte[outputLength];

        for (int i = 0; i < outputLength; i++)
        {
            int srcIndex = (int)(i * ratio);
            if (srcIndex < samples.Length)
                output[i] = samples[srcIndex];
        }

        return output;
    }

    /// <summary>
    /// 将 48000Hz 8-bit PCM 降采样到 44100Hz（最常见的转换场景）。
    /// </summary>
    public static byte[] From48000To44100(byte[] samples)
        => Resample(samples, 48000, 44100);
}
