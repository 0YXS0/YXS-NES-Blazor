using System.Security.Cryptography;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 确定性 iNES Mapper 0 (NROM) 测试 ROM 生成器。
/// </summary>
/// <remarks>
/// <para><b>生成规则：</b>16 字节 iNES 头（"NES\x1A"，PRG=1×16KiB，CHR=1×8KiB，Mapper 0，
/// 水平镜像，可选电池位）+ 16KiB PRG + 8KiB CHR（全 0 图案，tile 0 → 调色板背景色）。
/// PRG 程序装载于 $C000（16K NROM 同时镜像到 $8000）：
/// SEI/CLD/初始化栈 → 关闭 NMI 与渲染 → 写调色板 $3F00=背景色 → VRAM 地址复位 →
/// 开启背景渲染（$2001=$0A）→ 向 $6000 写 SRAM 标记 → 死循环；NMI/IRQ 向量指向 RTI。
/// Reset=$C000，NMI=IRQ=$C031。</para>
/// <para><b>用途：</b>为 NESRunner / NESHostService / PAD / APU 测试提供不依赖 NesFile、
/// 用户 ROM 或网络资源的合法确定性输入；背景色参数使帧缓冲产生可锁定的非黑 CRC，
/// SRAM 标记参数使电池存档路径可按用户/实例区分。</para>
/// <para><b>期望 SHA-256：</b>默认参数输出锁定为 <see cref="DefaultRomSha256"/>，
/// 由 <c>TestRomFactoryTests</c> 断言，防止生成器输出漂移导致黄金值失效。</para>
/// </remarks>
internal static class TestRomFactory
{
    internal const int HeaderSize = 16;
    internal const int PrgSize = 16 * 1024;
    internal const int ChrSize = 8 * 1024;
    internal const int TotalSize = HeaderSize + PrgSize + ChrSize;

    /// <summary>默认背景色（NES 调色板索引 $21，天蓝）</summary>
    internal const byte DefaultBackgroundColor = 0x21;

    /// <summary>默认 SRAM 标记字节（程序写入 $6000 的首字节）</summary>
    internal const byte DefaultSramMarker = 0x42;

    /// <summary>默认参数（bg=$21, marker=$42, battery=true）生成 ROM 的 SHA-256 黄金值</summary>
    internal const string DefaultRomSha256 =
        "EE12E2F6ECF90DC515B9BE1DF76815BD913B24E026765AB39B2E7526D3F676B6";

    /// <summary>
    /// 生成合法的 iNES Mapper 0 ROM。相同参数的输出完全确定（无时间/随机依赖）。
    /// </summary>
    /// <param name="backgroundColor">写入调色板 $3F00 的背景色索引（0-63），决定帧缓冲内容</param>
    /// <param name="sramMarker">程序写入 $6000 的标记字节，用于 SRAM 保存路径验证</param>
    /// <param name="batteryBacked">是否声明电池存档（iNES control1 bit1）——SRAM 保存仅在 true 时触发</param>
    internal static byte[] BuildNrom(
        byte backgroundColor = DefaultBackgroundColor,
        byte sramMarker = DefaultSramMarker,
        bool batteryBacked = true)
    {
        var rom = new byte[TotalSize];

        // --- iNES 头（16 字节）---
        rom[0] = (byte)'N';
        rom[1] = (byte)'E';
        rom[2] = (byte)'S';
        rom[3] = 0x1A;
        rom[4] = 1;                                    // PRG 页数（×16KiB）
        rom[5] = 1;                                    // CHR 页数（×8KiB）
        rom[6] = (byte)(batteryBacked ? 0x02 : 0x00);  // 水平镜像 + 可选电池位；Mapper 低半字节 = 0
        rom[7] = 0x00;                                 // Mapper 高半字节 = 0，非 VS/PC10
        // rom[8..15] 保留为 0

        // --- PRG（$C000 起，16K NROM 镜像到 $8000）---
        var code = BuildProgram(backgroundColor, sramMarker);
        Array.Copy(code, 0, rom, HeaderSize, code.Length);

        // 中断向量（PRG 尾部 $FFFA-$FFFF → PRG 偏移 $3FFA-$3FFF）
        rom[HeaderSize + 0x3FFA] = 0x31; // NMI   → $C031 (RTI)
        rom[HeaderSize + 0x3FFB] = 0xC0;
        rom[HeaderSize + 0x3FFC] = 0x00; // Reset → $C000
        rom[HeaderSize + 0x3FFD] = 0xC0;
        rom[HeaderSize + 0x3FFE] = 0x31; // IRQ   → $C031 (RTI)
        rom[HeaderSize + 0x3FFF] = 0xC0;

        // --- CHR：8KiB 全 0（tile 0 全部像素取调色板 $3F00 背景色）---
        return rom;
    }

    /// <summary>
    /// 6502 机器码程序（基址 $C000）。见类注释中的伪代码说明。
    /// </summary>
    private static byte[] BuildProgram(byte backgroundColor, byte sramMarker) =>
    [
        0x78,                   // $C000  SEI
        0xD8,                   //        CLD
        0xA2, 0xFF,             //        LDX #$FF
        0x9A,                   //        TXS
        0xA9, 0x00,             //        LDA #$00
        0x8D, 0x00, 0x20,       //        STA $2000   ; NMI 关闭
        0x8D, 0x01, 0x20,       //        STA $2001   ; 渲染关闭
        0xA9, 0x3F,             //        LDA #$3F
        0x8D, 0x06, 0x20,       //        STA $2006
        0xA9, 0x00,             //        LDA #$00
        0x8D, 0x06, 0x20,       //        STA $2006   ; VRAM 地址 = $3F00
        0xA9, backgroundColor,  //        LDA #背景色
        0x8D, 0x07, 0x20,       //        STA $2007   ; 调色板 $3F00 = 背景色
        0xA9, 0x00,             //        LDA #$00
        0x8D, 0x06, 0x20,       //        STA $2006
        0x8D, 0x06, 0x20,       //        STA $2006   ; VRAM 地址复位 $0000
        0xA9, 0x0A,             //        LDA #$0A
        0x8D, 0x01, 0x20,       //        STA $2001   ; 开启背景渲染（含左 8 列）
        0xA9, sramMarker,       //        LDA #标记
        0x8D, 0x00, 0x60,       //        STA $6000   ; SRAM 标记（电池存档验证用）
        0x4C, 0x2E, 0xC0,       // $C02E  JMP $C02E   ; 死循环
        0x40,                   // $C031  RTI         ; NMI/IRQ 处理
    ];

    /// <summary>计算字节数组的 SHA-256 十六进制串（大写）</summary>
    internal static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
