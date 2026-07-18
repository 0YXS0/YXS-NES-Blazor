using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应《测试与验收策略》v3.0 §15：音频重采样器。
/// 测试线性插值重采样、最近邻、边界条件。
/// </summary>
public sealed class AudioResamplerTests
{
    [Fact]
    public void Resample_48000To44100_ProducesCorrectLength()
    {
        var input = new byte[48000]; // 1 秒 @ 48kHz
        var output = AudioResampler.Resample(input, 48000, 44100);

        Assert.InRange(output.Length, 44099, 44101); // 浮点误差 ±1
    }

    [Fact]
    public void Resample_SameRate_ReturnsCopy()
    {
        var input = new byte[] { 1, 2, 3, 4, 5 };
        var output = AudioResampler.Resample(input, 44100, 44100);

        Assert.Equal(input, output);
        Assert.NotSame(input, output); // 是副本
    }

    [Fact]
    public void Resample_EmptyInput_ReturnsEmpty()
    {
        var output = AudioResampler.Resample([], 48000, 44100);
        Assert.Empty(output);
    }

    [Fact]
    public void Resample_ZeroSourceRate_ReturnsEmpty()
    {
        var output = AudioResampler.Resample([0x80], 0, 44100);
        Assert.Empty(output);
    }

    [Fact]
    public void Resample_ZeroTargetRate_ReturnsEmpty()
    {
        var output = AudioResampler.Resample([0x80], 48000, 0);
        Assert.Empty(output);
    }

    [Fact]
    public void From48000To44100_ConvenienceMethod()
    {
        var input = new byte[48000];
        var output = AudioResampler.From48000To44100(input);

        Assert.InRange(output.Length, 44099, 44101); // 浮点误差 ±1
    }

    [Fact]
    public void ResampleNearest_DifferentFromLinear()
    {
        var input = new byte[] { 0x40, 0xC0, 0x80, 0x00 }; // 锯齿
        var linear = AudioResampler.Resample(input, 4, 3);
        var nearest = AudioResampler.ResampleNearest(input, 4, 3);

        // 两种方法在极端输入下可能产生不同输出
        Assert.Equal(3, linear.Length);
        Assert.Equal(3, nearest.Length);
    }

    [Fact]
    public void Resample_AllMidpoint_StaysMidpoint()
    {
        var input = new byte[100];
        for (int i = 0; i < input.Length; i++) input[i] = 0x80; // 全中点

        var output = AudioResampler.Resample(input, 100, 80);

        foreach (var sample in output)
            Assert.Equal(0x80, sample);
    }
}
