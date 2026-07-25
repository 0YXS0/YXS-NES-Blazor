using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.NES;

/// <summary>
/// 对应《测试与验收策略》v3.0 §7.2：Runner 生命周期扩展。
/// 补充现有 <see cref="NESRunnerLifecycleTests"/> 未覆盖的：
/// Tick/Dispose 竞争、锁超时、OnFrameReady 订阅者异常守卫、
/// GetFramePixels 深拷贝独立性。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESRunnerLifecycleExtendedTests
{
    private readonly NesCoreFixture _fixture;

    public NESRunnerLifecycleExtendedTests(NesCoreFixture fixture) => _fixture = fixture;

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

    private async Task<NESRunner> CreateRunnerAsync(string romId = "lifecycle-ext")
    {
        var romBytes = TestRomFactory.BuildNrom();
        _fixture.WriteRomFile(romBytes, $"{romId}.nes");

        var runner = new NESRunner(NullLogger<NESRunner>.Instance, new FakeSupporter());
        var (ok, _) = await runner.CreateAsync(romBytes, false, MakeRomInfo(), romId);
        Assert.True(ok);
        return runner;
    }

    // === Tick / Dispose 竞争 ===

    /// <summary>
    /// Tick 与 Dispose 并发时不应抛出未处理异常，且 Dispose 最终完成释放。
    /// </summary>
    [Fact]
    public async Task Concurrent_TickAndDispose_CompletesWithoutUnhandledException()
    {
        var runner = await CreateRunnerAsync("tick-dispose");

        var cts = new CancellationTokenSource();
        var tickTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { runner.Tick(new ControllerState()); }
                catch (ObjectDisposedException) { break; }
            }
        });

        await Task.Delay(10);
        cts.Cancel();

        // Dispose 应等待锁（最多 3s）并完成
        runner.Dispose();
        await tickTask;

        Assert.False(runner.IsRomLoaded);
    }

    // === OnFrameReady 订阅者异常 ===

    /// <summary>
    /// OnFrameReady 订阅者抛出异常后，后续 Tick 仍正常触发事件。
    /// </summary>
    [Fact]
    public async Task OnFrameReady_SubscriberThrows_SubsequentTicksStillFire()
    {
        var runner = await CreateRunnerAsync("frame-event");
        int callCount = 0;
        int throwCount = 0;

        void Handler(byte[] frame)
        {
            callCount++;
            if (throwCount == 0)
            {
                throwCount++;
                throw new InvalidOperationException("模拟订阅者崩溃");
            }
        }

        runner.OnFrameReady += Handler;
        try
        {
            runner.Tick(new ControllerState());
            runner.Tick(new ControllerState());

            Assert.True(callCount >= 2,
                $"OnFrameReady 应在异常后继续触发，实际调用 {callCount} 次");
        }
        finally
        {
            runner.OnFrameReady -= Handler;
        }
    }

    // === GetFramePixels 深拷贝 ===

    /// <summary>
    /// GetFramePixels 返回独立副本，修改不影响 Runner 内部帧缓冲。
    /// </summary>
    [Fact]
    public async Task GetFramePixels_ReturnsDeepCopy()
    {
        var runner = await CreateRunnerAsync("deepcopy");
        runner.Tick(new ControllerState());

        var first = runner.GetFramePixels();
        var second = runner.GetFramePixels();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);

        // 修改返回的副本不影响内部缓冲
        if (first!.Length > 0)
        {
            first[0] = 0xFF;

            var third = runner.GetFramePixels();
            Assert.NotNull(third);
            if (third!.Length > 0)
                Assert.NotEqual(0xFF, third[0]);
        }
    }

    // === 释放后所有公开操作安全 ===

    [Fact]
    public async Task Tick_AfterDispose_DoesNotThrow()
    {
        var runner = await CreateRunnerAsync("post-dispose");
        runner.Dispose();

        var ex = Record.Exception(() => runner.Tick(new ControllerState()));
        Assert.Null(ex);
    }

    [Fact]
    public async Task GetFramePixels_AfterDispose_ReturnsNull()
    {
        var runner = await CreateRunnerAsync("pixels-disposed");
        runner.Dispose();

        var pixels = runner.GetFramePixels();
        Assert.Null(pixels);
    }

    [Fact]
    public async Task DoubleDispose_IsSafe()
    {
        var runner = await CreateRunnerAsync("double-dispose");
        runner.Dispose();
        runner.Dispose();
    }
}
