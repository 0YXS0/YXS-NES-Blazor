using YXS_NES_Blazor.Server.Models.Storage;

namespace YXS_NES_Blazor.Server.Utilities;

/// <summary>
/// ROM 文件解析工具。
/// 解析 iNES/FDS/NSF ROM 头部信息，不创建 NES 实例。
/// 供 RomStorageService 上传校验和 Library 页面预览使用。
/// </summary>
public static class RomParser
{
    // === 常量 ===

    /// <summary>iNES 头部大小（字节）</summary>
    public const int INES_HEADER_SIZE = 16;

    /// <summary>NSF 头部大小（字节）</summary>
    public const int NSF_HEADER_SIZE = 128;

    /// <summary>NES ROM 标识 "NES\x1A"</summary>
    private static readonly byte[] INES_MAGIC = [0x4E, 0x45, 0x53, 0x1A];

    /// <summary>FDS ROM 标识 "FDS\x1A"</summary>
    private static readonly byte[] FDS_MAGIC = [0x46, 0x44, 0x53, 0x1A];

    /// <summary>NSF ROM 标识 "NESM"</summary>
    private static readonly byte[] NSF_MAGIC = [0x4E, 0x45, 0x53, 0x4D];

    // === CRC32 查找表 ===

    private static readonly uint[] Crc32Table = GenerateCrc32Table();

    // === 公共方法 ===

    /// <summary>
    /// 解析 ROM 文件头部信息。
    /// 自动检测 iNES、FDS、NSF 三种格式。
    /// </summary>
    /// <param name="romBytes">ROM 文件全部字节</param>
    /// <returns>ROM 头部信息。<see cref="RomHeaderInfo.IsValid"/> 为 false 表示格式不支持或数据不足。</returns>
    public static RomHeaderInfo ParseHeader(byte[] romBytes)
    {
        var info = new RomHeaderInfo();

        if (romBytes == null || romBytes.Length < 16)
        {
            info.IsValid = false;
            return info;
        }

        var magic = romBytes.AsSpan(0, 4);

        if (magic.SequenceEqual(INES_MAGIC))
        {
            ParseINESHeader(romBytes, info);
        }
        else if (magic.SequenceEqual(FDS_MAGIC))
        {
            ParseFDSHeader(romBytes, info);
        }
        else if (romBytes.Length >= NSF_HEADER_SIZE && romBytes.AsSpan(0, 4).SequenceEqual(NSF_MAGIC))
        {
            ParseNSFHeader(romBytes, info);
        }
        else
        {
            info.IsValid = false;
        }

        return info;
    }

    /// <summary>
    /// 计算 CRC32 校验值（IEEE 802.3 标准多项式 0xEDB88320）。
    /// </summary>
    /// <param name="data">数据数组</param>
    /// <param name="offset">起始偏移</param>
    /// <param name="length">计算长度</param>
    /// <returns>CRC32 校验值</returns>
    public static uint ComputeCRC32(byte[] data, int offset, int length)
    {
        uint crc = 0xFFFFFFFF;
        int end = Math.Min(offset + length, data.Length);
        for (int i = offset; i < end; i++)
        {
            crc = (crc >> 8) ^ Crc32Table[(crc ^ data[i]) & 0xFF];
        }
        return crc ^ 0xFFFFFFFF;
    }

    /// <summary>
    /// 根据 ROM 文件名检测视频制式（区域）。
    /// </summary>
    /// <param name="fileName">ROM 文件名</param>
    /// <returns>"NTSC" 或 "PAL"</returns>
    /// <remarks>
    /// 检测规则：
    /// <list type="bullet">
    ///   <item>文件名含 "(E)"、"Europe"、"PAL"（不区分大小写）→ PAL</item>
    ///   <item>其余情况 → NTSC</item>
    /// </list>
    /// 此检测不保证 100% 准确，部分 ROM 的制式信息嵌在 iNES 2.0 头中。
    /// </remarks>
    public static string DetectRegion(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return "NTSC";

        var upper = fileName!.ToUpperInvariant();

        if (upper.Contains("(E)") ||
            upper.Contains("(EUROPE)") ||
            upper.Contains("(PAL)"))
        {
            return "PAL";
        }

        // 一些欧洲 ROM 也使用 "(E)" 以外的标记
        if (upper.Contains("EUROPE"))
            return "PAL";

        return "NTSC";
    }

    // === 私有方法 ===

    /// <summary>
    /// 解析 iNES 格式头部（16 字节）。
    /// </summary>
    private static void ParseINESHeader(byte[] romBytes, RomHeaderInfo info)
    {
        info.IsValid = true;
        info.IsFDS = false;
        info.IsNSF = false;

        byte prgPages = romBytes[4];
        byte chrPages = romBytes[5];
        byte control1 = romBytes[6];
        byte control2 = romBytes[7];

        // Mapper 编号：control1 高 4 位 | control2 高 4 位
        info.MapperNo = (control1 >> 4) | (control2 & 0xF0);

        // ROM 大小（KB）
        // PRG 页：每页 16KB（0x4000）
        // CHR 页：每页 8KB（0x2000）
        info.PrgRomSize = prgPages * 16;
        info.ChrRomSize = chrPages * 8;

        // 特性标志位
        info.HasSRAM = (control1 & 0x02) != 0;
        info.HasTrainer = (control1 & 0x04) != 0;
        info.IsVsUnisystem = (control2 & 0x01) != 0;

        // 镜像模式
        // bit3 = FourScreen > bit0 = Vertical > 默认 Horizontal
        if ((control1 & 0x08) != 0)
            info.Mirroring = "FourScreen";
        else if ((control1 & 0x01) != 0)
            info.Mirroring = "Vertical";
        else
            info.Mirroring = "Horizontal";

        // CRC32：计算 PRG 数据（跳过头部和可选的 512 字节 Trainer）
        int trainerOffset = info.HasTrainer ? 512 : 0;
        int prgSize = prgPages * 16384; // 16KB per page
        int dataOffset = INES_HEADER_SIZE + trainerOffset;
        if (dataOffset + prgSize <= romBytes.Length)
        {
            info.CRC32 = ComputeCRC32(romBytes, dataOffset, prgSize);
        }

        // iNES 1.0 头不含游戏名，由调用方从文件名提取
        info.GameName = null;
        info.Region = "NTSC";
    }

    /// <summary>
    /// 解析 FDS（磁碟机）格式头部。
    /// FDS 的 magic 是 "FDS\x1A"，磁盘数存储在 PRG_PAGE_SIZE 位置。
    /// </summary>
    private static void ParseFDSHeader(byte[] romBytes, RomHeaderInfo info)
    {
        info.IsValid = true;
        info.IsFDS = true;
        info.IsNSF = false;

        byte diskCount = romBytes[4]; // PRG_PAGE_SIZE 位置存储磁盘数

        // FDS 固定使用 Mapper 20
        info.MapperNo = 20;

        // 每个磁盘面约 65500 字节，以 4 页（64KB）为单位存储
        info.PrgRomSize = diskCount * 4 * 16; // diskCount × 4 pages × 16KB
        info.ChrRomSize = 0;

        info.HasSRAM = false;
        info.HasTrainer = false;
        info.IsVsUnisystem = false;
        info.Mirroring = "Vertical"; // FDS 默认垂直镜像

        // CRC32：头部后的所有数据
        if (INES_HEADER_SIZE < romBytes.Length)
        {
            info.CRC32 = ComputeCRC32(romBytes, INES_HEADER_SIZE,
                romBytes.Length - INES_HEADER_SIZE);
        }

        info.GameName = null;
        info.Region = "NTSC";
    }

    /// <summary>
    /// 解析 NSF（任天堂声音格式）头部（128 字节）。
    /// </summary>
    private static void ParseNSFHeader(byte[] romBytes, RomHeaderInfo info)
    {
        info.IsValid = true;
        info.IsFDS = false;
        info.IsNSF = true;

        // NSF 使用私有 Mapper（0x0100）
        info.MapperNo = 0x0100;
        info.ChrRomSize = 0;

        // PRG 大小 = 文件大小 - NSF 头大小，向上取整到 4KB 边界
        int nsfDataSize = romBytes.Length - NSF_HEADER_SIZE;
        nsfDataSize = (nsfDataSize + 0x0FFF) & ~0x0FFF;
        info.PrgRomSize = nsfDataSize / 1024; // 转换为 KB

        info.HasSRAM = false;
        info.HasTrainer = false;
        info.IsVsUnisystem = false;
        info.Mirroring = "Horizontal";

        // CRC32：NSF 头部后的音乐数据
        if (NSF_HEADER_SIZE < romBytes.Length)
        {
            info.CRC32 = ComputeCRC32(romBytes, NSF_HEADER_SIZE,
                romBytes.Length - NSF_HEADER_SIZE);
        }

        // NSF 头部包含元数据
        // 偏移 0x0E：歌曲名（32 字节）
        // 偏移 0x2E：艺术家（32 字节）
        // 偏移 0x4E：版权信息（32 字节）
        info.GameName = ReadNullTerminatedAscii(romBytes, 0x0E, 32);
        info.Region = "NTSC";
    }

    /// <summary>
    /// 读取以 null（0x00）结尾的 ASCII 字符串。
    /// </summary>
    /// <param name="data">数据数组</param>
    /// <param name="offset">起始偏移</param>
    /// <param name="maxLength">最大读取长度</param>
    /// <returns>解码后的字符串，若无有效字符则返回 null</returns>
    private static string? ReadNullTerminatedAscii(byte[] data, int offset, int maxLength)
    {
        int end = offset;
        while (end < offset + maxLength && end < data.Length && data[end] != 0)
            end++;

        if (end == offset)
            return null;

        return System.Text.Encoding.ASCII.GetString(data, offset, end - offset).Trim();
    }

    /// <summary>
    /// 生成 CRC32 查找表（多项式 0xEDB88320）。
    /// </summary>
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
}
