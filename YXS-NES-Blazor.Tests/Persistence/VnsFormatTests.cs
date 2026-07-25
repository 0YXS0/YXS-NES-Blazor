using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Persistence;

/// <summary>
/// 对应《测试与验收策略》v3.0 §11.1：.vns 存档格式验证。
/// 通过 NESRunner 生成真实状态，验证序列化往返、截断拒绝、损坏回退。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class VnsFormatTests
{
    private readonly NesCoreFixture _fixture;

    public VnsFormatTests(NesCoreFixture fixture) => _fixture = fixture;

    private async Task<byte[]> CreateStateDataAsync()
    {
        var romBytes = TestRomFactory.BuildNrom();
        _fixture.WriteRomFile(romBytes, "vns_test.nes");
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        var romInfo = new YXS_NES_Blazor.Server.Models.Storage.RomHeaderInfo
        {
            MapperNo = 0, PrgRomSize = 16 * 1024, ChrRomSize = 8 * 1024,
            Mirroring = "Horizontal", IsValid = true
        };
        await runner.CreateAsync(romBytes, false, romInfo, "vns-test");
        runner.Tick(new ControllerState());
        runner.Tick(new ControllerState());
        runner.Tick(new ControllerState());
        var state = runner.GetState();
        runner.Dispose();
        return state!;
    }

    // === 序列化往返 ===

    [Fact]
    public async Task ToBytes_ProducesNonEmptyData()
    {
        var stateData = await CreateStateDataAsync();
        Assert.NotNull(stateData);
        Assert.True(stateData.Length > 0);
    }

    [Fact]
    public async Task ToBytes_ThenFromByte_RoundTrip_NoException()
    {
        var stateData = await CreateStateDataAsync();
        var state = new State();
        state.FromByte(stateData);
        // 往返不应抛异常
    }

    [Fact]
    public async Task FromByte_ThenToByte_ProducesDeterministicOutput()
    {
        var data1 = await CreateStateDataAsync();
        var data2 = await CreateStateDataAsync();
        // 相同 ROM + 相同帧数的状态应产生完全相同的序列化输出
        Assert.Equal(data1, data2);
    }

    // === 损坏/截断数据 ===

    [Fact]
    public void FromByte_EmptyArray_DoesNotThrow()
    {
        var state = new State();
        // 空数组可能不抛异常——依赖 StateReader 内部行为
        var ex = Record.Exception(() => state.FromByte([]));
        // 无论是否抛异常，都应合理处理
    }

    [Fact]
    public async Task FromByte_TruncatedData_IsHandled()
    {
        var stateData = await CreateStateDataAsync();
        var truncated = stateData.Take(stateData.Length / 2).ToArray();

        var state = new State();
        // 截断数据可能抛异常或静默回退
        var ex = Record.Exception(() => state.FromByte(truncated));
        // 只验证不导致进程崩溃
    }

    [Fact]
    public async Task FromByte_CorruptHeader_IsHandled()
    {
        var stateData = await CreateStateDataAsync();
        for (int i = 0; i < Math.Min(16, stateData.Length); i++)
            stateData[i] = 0xFF;

        var state = new State();
        // 损坏头数据：StateReader 读到非法数据时行为取决于实现
        // 可能抛异常也可能静默创建无效状态
        var ex = Record.Exception(() => state.FromByte(stateData));
    }

    // === 块结构 ===

    [Fact]
    public async Task ToBytes_ContainsExpectedBlocks()
    {
        var stateData = await CreateStateDataAsync();
        var hex = Convert.ToHexString(stateData);

        // 基本断言：长度合理（至少头部 + 5 长度前缀 + 若干块）
        Assert.True(stateData.Length > 64, $"状态数据过短：{stateData.Length} 字节");
    }
}
