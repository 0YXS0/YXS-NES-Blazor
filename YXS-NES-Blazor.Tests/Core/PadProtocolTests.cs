using VirtualNes.Core;
using YXS_NES_Blazor.Tests.TestInfrastructure;
using NesCore = VirtualNes.Core.NES;

namespace YXS_NES_Blazor.Tests.Core;

/// <summary>
/// 对应 v3.0 §7：PAD 串行协议——P1–P4 按钮位图、方向互斥、SetFourPlayer 开关
/// 与关闭四人模式后 P3/P4 不进入串行数据。
/// 使用测试生成 ROM 直接构造 NES，经 internal Write/Read 走真实 $4016/$4017 协议。
/// 依赖 Core 静态 Supporter/Debuger，进入 NesCore 串行集合。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class PadProtocolTests : IDisposable
{
    private readonly NesCore _nes;

    public PadProtocolTests(NesCoreFixture fixture)
    {
        // battery=false：避免 NES.Dispose 触发 SRAM 保存干扰其他用例的记录断言
        var romPath = fixture.WriteRomFile(
            TestRomFactory.BuildNrom(batteryBacked: false),
            $"pad-{Guid.NewGuid():N}.nes");
        _nes = new NesCore(romPath);
    }

    public void Dispose() => _nes.Dispose();

    /// <summary>注入输入并模拟一次锁存（Sync → VSync → $4016 写 1/0 strobe）</summary>
    private void LatchInput(ControllerState state)
    {
        _nes.pad.Sync(state);
        _nes.pad.VSync();
        _nes.pad.Write(0x4016, 0x01);
        _nes.pad.Write(0x4016, 0x00);
    }

    /// <summary>连续读取 <paramref name="count"/> 次，提取指定位（0 起）序列</summary>
    private byte[] ReadSerialBits(ushort addr, int count, int bit)
    {
        var bits = new byte[count];
        for (int i = 0; i < count; i++)
        {
            bits[i] = (byte)((_nes.pad.Read(addr) >> bit) & 0x01);
        }
        return bits;
    }

    private static ControllerState StateFor(int player, EnumButtonType buttons)
    {
        var state = new ControllerState();
        uint flags = (uint)buttons;
        switch (player)
        {
            case 0: state.raw0 = flags; break;
            case 1: state.raw1 = flags; break;
            case 2: state.raw2 = flags; break;
            case 3: state.raw3 = flags; break;
        }
        state.valid = true;
        return state;
    }

    // === P1–P4 按钮位图（标准手柄序：A,B,SELECT,START,UP,DOWN,LEFT,RIGHT）===

    [Theory]
    [InlineData(EnumButtonType.A, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(EnumButtonType.B, new byte[] { 0, 1, 0, 0, 0, 0, 0, 0 })]
    [InlineData(EnumButtonType.SELECT, new byte[] { 0, 0, 1, 0, 0, 0, 0, 0 })]
    [InlineData(EnumButtonType.START, new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 })]
    [InlineData(EnumButtonType.UP, new byte[] { 0, 0, 0, 0, 1, 0, 0, 0 })]
    [InlineData(EnumButtonType.DOWN, new byte[] { 0, 0, 0, 0, 0, 1, 0, 0 })]
    [InlineData(EnumButtonType.LEFT, new byte[] { 0, 0, 0, 0, 0, 0, 1, 0 })]
    [InlineData(EnumButtonType.RIGHT, new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 })]
    [InlineData(EnumButtonType.A | EnumButtonType.UP, new byte[] { 1, 0, 0, 0, 1, 0, 0, 0 })]
    public void Player1_SerialBits_MatchStandardPadOrder(EnumButtonType buttons, byte[] expected)
    {
        LatchInput(StateFor(0, buttons));

        Assert.Equal(expected, ReadSerialBits(0x4016, 8, bit: 0));
    }

    [Fact]
    public void Player2_SerialBits_ReadFrom4017()
    {
        LatchInput(StateFor(1, EnumButtonType.B | EnumButtonType.START));

        Assert.Equal(new byte[] { 0, 1, 0, 1, 0, 0, 0, 0 }, ReadSerialBits(0x4017, 8, bit: 0));
    }

    [Fact]
    public void Player3_SerialBits_ReadFrom4016_Bit1()
    {
        LatchInput(StateFor(2, EnumButtonType.A));

        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, ReadSerialBits(0x4016, 8, bit: 1));
    }

    [Fact]
    public void Player4_SerialBits_ReadFrom4017_Bit1()
    {
        LatchInput(StateFor(3, EnumButtonType.RIGHT));

        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, ReadSerialBits(0x4017, 8, bit: 1));
    }

    // === 方向互斥 ===

    [Fact]
    public void LeftAndRightPressed_AreMutuallyCancelled()
    {
        LatchInput(StateFor(0, EnumButtonType.LEFT | EnumButtonType.RIGHT | EnumButtonType.A));

        // LEFT(第 7 位)/RIGHT(第 8 位) 同时按下 → 两位都清零；A 不受影响
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, ReadSerialBits(0x4016, 8, bit: 0));
    }

    [Fact]
    public void UpAndDownPressed_AreBothKept()
    {
        // 锁定现状：UP/DOWN 互斥逻辑在移植源中被注释禁用，两位同时保留
        LatchInput(StateFor(0, EnumButtonType.UP | EnumButtonType.DOWN));

        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 1, 0, 0 }, ReadSerialBits(0x4016, 8, bit: 0));
    }

    // === 四人模式 ===

    [Fact]
    public void FourPlayerEnabled_SerialStream_ContainsP3DataAndAdapterSignature()
    {
        _nes.pad.SetFourPlayer(true);
        var state = StateFor(0, EnumButtonType.A);
        state.raw2 = (uint)EnumButtonType.START; // P3
        LatchInput(state);

        // NES 四人适配器：pad1bit = P1(8bit) | P3(8bit)<<8 | 0x00080000 签名
        Assert.Equal(0x00080801u, _nes.pad.pad1bit);

        var bits = ReadSerialBits(0x4016, 24, bit: 0);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, bits[..8]);     // P1: A
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 }, bits[8..16]);   // P3: START
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 }, bits[16..24]);  // 适配器签名 0x08
    }

    [Fact]
    public void FourPlayerEnabled_SecondPort_ContainsP4DataAndSignature()
    {
        _nes.pad.SetFourPlayer(true);
        var state = StateFor(1, EnumButtonType.B);
        state.raw3 = (uint)EnumButtonType.A; // P4
        LatchInput(state);

        // pad2bit = P2(8bit) | P4(8bit)<<8 | 0x00040000 签名
        Assert.Equal(0x00040102u, _nes.pad.pad2bit);
    }

    [Fact]
    public void FourPlayerDisabled_P3P4_DoNotAffectSerialData()
    {
        _nes.pad.SetFourPlayer(false);
        var state = StateFor(0, EnumButtonType.A);
        state.raw2 = 0xFF; // P3 全按下
        state.raw3 = 0xFF; // P4 全按下
        LatchInput(state);

        // Famicom 单口模式：pad1bit 仅含 P1 的 8 位，P3/P4 不混入
        Assert.Equal(0x00000001u, _nes.pad.pad1bit);
        Assert.Equal(0x00000000u, _nes.pad.pad2bit);

        var bits = ReadSerialBits(0x4016, 16, bit: 0);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, bits[..8]);          // P1: A
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 }, bits[8..16]);        // 第 9–16 位无 P3 数据
    }

    [Fact]
    public void FourPlayerToggle_TakesEffectOnNextLatch()
    {
        var state = StateFor(0, EnumButtonType.A);
        state.raw2 = (uint)EnumButtonType.A;

        _nes.pad.SetFourPlayer(false);
        LatchInput(state);
        Assert.Equal(0x00000001u, _nes.pad.pad1bit);

        _nes.pad.SetFourPlayer(true);
        LatchInput(state);
        Assert.Equal(0x00080101u, _nes.pad.pad1bit);
    }

    // === MIC（Famicom P2 麦克风）===

    [Fact]
    public void MicButton_OnPlayer2_AppearsInPort4016Bit2()
    {
        LatchInput(StateFor(1, EnumButtonType.MIC));

        Assert.Equal(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1 }, ReadSerialBits(0x4016, 8, bit: 2));
    }
}
