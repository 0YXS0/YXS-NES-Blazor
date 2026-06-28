using System.IO.Compression;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 帧缓冲编码器。
/// 将 RGBA 像素数据编码为 JPEG、PNG 或原始（Raw）格式，
/// 供 SignalR Hub 向浏览器客户端传输帧画面。
/// </summary>
/// <remarks>
/// <para>编码格式对比：</para>
/// <list type="bullet">
///   <item><b>Raw</b> — 零开销，原始 RGBA 字节，带宽占用最大（272×240×4 = 261KB/帧）</item>
///   <item><b>PNG</b> — 无损压缩，纯 C# 实现（<see cref="ZLibStream"/>），无外部依赖，典型 15-50KB/帧</item>
///   <item><b>JPEG</b> — 有损压缩，需要 SkiaSharp NuGet 包；未安装时自动回退为 PNG</item>
/// </list>
/// <para>
/// 若需 JPEG 支持，在项目中添加 <c>SkiaSharp</c> NuGet 包即可自动启用。
/// 通过反射检测 SkiaSharp 可用性，无需条件编译。
/// </para>
/// </remarks>
public class FrameBufferEncoder
{
    /// <summary>NES 标准输出宽度（像素）</summary>
    public const int NesWidth = 272;

    /// <summary>NES 标准输出高度（像素）</summary>
    public const int NesHeight = 240;

    /// <summary>默认 JPEG 质量（0-100）</summary>
    public const int DefaultJpegQuality = 80;

    /// <summary>RGBA 帧的字节大小（272 × 240 × 4）</summary>
    public const int NesFrameByteSize = NesWidth * NesHeight * 4;

    // === 编码格式常量（与 FrameDataPayload.Encoding 对应） ===

    public const string EncodingRaw = "rgba";
    public const string EncodingPng = "png";
    public const string EncodingJpegQ80 = "jpeg_q80";
    public const string EncodingJpegQ50 = "jpeg_q50";

    // === PNG 常量 ===

    private static readonly byte[] PngSignature =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private const int PngBitDepth = 8;
    private const int PngColorTypeRgba = 6; // RGBA，每通道 8 位
    private const int PngFilterNone = 0;

    // === JPEG 回退 ===

    /// <summary>
    /// 当 SkiaSharp 不可用时，JPEG 编码是否自动回退为 PNG。
    /// 设为 false 则抛出 <see cref="NotSupportedException"/>。
    /// </summary>
    public bool FallbackToPngOnMissingSkiaSharp { get; set; } = true;

    // === 公共方法 ===

    /// <summary>
    /// 将 RGBA 像素数据封装为原始格式（仅复制数据，确保不可变性）。
    /// </summary>
    /// <param name="rgba">RGBA 像素数据（R、G、B、A 顺序）</param>
    /// <param name="width">图像宽度（像素）</param>
    /// <param name="height">图像高度（像素）</param>
    /// <returns>原始 RGBA 字节数组的副本</returns>
    /// <exception cref="ArgumentException">数据长度与宽高不匹配</exception>
    public byte[] WrapRaw(byte[] rgba, int width, int height)
    {
        ValidateInput(rgba, width, height);

        var result = new byte[rgba.Length];
        Array.Copy(rgba, result, rgba.Length);
        return result;
    }

    /// <summary>
    /// 将 RGBA 像素数据编码为 PNG 格式。
    /// 纯 C# 实现，使用 <see cref="ZLibStream"/> 进行 DEFLATE 压缩。
    /// </summary>
    /// <param name="rgba">RGBA 像素数据</param>
    /// <param name="width">图像宽度（像素）</param>
    /// <param name="height">图像高度（像素）</param>
    /// <returns>PNG 编码的字节数组</returns>
    /// <exception cref="ArgumentException">数据长度与宽高不匹配</exception>
    public byte[] EncodeToPng(byte[] rgba, int width, int height)
    {
        ValidateInput(rgba, width, height);

        using var ms = new MemoryStream();

        // 1. PNG 签名
        ms.Write(PngSignature, 0, PngSignature.Length);

        // 2. IHDR 块
        WriteIhdrChunk(ms, width, height);

        // 3. IDAT 块（压缩后的图像数据）
        WriteIdatChunk(ms, rgba, width, height);

        // 4. IEND 块
        WriteIendChunk(ms);

        return ms.ToArray();
    }

    /// <summary>
    /// 将 RGBA 像素数据编码为 JPEG 格式。
    /// </summary>
    /// <param name="rgba">RGBA 像素数据</param>
    /// <param name="width">图像宽度（像素）</param>
    /// <param name="height">图像高度（像素）</param>
    /// <param name="quality">JPEG 质量（0-100），默认 80</param>
    /// <returns>JPEG 编码的字节数组</returns>
    /// <remarks>
    /// <para>需要 <c>SkiaSharp</c> NuGet 包才能生成真正的 JPEG 数据。</para>
    /// <para>若 SkiaSharp 不可用且 <see cref="FallbackToPngOnMissingSkiaSharp"/> 为 true，
    /// 则自动回退为 PNG 编码。</para>
    /// </remarks>
    public byte[] EncodeToJpeg(byte[] rgba, int width, int height, int quality = DefaultJpegQuality)
    {
        ValidateInput(rgba, width, height);

        // 尝试通过 SkiaSharp 编码
        var skiaResult = TryEncodeJpegWithSkiaSharp(rgba, width, height, quality);
        if (skiaResult != null)
            return skiaResult;

        // 回退逻辑
        if (FallbackToPngOnMissingSkiaSharp)
            return EncodeToPng(rgba, width, height);

        throw new NotSupportedException(
            "JPEG 编码需要 SkiaSharp NuGet 包。请在项目中添加 SkiaSharp 引用，" +
            "或将 FrameBufferEncoder.FallbackToPngOnMissingSkiaSharp 设为 true 以自动回退为 PNG。");
    }

    /// <summary>
    /// 根据编码字符串自动选择合适的编码方式。
    /// </summary>
    /// <param name="rgba">RGBA 像素数据</param>
    /// <param name="width">图像宽度</param>
    /// <param name="height">图像高度</param>
    /// <param name="encoding">编码标识（"rgba", "png", "jpeg_q80", "jpeg_q50"）</param>
    /// <returns>编码后的字节数组</returns>
    /// <exception cref="ArgumentException">不支持的编码格式</exception>
    public byte[] Encode(byte[] rgba, int width, int height, string encoding)
    {
        return encoding switch
        {
            EncodingRaw => WrapRaw(rgba, width, height),
            EncodingPng => EncodeToPng(rgba, width, height),
            EncodingJpegQ80 => EncodeToJpeg(rgba, width, height, 80),
            EncodingJpegQ50 => EncodeToJpeg(rgba, width, height, 50),
            _ => throw new ArgumentException(
                $"不支持的编码格式: '{encoding}'。" +
                $"支持的格式: {EncodingRaw}, {EncodingPng}, {EncodingJpegQ80}, {EncodingJpegQ50}",
                nameof(encoding)),
        };
    }

    /// <summary>
    /// 快速获取指定编码下预估的帧数据大小。
    /// </summary>
    /// <param name="encoding">编码标识</param>
    /// <returns>预估字节数</returns>
    public static int EstimateFrameSize(string encoding)
    {
        return encoding switch
        {
            EncodingRaw => NesFrameByteSize,
            EncodingPng => NesFrameByteSize / 6,        // 典型压缩比 ~6:1
            EncodingJpegQ80 => NesFrameByteSize / 8,    // 典型压缩比 ~8:1
            EncodingJpegQ50 => NesFrameByteSize / 12,   // 典型压缩比 ~12:1
            _ => NesFrameByteSize,
        };
    }

    // === 私有方法 ===

    private static void ValidateInput(byte[] rgba, int width, int height)
    {
        if (rgba == null)
            throw new ArgumentNullException(nameof(rgba));
        if (width <= 0)
            throw new ArgumentException("图像宽度必须大于 0。", nameof(width));
        if (height <= 0)
            throw new ArgumentException("图像高度必须大于 0。", nameof(height));

        int expectedSize = width * height * 4;
        if (rgba.Length < expectedSize)
            throw new ArgumentException(
                $"RGBA 数据长度不足。期望至少 {expectedSize} 字节（{width}×{height}×4），实际 {rgba.Length} 字节。",
                nameof(rgba));
    }

    // === PNG 写入方法 ===

    private static void WriteIhdrChunk(Stream stream, int width, int height)
    {
        // IHDR 数据：13 字节
        var ihdr = new byte[13];
        WriteBigEndianInt32(ihdr, 0, width);
        WriteBigEndianInt32(ihdr, 4, height);
        ihdr[8] = PngBitDepth;
        ihdr[9] = PngColorTypeRgba;
        // ihdr[10..12] 保持为零（压缩/滤波/隔行均默认）

        WritePngChunk(stream, [0x49, 0x48, 0x44, 0x52], ihdr); // "IHDR"
    }

    private static void WriteIdatChunk(Stream stream, byte[] rgba, int width, int height)
    {
        // 构建滤波后的扫描线数据
        int bytesPerRow = width * 4;
        int filteredRowSize = 1 + bytesPerRow; // 1 字节滤波器 + RGBA 像素
        int totalFilteredSize = height * filteredRowSize;

        var filtered = new byte[totalFilteredSize];
        for (int y = 0; y < height; y++)
        {
            int srcOffset = y * bytesPerRow;
            int dstOffset = y * filteredRowSize;

            // 滤波器类型：0x00 = None（无差分）
            filtered[dstOffset] = PngFilterNone;

            // 复制 RGBA 像素（PNG 要求 RGBA 顺序，与输入一致）
            Array.Copy(rgba, srcOffset, filtered, dstOffset + 1, bytesPerRow);
        }

        // Zlib（DEFLATE）压缩
        using var compressedStream = new MemoryStream();
        using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Optimal))
        {
            zlib.Write(filtered, 0, filtered.Length);
        }

        WritePngChunk(stream, [0x49, 0x44, 0x41, 0x54], compressedStream.ToArray()); // "IDAT"
    }

    private static void WriteIendChunk(Stream stream)
    {
        WritePngChunk(stream, [0x49, 0x45, 0x4E, 0x44], []); // "IEND"
    }

    private static void WritePngChunk(Stream stream, byte[] type, byte[] data)
    {
        // 长度（4 字节，大端）
        var length = new byte[4];
        WriteBigEndianInt32(length, 0, data.Length);
        stream.Write(length, 0, 4);

        // 类型（4 字节，ASCII）
        stream.Write(type, 0, 4);

        // 数据
        if (data.Length > 0)
            stream.Write(data, 0, data.Length);

        // CRC32（类型 + 数据）
        uint crc = ComputePngCrc32(type, data);
        var crcBytes = new byte[4];
        WriteBigEndianInt32(crcBytes, 0, (int)crc);
        stream.Write(crcBytes, 0, 4);
    }

    private static void WriteBigEndianInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset + 0] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    /// <summary>
    /// 计算 PNG 块的 CRC32（多项式 0xEDB88320）。
    /// 对 type（4 字节）+ data（N 字节）计算校验和。
    /// </summary>
    private static uint ComputePngCrc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;

        // 处理类型字节
        for (int i = 0; i < type.Length; i++)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ type[i]) & 0xFF];

        // 处理数据字节
        for (int i = 0; i < data.Length; i++)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ data[i]) & 0xFF];

        return crc ^ 0xFFFFFFFF;
    }

    /// <summary>CRC32 查找表（IEEE 802.3 标准多项式）</summary>
    private static readonly uint[] Crc32Table = GenerateCrc32Table();

    private static uint[] GenerateCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint crc = i;
            for (int j = 0; j < 8; j++)
            {
                if ((crc & 1) != 0)
                    crc = (crc >> 1) ^ 0xEDB88320;
                else
                    crc >>= 1;
            }
            table[i] = crc;
        }
        return table;
    }

    // === SkiaSharp 集成 ===

    /// <summary>
    /// 尝试使用 SkiaSharp 编码 JPEG（通过反射检测可用性）。
    /// </summary>
    /// <returns>JPEG 字节数组，若 SkiaSharp 不可用则返回 null</returns>
    private static byte[]? TryEncodeJpegWithSkiaSharp(
        byte[] rgba, int width, int height, int quality)
    {
        try
        {
            // 通过反射调用 SkiaSharp，避免硬依赖
            var skBitmapType = Type.GetType(
                "SkiaSharp.SKBitmap, SkiaSharp", throwOnError: false);
            var skImageType = Type.GetType(
                "SkiaSharp.SKImage, SkiaSharp", throwOnError: false);
            var skColorTypeType = Type.GetType(
                "SkiaSharp.SKColorType, SkiaSharp", throwOnError: false);
            var skAlphaTypeType = Type.GetType(
                "SkiaSharp.SKAlphaType, SkiaSharp", throwOnError: false);
            var skEncodedImageFormatType = Type.GetType(
                "SkiaSharp.SKEncodedImageFormat, SkiaSharp", throwOnError: false);

            if (skBitmapType == null || skImageType == null)
                return null;

            // 获取枚举成员
            var rgba8888 = Enum.Parse(skColorTypeType!, "Rgba8888");
            var premul = Enum.Parse(skAlphaTypeType!, "Premul");
            var jpegFormat = Enum.Parse(skEncodedImageFormatType!, "Jpeg");

            // new SKBitmap(width, height, Rgba8888, Premul)
            var bitmap = Activator.CreateInstance(skBitmapType,
                width, height, rgba8888, premul);
            if (bitmap == null) return null;

            // bitmap.SetPixels(rgba)
            var setPixelsMethod = skBitmapType.GetMethod("SetPixels");
            if (setPixelsMethod == null) return null;
            var intPtrType = setPixelsMethod.GetParameters()[0].ParameterType;
            if (intPtrType == null) return null;

            // 将 byte[] 固定到内存中作为 IntPtr 传入
            var gcHandle = System.Runtime.InteropServices.GCHandle.Alloc(
                rgba, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var ptr = gcHandle.AddrOfPinnedObject();
                setPixelsMethod.Invoke(bitmap, [ptr]);

                // SKImage.FromBitmap(bitmap)
                var fromBitmapMethod = skImageType.GetMethod(
                    "FromBitmap", [skBitmapType]);
                var image = fromBitmapMethod?.Invoke(null, [bitmap]);
                if (image == null) return null;

                // image.Encode(SKEncodedImageFormat.Jpeg, quality)
                var encodeMethod = skImageType.GetMethod(
                    "Encode", [skEncodedImageFormatType!, typeof(int)]);
                var skData = encodeMethod?.Invoke(image, [jpegFormat, quality]);
                if (skData == null) return null;

                // skData.ToArray()
                var toArrayMethod = skData.GetType().GetMethod("ToArray");
                var result = toArrayMethod?.Invoke(skData, null) as byte[];

                // skData.Dispose()
                (skData as IDisposable)?.Dispose();
                // image.Dispose()
                (image as IDisposable)?.Dispose();

                return result;
            }
            finally
            {
                gcHandle.Free();
                (bitmap as IDisposable)?.Dispose();
            }
        }
        catch
        {
            // SkiaSharp 不可用或调用失败，静默回退
            return null;
        }
    }
}
