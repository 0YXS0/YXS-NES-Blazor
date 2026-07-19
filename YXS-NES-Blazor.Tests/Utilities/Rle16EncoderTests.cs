using YXS_NES_Blazor.Server.Utilities;

namespace YXS_NES_Blazor.Tests.Utilities;

/// <summary>
/// 对应《测试与验收策略》v3.0 §15：RLE16 编码/解码数据完整性。
/// 验证编码/解码往返一致、RAW 回退正确、边界值处理、无效输入抛出异常。
/// </summary>
public sealed class Rle16EncoderTests
{
    private const int FrameSize = 256 * 224; // 57344

    // ============================================================
    // 编码/解码往返测试
    // ============================================================

    [Fact]
    public void EncodeDecode_SolidFill_RoundTrip()
    {
        // 纯色填充：全部索引 0x15
        var input = new byte[FrameSize];
        Array.Fill(input, (byte)0x15);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_Alternating_RoundTrip()
    {
        // 交替两种颜色：0x15, 0x2A 交替
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)((i & 1) == 0 ? 0x15 : 0x2A);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_Random_RoundTrip()
    {
        // 随机 6-bit 颜色索引
        var rng = new Random(42);
        var input = new byte[FrameSize];
        rng.NextBytes(input);
        // 遮蔽为 6-bit 索引
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)(input[i] & 0x3F);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_Gradient_RoundTrip()
    {
        // 渐变色：0..63 循环重复
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)(i & 0x3F);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_MaxRunLength_RoundTrip()
    {
        // 最大运行长度：1024 个相同颜色 + 剩余填充另一种颜色
        var input = new byte[FrameSize];
        for (int i = 0; i < 1024; i++)
            input[i] = 0x2A;
        for (int i = 1024; i < FrameSize; i++)
            input[i] = 0x15;

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_MinRunLength_RoundTrip()
    {
        // 最小运行长度：每像素不同颜色（单像素交替）
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)((i % 64) & 0x3F);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    // ============================================================
    // RAW 回退阈值测试
    // ============================================================

    [Fact]
    public void Encode_RawFallback_WhenRleExceedsThreshold()
    {
        // 构造一个 RLE 无法有效压缩的模式（每个像素颜色都不同）
        // 导致 RLE 输出 >= 57345（FrameSize + 1），应回退 RAW 模式
        var rng = new Random(123);
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)(rng.Next(64) & 0x3F);

        var encoded = Rle16Encoder.Encode(input);

        // 验证首字节为 RAW 标签
        Assert.Equal(Rle16Encoder.TagRaw, encoded[0]);
    }

    [Fact]
    public void Encode_RawFallback_RoundTrip()
    {
        // RAW 回退后解码结果仍应与原始一致
        var rng = new Random(456);
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)(rng.Next(64) & 0x3F);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    // ============================================================
    // 边界值测试
    // ============================================================

    [Fact]
    public void EncodeDecode_ColorIndex0_RoundTrip()
    {
        // 颜色索引下边界：全索引 0
        var input = new byte[FrameSize];
        Array.Fill(input, (byte)0);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_ColorIndex63_RoundTrip()
    {
        // 颜色索引上边界：全索引 63
        var input = new byte[FrameSize];
        Array.Fill(input, (byte)63);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    [Fact]
    public void EncodeDecode_Index0And63_Alternating()
    {
        // 边界色交替：索引 0 和 63 交替
        var input = new byte[FrameSize];
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)((i & 1) == 0 ? 0 : 63);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(input, decoded);
    }

    // ============================================================
    // 输出结构验证
    // ============================================================

    [Fact]
    public void Decode_ReturnsCorrectSize()
    {
        // 解码结果始终为 FrameSize
        var rng = new Random(789);
        var input = new byte[FrameSize];
        rng.NextBytes(input);
        for (int i = 0; i < FrameSize; i++)
            input[i] = (byte)(input[i] & 0x3F);

        var encoded = Rle16Encoder.Encode(input);
        var decoded = Rle16Encoder.Decode(encoded);

        Assert.Equal(FrameSize, decoded.Length);
    }

    [Fact]
    public void Encode_TagIsValid()
    {
        // 编码结果首字节必须是 TagRaw 或 TagRle16
        var input = new byte[FrameSize];
        Array.Fill(input, (byte)0x15);

        var encoded = Rle16Encoder.Encode(input);

        Assert.True(encoded[0] == Rle16Encoder.TagRaw || encoded[0] == Rle16Encoder.TagRle16,
            $"标签字节必须为 {Rle16Encoder.TagRaw}(RAW) 或 {Rle16Encoder.TagRle16}(RLE16)");
    }

    // ============================================================
    // 无效输入异常测试
    // ============================================================

    [Fact]
    public void Decode_InvalidTag_Throws()
    {
        // 首字节非 0x00/0x01 应抛出异常
        var invalidData = new byte[] { 0xFF, 0x00, 0x01 };

        var ex = Assert.Throws<InvalidDataException>(() => Rle16Encoder.Decode(invalidData));
        Assert.Contains("标签", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decode_TruncatedRle16_Throws()
    {
        // RLE16 标签后数据不足 2 字节
        var truncated = new byte[] { Rle16Encoder.TagRle16, 0x00 };

        var ex = Assert.Throws<InvalidDataException>(() => Rle16Encoder.Decode(truncated));
        Assert.Contains("截断", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decode_TruncatedRaw_Throws()
    {
        // RAW 标签后数据不足 FrameSize
        var truncated = new byte[] { Rle16Encoder.TagRaw }; // 无数据

        var ex = Assert.Throws<InvalidDataException>(() => Rle16Encoder.Decode(truncated));
        Assert.Contains("截断", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Encode_NullInput_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Rle16Encoder.Encode(null!));
    }

    [Fact]
    public void Encode_WrongSizeInput_Throws()
    {
        var wrongSize = new byte[100];

        var ex = Assert.Throws<ArgumentException>(() => Rle16Encoder.Encode(wrongSize));
        Assert.Contains("大小", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
