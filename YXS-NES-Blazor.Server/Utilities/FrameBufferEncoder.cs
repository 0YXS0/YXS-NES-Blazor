namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// 帧缓冲 JPEG 编码器。将 256×224 RGBA 帧数据编码为 JPEG 字节流，
/// 供联机帧广播使用。实现最小化基线 DCT JPEG 编码，无外部依赖。
/// </summary>
/// <remarks>
/// 编码质量固定为 ~50（标准亮度量化表），输出为完整 JFIF JPEG 文件。
/// 256×224 帧典型输出大小约 8-15KB。
/// </remarks>
public static class FrameBufferEncoder
{
    // === JPEG 标准标记 ===
    private const byte MarkerSOI = 0xD8;
    private const byte MarkerEOI = 0xD9;
    private const byte MarkerDQT = 0xDB;
    private const byte MarkerSOF0 = 0xC0;
    private const byte MarkerDHT = 0xC4;
    private const byte MarkerSOS = 0xDA;
    private const byte MarkerDRI = 0xDD;
    private const byte MarkerAPP0 = 0xE0;
    private const byte MarkerCOM = 0xFE;

    // JFIF 标识
    private static readonly byte[] JfifId = "JFIF\0"u8.ToArray();

    /// <summary>默认质量因子（1-100），影响量化表缩放</summary>
    public const int DefaultQuality = 50;

    /// <summary>
    /// 将 256×224 RGBA 像素数据编码为 JPEG 字节。
    /// 输入为 256×224×4 字节数组（每像素 RGBA 4 字节）。
    /// </summary>
    public static byte[] EncodeJpeg(byte[] rgbaPixels, int width = 256, int height = 224, int quality = DefaultQuality)
    {
        using var ms = new MemoryStream();
        var writer = new JpegWriter(ms);

        // SOI
        writer.WriteMarker(MarkerSOI);

        // APP0 (JFIF)
        WriteApp0(writer);

        // DQT — 亮度 + 色度量化表
        WriteQuantizationTables(writer, quality);

        // SOF0 — 帧头
        WriteFrameHeader(writer, width, height);

        // DHT — Huffman 表
        WriteHuffmanTables(writer);

        // SOS + 压缩数据
        WriteScan(writer, rgbaPixels, width, height, quality);

        // EOI
        writer.WriteMarker(MarkerEOI);

        return ms.ToArray();
    }

    // === JFIF APP0 ===
    private static void WriteApp0(JpegWriter w)
    {
        w.WriteByte(0xFF);
        w.WriteByte(MarkerAPP0);
        w.WriteUInt16(16); // length
        w.WriteBytes(JfifId);
        w.WriteByte(1); // version major
        w.WriteByte(2); // version minor
        w.WriteByte(1); // density units (dots/inch)
        w.WriteUInt16(72);
        w.WriteUInt16(72);
        w.WriteByte(0);  // thumbnail width
        w.WriteByte(0);  // thumbnail height
    }

    // === 量化表 (标准 IJG 表，quality=50) ===
    private static readonly byte[] StdLuminanceQuant = {
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68,109,103, 77,
        24, 35, 55, 64, 81,104,113, 92,
        49, 64, 78, 87,103,121,120,101,
        72, 92, 95, 98,112,100,103, 99
    };

    private static readonly byte[] StdChrominanceQuant = {
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99
    };

    private static byte ScaleQuant(byte baseVal, int quality)
    {
        // 质量因子映射：quality=1→最压缩，quality=100→最高质量
        int q = Math.Clamp(quality, 1, 100);
        int scale = q < 50 ? 5000 / q : 200 - q * 2;
        int val = (baseVal * scale + 50) / 100;
        return (byte)Math.Clamp(val, 1, 255);
    }

    private static void WriteQuantizationTables(JpegWriter w, int quality)
    {
        // 亮度量化表 (ID=0)
        w.WriteByte(0xFF);
        w.WriteByte(MarkerDQT);
        w.WriteUInt16(2 + 65); // length
        w.WriteByte(0x00);     // P/Q + Tq (table 0, 8-bit)
        for (int i = 0; i < 64; i++)
            w.WriteByte(ScaleQuant(StdLuminanceQuant[ZigzagOrder[i]], quality));

        // 色度量化表 (ID=1)
        w.WriteByte(0xFF);
        w.WriteByte(MarkerDQT);
        w.WriteUInt16(2 + 65);
        w.WriteByte(0x01);     // table 1, 8-bit
        for (int i = 0; i < 64; i++)
            w.WriteByte(ScaleQuant(StdChrominanceQuant[ZigzagOrder[i]], quality));
    }

    // Zigzag 扫描顺序（JPEG 标准）
    private static readonly int[] ZigzagOrder = {
         0, 1, 8,16, 9, 2, 3,10,
        17,24,32,25,18,11, 4, 5,
        12,19,26,33,40,48,41,34,
        27,20,13, 6, 7,14,21,28,
        35,42,49,56,57,50,43,36,
        29,22,15,23,30,37,44,51,
        58,59,52,45,38,31,39,46,
        53,60,61,54,47,55,62,63
    };

    // === 帧头 SOF0 ===
    private static void WriteFrameHeader(JpegWriter w, int width, int height)
    {
        w.WriteByte(0xFF);
        w.WriteByte(MarkerSOF0);
        w.WriteUInt16(17); // length (8+3*3)
        w.WriteByte(8);    // precision
        w.WriteUInt16((ushort)height);
        w.WriteUInt16((ushort)width);
        w.WriteByte(3);    // 3 components (Y, Cb, Cr)

        // Y: ID=1, 2:2:0 subsampling
        w.WriteByte(1); w.WriteByte(0x22); w.WriteByte(0);
        // Cb: ID=2
        w.WriteByte(2); w.WriteByte(0x11); w.WriteByte(1);
        // Cr: ID=3
        w.WriteByte(3); w.WriteByte(0x11); w.WriteByte(1);
    }

    // === Huffman 表 (标准 JPEG 表) ===
    private static void WriteHuffmanTables(JpegWriter w)
    {
        // DC 亮度 (class=0, table=0)
        WriteHuffmanTable(w, 0x00, DcLuminanceCodes, DcLuminanceValues);
        // AC 亮度 (class=1, table=0)
        WriteHuffmanTable(w, 0x10, AcLuminanceCodes, AcLuminanceValues);
        // DC 色度 (class=0, table=1)
        WriteHuffmanTable(w, 0x01, DcChrominanceCodes, DcChrominanceValues);
        // AC 色度 (class=1, table=1)
        WriteHuffmanTable(w, 0x11, AcChrominanceCodes, AcChrominanceValues);
    }

    private static void WriteHuffmanTable(JpegWriter w, byte tableClass, byte[] codes, byte[] values)
    {
        w.WriteByte(0xFF);
        w.WriteByte(MarkerDHT);
        w.WriteUInt16((ushort)(2 + 1 + 16 + values.Length));
        w.WriteByte(tableClass);
        for (int i = 0; i < 16; i++)
            w.WriteByte(codes[i]);
        w.WriteBytes(values);
    }

    // 标准 DC 亮度 Huffman 表
    private static readonly byte[] DcLuminanceCodes = { 0,1,5,1,1,1,1,1,1,0,0,0,0,0,0,0 };
    private static readonly byte[] DcLuminanceValues = { 0,1,2,3,4,5,6,7,8,9,10,11 };
    private static readonly byte[] AcLuminanceCodes = { 0,2,1,3,3,2,4,3,5,5,4,4,0,0,1,0x7D };
    private static readonly byte[] AcLuminanceValues = {
        0x01,0x02,0x03,0x00,0x04,0x11,0x05,0x12,0x21,0x31,0x41,0x06,0x13,0x51,0x61,0x07,
        0x22,0x71,0x14,0x32,0x81,0x91,0xA1,0x08,0x23,0x42,0xB1,0xC1,0x15,0x52,0xD1,0xF0,
        0x24,0x33,0x62,0x72,0x82,0x09,0x0A,0x16,0x17,0x18,0x19,0x1A,0x25,0x26,0x27,0x28,
        0x29,0x2A,0x34,0x35,0x36,0x37,0x38,0x39,0x3A,0x43,0x44,0x45,0x46,0x47,0x48,0x49,
        0x4A,0x53,0x54,0x55,0x56,0x57,0x58,0x59,0x5A,0x63,0x64,0x65,0x66,0x67,0x68,0x69,
        0x6A,0x73,0x74,0x75,0x76,0x77,0x78,0x79,0x7A,0x83,0x84,0x85,0x86,0x87,0x88,0x89,
        0x8A,0x92,0x93,0x94,0x95,0x96,0x97,0x98,0x99,0x9A,0xA2,0xA3,0xA4,0xA5,0xA6,0xA7,
        0xA8,0xA9,0xAA,0xB2,0xB3,0xB4,0xB5,0xB6,0xB7,0xB8,0xB9,0xBA,0xC2,0xC3,0xC4,0xC5,
        0xC6,0xC7,0xC8,0xC9,0xCA,0xD2,0xD3,0xD4,0xD5,0xD6,0xD7,0xD8,0xD9,0xDA,0xE1,0xE2,
        0xE3,0xE4,0xE5,0xE6,0xE7,0xE8,0xE9,0xEA,0xF1,0xF2,0xF3,0xF4,0xF5,0xF6,0xF7,0xF8,
        0xF9,0xFA
    };
    private static readonly byte[] DcChrominanceCodes = { 0,3,1,1,1,1,1,1,1,1,1,0,0,0,0,0 };
    private static readonly byte[] DcChrominanceValues = { 0,1,2,3,4,5,6,7,8,9,10,11 };
    private static readonly byte[] AcChrominanceCodes = { 0,2,1,2,4,4,3,4,7,5,4,4,0,1,2,0x77 };
    private static readonly byte[] AcChrominanceValues = {
        0x00,0x01,0x02,0x03,0x11,0x04,0x05,0x21,0x31,0x06,0x12,0x41,0x51,0x07,0x61,0x71,
        0x13,0x22,0x32,0x81,0x08,0x14,0x42,0x91,0xA1,0xB1,0xC1,0x09,0x23,0x33,0x52,0xF0,
        0x15,0x62,0x72,0xD1,0x0A,0x16,0x24,0x34,0xE1,0x25,0xF1,0x17,0x18,0x19,0x1A,0x26,
        0x27,0x28,0x29,0x2A,0x35,0x36,0x37,0x38,0x39,0x3A,0x43,0x44,0x45,0x46,0x47,0x48,
        0x49,0x4A,0x53,0x54,0x55,0x56,0x57,0x58,0x59,0x5A,0x63,0x64,0x65,0x66,0x67,0x68,
        0x69,0x6A,0x73,0x74,0x75,0x76,0x77,0x78,0x79,0x7A,0x82,0x83,0x84,0x85,0x86,0x87,
        0x88,0x89,0x8A,0x92,0x93,0x94,0x95,0x96,0x97,0x98,0x99,0x9A,0xA2,0xA3,0xA4,0xA5,
        0xA6,0xA7,0xA8,0xA9,0xAA,0xB2,0xB3,0xB4,0xB5,0xB6,0xB7,0xB8,0xB9,0xBA,0xC2,0xC3,
        0xC4,0xC5,0xC6,0xC7,0xC8,0xC9,0xCA,0xD2,0xD3,0xD4,0xD5,0xD6,0xD7,0xD8,0xD9,0xDA,
        0xE2,0xE3,0xE4,0xE5,0xE6,0xE7,0xE8,0xE9,0xEA,0xF2,0xF3,0xF4,0xF5,0xF6,0xF7,0xF8,
        0xF9,0xFA
    };

    // === 扫描 + 压缩 ===
    private static void WriteScan(JpegWriter w, byte[] rgba, int width, int height, int quality)
    {
        // 提取 YCbCr 平面 (4:2:0)
        var (yPlane, cbPlane, crPlane) = ExtractYCbCr(rgba, width, height);

        // 准备 MCU 块
        int mcuWidth = (width + 15) / 16;
        int mcuHeight = (height + 15) / 16;

        // 量化表（缩放后）
        var yQuant = new int[64];
        var cQuant = new int[64];
        for (int i = 0; i < 64; i++)
        {
            yQuant[i] = ScaleQuant(StdLuminanceQuant[i], quality);
            cQuant[i] = ScaleQuant(StdChrominanceQuant[i], quality);
        }

        // 构建 Huffman 编码器
        var dcYHuff = new HuffmanEncoder(DcLuminanceCodes, DcLuminanceValues);
        var acYHuff = new HuffmanEncoder(AcLuminanceCodes, AcLuminanceValues);
        var dcCHuff = new HuffmanEncoder(DcChrominanceCodes, DcChrominanceValues);
        var acCHuff = new HuffmanEncoder(AcChrominanceCodes, AcChrominanceValues);

        // SOS 头
        w.WriteByte(0xFF);
        w.WriteByte(MarkerSOS);
        w.WriteUInt16(12); // length
        w.WriteByte(3);    // 3 components
        w.WriteByte(1); w.WriteByte(0x00); // Y: DC table 0, AC table 0
        w.WriteByte(2); w.WriteByte(0x11); // Cb: DC table 1, AC table 1
        w.WriteByte(3); w.WriteByte(0x11); // Cr: DC table 1, AC table 1
        w.WriteByte(0); // Ss
        w.WriteByte(63); // Se
        w.WriteByte(0); // Ah/Al

        // 位写入器
        var bits = new BitWriter(w);

        int prevDcY = 0, prevDcCb = 0, prevDcCr = 0;

        for (int my = 0; my < mcuHeight; my++)
        {
            for (int mx = 0; mx < mcuWidth; mx++)
            {
                // 处理 4 个 Y 块 + 1 个 Cb 块 + 1 个 Cr 块 (4:2:0 MCU)
                for (int by = 0; by < 2; by++)
                {
                    for (int bx = 0; bx < 2; bx++)
                    {
                        int px = mx * 16 + bx * 8;
                        int py = my * 16 + by * 8;
                        var block = ExtractBlock(yPlane, px, py, width, height);
                        DctTransform(block);
                        Quantize(block, yQuant);
                        prevDcY = EncodeBlock(bits, block, prevDcY, dcYHuff, acYHuff);
                    }
                }

                // Cb
                {
                    int px = mx * 16;
                    int py = my * 16;
                    var block = ExtractBlock(cbPlane, px, py, width / 2, height / 2);
                    DctTransform(block);
                    Quantize(block, cQuant);
                    prevDcCb = EncodeBlock(bits, block, prevDcCb, dcCHuff, acCHuff);
                }

                // Cr
                {
                    int px = mx * 16;
                    int py = my * 16;
                    var block = ExtractBlock(crPlane, px, py, width / 2, height / 2);
                    DctTransform(block);
                    Quantize(block, cQuant);
                    prevDcCr = EncodeBlock(bits, block, prevDcCr, dcCHuff, acCHuff);
                }
            }
        }

        bits.Flush();
    }

    // === RGB→YCbCr 提取 + 4:2:0 子采样 ===
    private static (float[,] y, float[,] cb, float[,] cr) ExtractYCbCr(byte[] rgba, int w, int h)
    {
        var y = new float[h, w];
        var cb = new float[h / 2, w / 2];
        var cr = new float[h / 2, w / 2];

        for (int py = 0; py < h; py++)
        {
            for (int px = 0; px < w; px++)
            {
                int idx = (py * w + px) * 4;
                float r = rgba[idx];
                float g = rgba[idx + 1];
                float b = rgba[idx + 2];

                // RGB→YCbCr (JPEG 标准转换，0-255 范围)
                y[py, px] = 0.299f * r + 0.587f * g + 0.114f * b;
            }
        }

        // 4:2:0 子采样 Cb/Cr (2x2 平均)
        for (int py = 0; py < h / 2; py++)
        {
            for (int px = 0; px < w / 2; px++)
            {
                int baseIdx = (py * 2 * w + px * 2) * 4;

                float r = (rgba[baseIdx] + rgba[baseIdx + 4] +
                           rgba[baseIdx + w * 4] + rgba[baseIdx + w * 4 + 4]) / 4f;
                float g = (rgba[baseIdx + 1] + rgba[baseIdx + 5] +
                           rgba[baseIdx + w * 4 + 1] + rgba[baseIdx + w * 4 + 5]) / 4f;
                float b = (rgba[baseIdx + 2] + rgba[baseIdx + 6] +
                           rgba[baseIdx + w * 4 + 2] + rgba[baseIdx + w * 4 + 6]) / 4f;

                cb[py, px] = -0.168736f * r - 0.331264f * g + 0.5f * b + 128f;
                cr[py, px] = 0.5f * r - 0.418688f * g - 0.081312f * b + 128f;
            }
        }

        // 单独计算 Cb/Cr (避免重复遍历)
        for (int py = 0; py < h / 2; py++)
        {
            for (int px = 0; px < w / 2; px++)
            {
                int baseIdx = (py * 2 * w + px * 2) * 4;
                float r = (rgba[baseIdx] + rgba[baseIdx + 4] + rgba[baseIdx + w * 4] + rgba[baseIdx + w * 4 + 4]) / 4f;
                float g = (rgba[baseIdx + 1] + rgba[baseIdx + 5] + rgba[baseIdx + w * 4 + 1] + rgba[baseIdx + w * 4 + 5]) / 4f;
                float b = (rgba[baseIdx + 2] + rgba[baseIdx + 6] + rgba[baseIdx + w * 4 + 2] + rgba[baseIdx + w * 4 + 6]) / 4f;
                cb[py, px] = -0.168736f * r - 0.331264f * g + 0.5f * b + 128f;
                cr[py, px] = 0.5f * r - 0.418688f * g - 0.081312f * b + 128f;
            }
        }

        return (y, cb, cr);
    }

    // === 从平面提取 8×8 块 ===
    private static float[] ExtractBlock(float[,] plane, int startX, int startY, int planeW, int planeH)
    {
        var block = new float[64];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                int px = Math.Min(startX + x, planeW - 1);
                int py = Math.Min(startY + y, planeH - 1);
                block[y * 8 + x] = plane[py, px] - 128f; // 中心化
            }
        }
        return block;
    }

    // === 8×8 DCT (类型 II) ===
    private static void DctTransform(float[] block)
    {
        var temp = new float[64];

        // 先行后列
        for (int i = 0; i < 8; i++)
        {
            int row = i * 8;
            for (int k = 0; k < 8; k++)
            {
                float sum = 0;
                for (int n = 0; n < 8; n++)
                    sum += block[row + n] * CosTable[k * 8 + n];
                temp[row + k] = sum;
            }
        }

        for (int j = 0; j < 8; j++)
        {
            for (int k = 0; k < 8; k++)
            {
                float sum = 0;
                for (int n = 0; n < 8; n++)
                    sum += temp[n * 8 + j] * CosTable[k * 8 + n];
                block[k * 8 + j] = sum;
            }
        }
    }

    // 预先计算的 cos((2x+1)*u*PI/16) / 2 值
    private static readonly float[] CosTable = BuildCosTable();

    private static float[] BuildCosTable()
    {
        var table = new float[64];
        for (int u = 0; u < 8; u++)
        {
            float cu = u == 0 ? 0.35355339f : 0.5f; // 1/sqrt(8) when u=0, sqrt(2/8) when u>0
            for (int x = 0; x < 8; x++)
                table[u * 8 + x] = cu * MathF.Cos((2f * x + 1f) * u * MathF.PI / 16f);
        }
        return table;
    }

    // === 量化 ===
    private static void Quantize(float[] block, int[] quant)
    {
        for (int i = 0; i < 64; i++)
            block[i] = MathF.Round(block[i] / quant[i]);
    }

    // === Zigzag + Huffman 编码 ===
    private static int EncodeBlock(BitWriter bits, float[] block, int prevDc,
        HuffmanEncoder dcHuff, HuffmanEncoder acHuff)
    {
        // DC 差值编码
        int dcVal = (int)block[0];
        int diff = dcVal - prevDc;
        int dcCategory = CategoryOf(diff);
        bits.WriteBits(dcHuff.Encode(dcCategory), dcHuff.BitLength(dcCategory));
        if (diff != 0)
            bits.WriteBits(diff < 0 ? diff - 1 : diff, dcCategory);

        // AC 游程编码
        int runLength = 0;
        for (int i = 1; i < 64; i++)
        {
            int val = (int)block[ZigzagOrder[i]];
            if (val == 0)
            {
                runLength++;
                if (runLength == 16)
                {
                    // ZRL
                    bits.WriteBits(acHuff.Encode(0xF0), acHuff.BitLength(0xF0));
                    runLength = 0;
                }
            }
            else
            {
                while (runLength >= 16)
                {
                    bits.WriteBits(acHuff.Encode(0xF0), acHuff.BitLength(0xF0));
                    runLength -= 16;
                }

                int category = CategoryOf(val);
                int symbol = (runLength << 4) | category;
                bits.WriteBits(acHuff.Encode(symbol), acHuff.BitLength(symbol));
                bits.WriteBits(val < 0 ? val - 1 : val, category);
                runLength = 0;
            }
        }

        // EOB
        if (runLength > 0)
            bits.WriteBits(acHuff.Encode(0x00), acHuff.BitLength(0x00));

        return dcVal;
    }

    private static int CategoryOf(int val)
    {
        if (val == 0) return 0;
        int abs = Math.Abs(val);
        int cat = 0;
        while (abs > 0) { cat++; abs >>= 1; }
        return cat;
    }

    // === Huffman 编码器 ===
    private sealed class HuffmanEncoder
    {
        private readonly int[] _codes;
        private readonly int[] _sizes;

        public HuffmanEncoder(byte[] bits, byte[] values)
        {
            _codes = new int[256];
            _sizes = new int[256];
            int code = 0;
            int vi = 0;
            for (int i = 0; i < 16; i++)
            {
                for (int j = 0; j < bits[i]; j++)
                {
                    int symbol = values[vi++] & 0xFF;
                    _codes[symbol] = code;
                    _sizes[symbol] = i + 1;
                    code++;
                }
                code <<= 1;
            }
        }

        public int Encode(int symbol) => _codes[symbol];
        public int BitLength(int symbol) => _sizes[symbol];
    }

    // === 位写入器 ===
    private sealed class BitWriter
    {
        private readonly JpegWriter _w;
        private int _buffer;
        private int _bitCount;

        public BitWriter(JpegWriter w) => _w = w;

        public void WriteBits(int value, int numBits)
        {
            for (int i = numBits - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((value >> i) & 1);
                _bitCount++;
                if (_bitCount == 8)
                {
                    if (_buffer == 0xFF)
                        _w.WriteByte(0xFF); // 字节填充
                    _w.WriteByte((byte)_buffer);
                    _buffer = 0;
                    _bitCount = 0;
                }
            }
        }

        public void Flush()
        {
            if (_bitCount > 0)
            {
                _buffer <<= (8 - _bitCount);
                // 填充 1-bits
                _buffer |= (1 << (8 - _bitCount)) - 1;
                _w.WriteByte((byte)_buffer);
            }
        }
    }

    // === JPEG Writer (thin wrapper over MemoryStream) ===
    private sealed class JpegWriter
    {
        private readonly MemoryStream _ms;

        public JpegWriter(MemoryStream ms) => _ms = ms;

        public void WriteMarker(byte marker)
        {
            _ms.WriteByte(0xFF);
            _ms.WriteByte(marker);
        }

        public void WriteByte(byte value) => _ms.WriteByte(value);
        public void WriteBytes(byte[] data) => _ms.Write(data, 0, data.Length);

        public void WriteUInt16(ushort value)
        {
            _ms.WriteByte((byte)(value >> 8));
            _ms.WriteByte((byte)(value & 0xFF));
        }
    }
}
