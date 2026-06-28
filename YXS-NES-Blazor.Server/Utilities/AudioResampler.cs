namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 音频采样率转换器。
/// 使用线性插值在任意采样率之间转换 8-bit 单声道 PCM 数据。
/// 供 <c>AudioService</c> 将 NES APU 原生 48000Hz 输出转换为浏览器常用采样率（如 44100Hz）。
/// </summary>
/// <remarks>
/// <para>NES APU 输出规格：</para>
/// <list type="bullet">
///   <item>采样率：48000 Hz（<c>CfgSound.nRate</c> 可配置）</item>
///   <item>位深：8 bit（<c>CfgSound.nBits</c>）</item>
///   <item>声道：1（单声道）</item>
/// </list>
/// <para>目标采样率：浏览器 Web Audio API 常用 44100 Hz 或 48000 Hz。</para>
/// <para>质量选项：<see cref="ResampleQuality.Linear"/> 在实时性能和音质之间取得最佳平衡，
/// <see cref="ResampleQuality.Nearest"/> 适合低延迟场景。</para>
/// </remarks>
public static class AudioResampler
{
    /// <summary>NES 默认输出采样率</summary>
    public const int NesDefaultRate = 48000;

    /// <summary>Web Audio API 常用采样率</summary>
    public const int WebDefaultRate = 44100;

    /// <summary>线性插值最大比率（超过此值使用多步插值以避免锯齿）</summary>
    private const float MaxSingleStepRatio = 4.0f;

    // === 公共方法 ===

    /// <summary>
    /// 使用线性插值转换采样率。
    /// </summary>
    /// <param name="samples">输入 PCM 采样数据（8-bit 无符号）</param>
    /// <param name="fromRate">源采样率（Hz）</param>
    /// <param name="toRate">目标采样率（Hz）</param>
    /// <returns>重采样后的 PCM 数据</returns>
    public static byte[] Resample(byte[] samples, int fromRate, int toRate)
    {
        return Resample(samples, fromRate, toRate, ResampleQuality.Linear);
    }

    /// <summary>
    /// 使用指定的质量等级转换采样率。
    /// </summary>
    /// <param name="samples">输入 PCM 采样数据（8-bit 无符号）</param>
    /// <param name="fromRate">源采样率（Hz）</param>
    /// <param name="toRate">目标采样率（Hz）</param>
    /// <param name="quality">插值质量等级</param>
    /// <returns>重采样后的 PCM 数据</returns>
    /// <exception cref="ArgumentException">输入为空或采样率 ≤ 0</exception>
    public static byte[] Resample(
        byte[] samples, int fromRate, int toRate, ResampleQuality quality)
    {
        ValidateInput(samples, fromRate, toRate);

        // 同采样率无需转换
        if (fromRate == toRate)
        {
            var copy = new byte[samples.Length];
            Array.Copy(samples, copy, samples.Length);
            return copy;
        }

        return quality switch
        {
            ResampleQuality.Linear => ResampleLinear(samples, fromRate, toRate),
            ResampleQuality.Nearest => ResampleNearest(samples, fromRate, toRate),
            _ => ResampleLinear(samples, fromRate, toRate),
        };
    }

    /// <summary>
    /// 将已重采样的浮点数据转换回 8-bit PCM。
    /// </summary>
    /// <param name="samples">浮点采样值（范围约 0–255）</param>
    /// <returns>8-bit PCM 字节数组（钳制到 0–255 范围）</returns>
    public static byte[] ConvertToPcm(float[] samples)
    {
        var result = new byte[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            // 钳制并四舍五入
            float clamped = Math.Clamp(samples[i], 0f, 255f);
            result[i] = (byte)(clamped + 0.5f);
        }
        return result;
    }

    /// <summary>
    /// 计算重采样后的输出采样数。
    /// </summary>
    /// <param name="inputLength">输入采样数</param>
    /// <param name="fromRate">源采样率（Hz）</param>
    /// <param name="toRate">目标采样率（Hz）</param>
    /// <returns>输出采样数</returns>
    public static int GetOutputLength(int inputLength, int fromRate, int toRate)
    {
        if (inputLength <= 0 || fromRate <= 0 || toRate <= 0)
            return 0;

        // 最后一个输入采样的输出位置 + 1
        return (int)((long)(inputLength - 1) * toRate / fromRate) + 1;
    }

    // === 私有实现 ===

    private static void ValidateInput(byte[] samples, int fromRate, int toRate)
    {
        if (samples == null)
            throw new ArgumentNullException(nameof(samples));
        if (samples.Length == 0)
            throw new ArgumentException("采样数据不能为空。", nameof(samples));
        if (fromRate <= 0)
            throw new ArgumentException("源采样率必须大于 0。", nameof(fromRate));
        if (toRate <= 0)
            throw new ArgumentException("目标采样率必须大于 0。", nameof(toRate));
    }

    /// <summary>
    /// 最近邻插值（零阶保持）。速度最快，但可能引入高频失真。
    /// </summary>
    private static byte[] ResampleNearest(byte[] samples, int fromRate, int toRate)
    {
        int outputLen = GetOutputLength(samples.Length, fromRate, toRate);
        var output = new byte[outputLen];

        float ratio = (float)fromRate / toRate;

        for (int i = 0; i < outputLen; i++)
        {
            int srcIndex = (int)(i * ratio + 0.5f);
            if (srcIndex >= samples.Length)
                srcIndex = samples.Length - 1;
            output[i] = samples[srcIndex];
        }

        return output;
    }

    /// <summary>
    /// 线性插值。在实时性能和音质间取得平衡。
    /// 计算公式：output[i] = src[floor] * (1-frac) + src[ceil] * frac
    /// </summary>
    private static byte[] ResampleLinear(byte[] samples, int fromRate, int toRate)
    {
        int outputLen = GetOutputLength(samples.Length, fromRate, toRate);
        var output = new byte[outputLen];

        float ratio = (float)fromRate / toRate;

        for (int i = 0; i < outputLen; i++)
        {
            float srcPos = i * ratio;
            int srcFloor = (int)srcPos;
            float frac = srcPos - srcFloor;

            if (srcFloor + 1 >= samples.Length)
            {
                // 超出范围，取最后一个采样
                output[i] = samples[samples.Length - 1];
            }
            else
            {
                // 线性插值：s0 * (1-frac) + s1 * frac
                float s0 = samples[srcFloor];
                float s1 = samples[srcFloor + 1];
                float interpolated = s0 + (s1 - s0) * frac;

                // 钳制并四舍五入
                output[i] = (byte)Math.Clamp(interpolated + 0.5f, 0f, 255f);
            }
        }

        return output;
    }

    // === 扩展方法（用于脉冲编码调制缓冲区） ===

    /// <summary>
    /// 将 PCM 8-bit 采样转换为标准化浮点数组（-1.0 到 1.0），
    /// 适用于 Web Audio API <c>AudioBuffer.getChannelData()</c>。
    /// </summary>
    /// <param name="pcm">8-bit 无符号 PCM 数据</param>
    /// <returns>标准化浮点采样值（-1.0 到 1.0）</returns>
    public static float[] PcmToFloat(byte[] pcm)
    {
        var result = new float[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
        {
            // 8-bit 无符号 → 有符号浮点：0→-1.0, 128→0.0, 255→+1.0
            result[i] = (pcm[i] - 128f) / 128f;
        }
        return result;
    }

    /// <summary>
    /// 将 16-bit 有符号 PCM 采样转换为 8-bit 无符号格式。
    /// </summary>
    /// <param name="samples16">16-bit 有符号 PCM 数据</param>
    /// <returns>8-bit 无符号 PCM 数据</returns>
    public static byte[] Convert16To8Bit(short[] samples16)
    {
        var result = new byte[samples16.Length];
        for (int i = 0; i < samples16.Length; i++)
        {
            // 16-bit 有符号 (-32768..32767) → 8-bit 无符号 (0..255)
            int shifted = (samples16[i] >> 8) + 128;
            result[i] = (byte)Math.Clamp(shifted, 0, 255);
        }
        return result;
    }

    /// <summary>
    /// 将 8-bit 无符号 PCM 采样转换为 16-bit 有符号格式。
    /// </summary>
    /// <param name="samples8">8-bit 无符号 PCM 数据</param>
    /// <returns>16-bit 有符号 PCM 数据</returns>
    public static short[] Convert8To16Bit(byte[] samples8)
    {
        var result = new short[samples8.Length];
        for (int i = 0; i < samples8.Length; i++)
        {
            // 8-bit 无符号 (0..255) → 16-bit 有符号 (-32768..32767)
            result[i] = (short)((samples8[i] - 128) << 8);
        }
        return result;
    }

    // === 实用方法 ===

    /// <summary>
    /// 获取常用目标采样率对应的音频块大小（约 42ms 间隔对应的采样数）。
    /// </summary>
    /// <param name="sampleRate">目标采样率（Hz）</param>
    /// <param name="intervalMs">采集间隔（毫秒），默认 42ms</param>
    /// <returns>采样数</returns>
    public static int GetBlockSampleCount(int sampleRate, int intervalMs = 42)
    {
        return sampleRate * intervalMs / 1000;
    }

    /// <summary>
    /// 将 NES 原生 48000Hz 重采样为目标采样率的便捷方法。
    /// </summary>
    /// <param name="samples">NES 原生采样数据（48000Hz, 8-bit PCM）</param>
    /// <param name="toRate">目标采样率（Hz），默认 44100</param>
    /// <param name="quality">插值质量</param>
    /// <returns>重采样后的 PCM 数据</returns>
    public static byte[] ResampleNesToTarget(
        byte[] samples,
        int toRate = WebDefaultRate,
        ResampleQuality quality = ResampleQuality.Linear)
    {
        return Resample(samples, NesDefaultRate, toRate, quality);
    }
}

/// <summary>
/// 重采样质量等级。
/// </summary>
public enum ResampleQuality
{
    /// <summary>最近邻插值 — 最快，低频失真明显</summary>
    Nearest,

    /// <summary>线性插值 — 速度与质量间的良好平衡（推荐）</summary>
    Linear,
}
