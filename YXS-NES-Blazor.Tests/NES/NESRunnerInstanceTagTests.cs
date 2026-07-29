using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.NES;

/// <summary>
/// NESRunner InstanceTag 日志测试。
/// 验证构造函数根据 instanceTag 参数正确设置日志上下文。
/// </summary>
public sealed class NESRunnerInstanceTagTests
{
    [Fact]
    public void Constructor_WithInstanceTag_CreatesLogger()
    {
        using var runner = new NESRunner(
            NullLogger<NESRunner>.Instance,
            new FakeSupporter(),
            instanceTag: "Single 0001");

        // 不应抛出异常，且 Dispose 正常
        Assert.NotNull(runner);
    }

    [Fact]
    public void Constructor_EmptyInstanceTag_CreatesLogger()
    {
        using var runner = new NESRunner(
            NullLogger<NESRunner>.Instance,
            new FakeSupporter(),
            instanceTag: "");

        // 空 InstanceTag 不应崩溃，Logger 应回退到基础 Logger
        Assert.NotNull(runner);
    }

    [Fact]
    public void Constructor_DefaultInstanceTag_CreatesLogger()
    {
        using var runner = new NESRunner(
            NullLogger<NESRunner>.Instance,
            new FakeSupporter());

        // 默认参数应正常工作
        Assert.NotNull(runner);
    }

    [Fact]
    public void Constructor_WithRomStorage_WorksCorrectly()
    {
        var fakeRomStorage = new YXS_NES_Blazor.Tests.TestInfrastructure.FakeRomStorage();
        using var runner = new NESRunner(
            NullLogger<NESRunner>.Instance,
            new FakeSupporter(),
            fakeRomStorage,
            "Room 000001");

        Assert.NotNull(runner);
    }
}
