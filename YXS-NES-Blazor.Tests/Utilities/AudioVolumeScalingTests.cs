using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应方案需求8：PCM 16-bit 主音量缩放。
/// 验证 ScaleVolume 在各音量等级（0/50/100）下正确缩放 PCM 采样值。
/// </summary>
public sealed class AudioVolumeScalingTests
{
    /// <summary>
    /// 构造 16-bit little-endian PCM 字节数组。
    /// 例如: MakePcm(100, 200, 300) → [100,0, 200,0, 44,1]
    /// </summary>
    private static byte[] MakePcm(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            bytes[i * 2] = (byte)(samples[i] & 0xFF);
            bytes[i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }
        return bytes;
    }

    /// <summary>
    /// 从字节数组读回 short 值用于断言。
    /// </summary>
    private static short ReadSample(byte[] data, int index)
    {
        int offset = index * 2;
        return (short)(data[offset] | (data[offset + 1] << 8));
    }

    // === 正常缩放 ===

    [Fact]
    public void Volume100_ProducesIdenticalOutput()
    {
        var input = MakePcm(100, 200, 300, -100, -200);
        var original = input.ToArray();

        AudioVolumeUtility.ScaleVolume(input, 100);

        for (int i = 0; i < input.Length; i++)
            Assert.Equal(original[i], input[i]);
    }

    [Fact]
    public void Volume50_HalvesAllSamples()
    {
        var input = MakePcm(100, 200, 300, -100, -200);

        AudioVolumeUtility.ScaleVolume(input, 50);

        Assert.Equal(50, ReadSample(input, 0));
        Assert.Equal(100, ReadSample(input, 1));
        Assert.Equal(150, ReadSample(input, 2));
        Assert.Equal(-50, ReadSample(input, 3));
        Assert.Equal(-100, ReadSample(input, 4));
    }

    [Fact]
    public void Volume0_ProducesAllZeros()
    {
        var input = MakePcm(100, 200, 300, -100);

        AudioVolumeUtility.ScaleVolume(input, 0);

        for (int i = 0; i < 4; i++)
            Assert.Equal(0, ReadSample(input, i));
    }

    // === 边界条件 ===

    [Fact]
    public void VolumeClampedTo100_Over100_NoEffect()
    {
        var input = MakePcm(100);
        var original = input.ToArray();

        // 音量被钳制在 0-100
        AudioVolumeUtility.ScaleVolume(input, 150);

        // 钳制后在 ScaleVolume 内部处理
        Assert.Equal(original[0], input[0]);
    }

    [Fact]
    public void VolumeClampedTo0_BelowZero_ProducesZeros()
    {
        var input = MakePcm(100);

        AudioVolumeUtility.ScaleVolume(input, -10);

        Assert.Equal(0, ReadSample(input, 0));
    }

    [Fact]
    public void EmptyArray_NoException()
    {
        var input = Array.Empty<byte>();
        var ex = Record.Exception(() => AudioVolumeUtility.ScaleVolume(input, 50));
        Assert.Null(ex);
    }

    [Fact]
    public void MaxShortValue_PreservesSign()
    {
        var input = MakePcm(short.MaxValue, short.MinValue);

        AudioVolumeUtility.ScaleVolume(input, 50);

        // 32767 / 2 = 16383 (截断)
        Assert.InRange(ReadSample(input, 0), 16383, 16384);
        // -32768 / 2 = -16384
        Assert.Equal(-16384, ReadSample(input, 1));
    }

    // === 单一样本定点测试 ===

    [Fact]
    public void SingleSample_MaxVolume_Unchanged()
    {
        var input = MakePcm(1000);
        AudioVolumeUtility.ScaleVolume(input, 100);
        Assert.Equal(1000, ReadSample(input, 0));
    }

    [Fact]
    public void SingleSample_ZeroVolume_Silence()
    {
        var input = MakePcm(1000);
        AudioVolumeUtility.ScaleVolume(input, 0);
        Assert.Equal(0, ReadSample(input, 0));
    }

    [Fact]
    public void Volume75_ThreeQuarterScale()
    {
        var input = MakePcm(100);

        AudioVolumeUtility.ScaleVolume(input, 75);

        Assert.Equal(75, ReadSample(input, 0));
    }
}
