using System.Buffers;
using System.IO;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// RLE16 编码器/解码器。将 NES 6-bit 调色板索引缓冲（256×224=57344 字节）
/// 压缩为 RLE16 格式。针对 NES 帧画面（大块同色区域）优化。
/// </summary>
/// <remarks>
/// 格式：
///   [0]       — 1 字节标签：0x00=RAW, 0x01=RLE16
///   [1..]     — 数据体
/// RAW 模式：标签后为原始 57344 字节索引数据。
/// RLE16 模式：标签后为 2 字节运行体序列。
///   运行体（大端）：
///     bits 15-10: 颜色索引（6 位，0-63）
///     bits 9-0:   长度-1（10 位，1-1024）
/// 当 RLE 输出 ≥ 57345 字节时自动回退到 RAW。
/// </remarks>
public static class Rle16Encoder
{
    /// <summary>RAW 模式标签（0x00）</summary>
    public const byte TagRaw = 0x00;

    /// <summary>RLE16 模式标签（0x01）</summary>
    public const byte TagRle16 = 0x01;

    /// <summary>一帧的像素总数（256×224）</summary>
    private const int FramePixelCount = 57344;

    /// <summary>最大运行长度</summary>
    private const int MaxRunLength = 1024;

    /// <summary>RAW 回退阈值（FramePixelCount + 1 字节标签）</summary>
    private const int RawFallbackThreshold = FramePixelCount + 1;

    /// <summary>
    /// 将 256×224 调色板索引缓冲编码为 RLE16 格式。
    /// 自动选择 RLE16 或 RAW 回退。
    /// </summary>
    /// <param name="indexBuffer">6-bit 调色板索引（0-63），每像素 1 字节，长度必须为 57344</param>
    /// <returns>RLE16 或 RAW 编码的字节数组</returns>
    public static byte[] Encode(byte[] indexBuffer)
    {
        ArgumentNullException.ThrowIfNull(indexBuffer);
        if (indexBuffer.Length != FramePixelCount)
            throw new ArgumentException($"索引缓冲大小必须为 {FramePixelCount}，实际为 {indexBuffer.Length}", nameof(indexBuffer));

        return Encode((ReadOnlySpan<byte>)indexBuffer);
    }

    /// <summary>
    /// 将调色板索引缓冲编码为 RLE16 格式（Span 重载，供内部高性能路径使用）。
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> indexBuffer)
    {
        if (indexBuffer.Length == 0)
            return [];

        // 最坏情况：每像素一个 run（2 字节）+ 1 字节标签。
        // 从 ArrayPool 租用工作缓冲，避免每帧 MemoryStream 的内部缓冲增长与 ToArray 拷贝。
        int capacity = 1 + indexBuffer.Length * 2;
        byte[] rented = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            rented[0] = TagRle16;
            int pos = 1;
            int i = 0;
            while (i < indexBuffer.Length)
            {
                byte current = indexBuffer[i];
                int runLength = 1;
                while (i + runLength < indexBuffer.Length
                       && runLength < MaxRunLength
                       && indexBuffer[i + runLength] == current)
                {
                    runLength++;
                }

                // 写入运行体：高 6 位颜色索引 + 低 10 位长度-1
                ushort runValue = (ushort)((current << 10) | (runLength - 1));
                rented[pos++] = (byte)(runValue >> 8);   // 高字节
                rented[pos++] = (byte)(runValue & 0xFF); // 低字节

                i += runLength;
            }

            if (pos >= RawFallbackThreshold)
            {
                // 回退到 RAW：标签 + 原始数据
                var raw = new byte[1 + indexBuffer.Length];
                raw[0] = TagRaw;
                indexBuffer.CopyTo(new Span<byte>(raw, 1, indexBuffer.Length));
                return raw;
            }

            // 交付给调用方的是精确大小数组（每个消费方持有独立帧数据）
            var result = new byte[pos];
            Array.Copy(rented, result, pos);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// 将 RLE16 或 RAW 编码的数据解码为原始调色板索引缓冲。
    /// </summary>
    /// <param name="rleData">RLE16 或 RAW 编码的字节数组</param>
    /// <returns>原始 256×224 调色板索引字节数组</returns>
    /// <exception cref="InvalidDataException">标签无效或数据截断</exception>
    public static byte[] Decode(ReadOnlySpan<byte> rleData)
    {
        if (rleData.Length == 0)
            return [];

        byte tag = rleData[0];
        if (tag != TagRaw && tag != TagRle16)
            throw new InvalidDataException($"无效的 RLE16 标签：0x{tag:X2}，应为 0x00(RAW) 或 0x01(RLE16)");

        if (tag == TagRaw)
        {
            if (rleData.Length < 1 + FramePixelCount)
                throw new InvalidDataException($"RAW 数据截断：需要 {FramePixelCount} 字节，实际 {rleData.Length - 1} 字节");
            return rleData.Slice(1, FramePixelCount).ToArray();
        }

        // RLE16：展开运行体
        using var ms = new MemoryStream(FramePixelCount);
        int pos = 1;
        while (pos + 1 < rleData.Length && ms.Length < FramePixelCount)
        {
            ushort runValue = (ushort)((rleData[pos] << 8) | rleData[pos + 1]);
            int colorIndex = runValue >> 10;
            int length = (runValue & 0x3FF) + 1;

            for (int i = 0; i < length && ms.Length < FramePixelCount; i++)
                ms.WriteByte((byte)colorIndex);

            pos += 2;
        }

        if (ms.Length < FramePixelCount)
            throw new InvalidDataException($"RLE16 数据截断：解码后仅 {ms.Length} 字节，需要 {FramePixelCount} 字节");

        return ms.ToArray();
    }
}
