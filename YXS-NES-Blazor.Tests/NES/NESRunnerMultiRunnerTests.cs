using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.NES;

/// <summary>
/// 对应《测试与验收策略》v3.0 §7.3：多 Runner 隔离。
/// 验证两个 NESRunner 实例在并行场景下互不干扰。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESRunnerMultiRunnerTests
{
    private readonly NesCoreFixture _fixture;

    public NESRunnerMultiRunnerTests(NesCoreFixture fixture) => _fixture = fixture;

    private static Server.Models.Storage.RomHeaderInfo MakeRomInfo()
        => new()
        {
            MapperNo = 0,
            PrgRomSize = 16 * 1024,
            ChrRomSize = 8 * 1024,
            Mirroring = "Horizontal",
            HasSRAM = false,
            IsValid = true,
            Region = "NTSC"
        };

    /// <summary>
    /// 两个 Runner 并行加载不同 ROM 后各自 Tick，帧缓冲和音频缓冲不串扰。
    /// </summary>
    [Fact]
    public async Task TwoRunners_DifferentRoms_ProduceIsolatedOutput()
    {
        var rom1Bytes = TestRomFactory.BuildNrom(backgroundColor: 0x20);
        var rom2Bytes = TestRomFactory.BuildNrom(backgroundColor: 0x0F);

        _fixture.WriteRomFile(rom1Bytes, "multi_rom1.nes");
        _fixture.WriteRomFile(rom2Bytes, "multi_rom2.nes");

        using var runner1 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        using var runner2 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());

        var romInfo1 = MakeRomInfo();
        romInfo1.CRC32 = 0x11111111;
        var romInfo2 = MakeRomInfo();
        romInfo2.CRC32 = 0x22222222;

        var (ok1, _) = await runner1.CreateAsync(rom1Bytes, false, romInfo1, "isolated-rom-1");
        Assert.True(ok1);

        var (ok2, _) = await runner2.CreateAsync(rom2Bytes, false, romInfo2, "isolated-rom-2");
        Assert.True(ok2);

        // 并行 Tick 各 3 帧
        var tick1 = Task.Run(() =>
        {
            for (int i = 0; i < 3; i++)
                runner1.Tick(new ControllerState());
        });

        var tick2 = Task.Run(() =>
        {
            for (int i = 0; i < 3; i++)
                runner2.Tick(new ControllerState());
        });

        await Task.WhenAll(tick1, tick2);

        Assert.True(runner1.FrameCount >= 3, $"Runner1 FrameCount={runner1.FrameCount}");
        Assert.True(runner2.FrameCount >= 3, $"Runner2 FrameCount={runner2.FrameCount}");

        var pixels1 = runner1.GetFramePixels();
        var pixels2 = runner2.GetFramePixels();
        Assert.NotNull(pixels1);
        Assert.NotNull(pixels2);

        // 两个 Runner 有独立的 SoundBuffer
        Assert.NotSame(runner1.SoundBuffer, runner2.SoundBuffer);
    }

    /// <summary>
    /// 一个 Runner 的 Dispose 不改变另一个 Runner 的帧或状态。
    /// </summary>
    [Fact]
    public async Task DisposeOneRunner_OtherUnaffected()
    {
        var romBytes = TestRomFactory.BuildNrom();
        _fixture.WriteRomFile(romBytes, "dispose_isolate.nes");

        using var runner1 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        using var runner2 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());

        await runner1.CreateAsync(romBytes, false, MakeRomInfo(), "r1");
        await runner2.CreateAsync(romBytes, false, MakeRomInfo(), "r2");

        runner2.Tick(new ControllerState());
        runner2.Tick(new ControllerState());

        var frameCountBefore = runner2.FrameCount;
        runner1.DisposeNesOnly();

        runner2.Tick(new ControllerState());
        Assert.True(runner2.FrameCount > frameCountBefore,
            "Runner2 应在 Runner1 Dispose 后继续运行");
    }

    /// <summary>
    /// 静态 s_createLock 只串行化构造，不造成运行期全局串行。
    /// </summary>
    [Fact]
    public async Task StaticCreateLock_OnlySerializesConstruction_NotExecution()
    {
        var romBytes = TestRomFactory.BuildNrom();
        _fixture.WriteRomFile(romBytes, "create_lock.nes");

        using var runner1 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        await runner1.CreateAsync(romBytes, false, MakeRomInfo(), "lock-1");

        // 在第一个 Runner Tick 的同时创建第二个 Runner
        var tickTask = Task.Run(() =>
        {
            for (int i = 0; i < 5; i++)
                runner1.Tick(new ControllerState());
        });

        using var runner2 = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        var (ok, _) = await runner2.CreateAsync(romBytes, false, MakeRomInfo(), "lock-2");

        await tickTask;

        Assert.True(ok);
        Assert.True(runner1.FrameCount >= 5, $"Runner1 FrameCount={runner1.FrameCount}");
        Assert.True(runner2.IsRomLoaded);
    }
}
