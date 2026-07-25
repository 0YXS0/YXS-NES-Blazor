using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Models.Storage;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.NES;

/// <summary>
/// 对应 v3.0 §7 与阶段 002 契约第 5 条：NESRunner 生命周期——
/// 空/损坏/合法 ROM、重复 Create、DisposeNesOnly 重建、CurrentRomId/CurrentRomInfo/FrameCount 状态、
/// 临时文件成功与失败路径清理、重复 Dispose、释放后公开操作的一致安全契约。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESRunnerLifecycleTests
{
    private readonly NesCoreFixture _fixture;

    public NESRunnerLifecycleTests(NesCoreFixture fixture) => _fixture = fixture;

    /// <summary>快照系统临时目录中 NESRunner 前缀的临时 ROM 文件（集合串行执行，差分可靠）</summary>
    private static HashSet<string> SnapshotRunnerTempFiles()
        => [.. Directory.GetFiles(Path.GetTempPath(), "nes_runner_*.nes")];

    private static string[] NewRunnerTempFilesSince(HashSet<string> before)
        => [.. SnapshotRunnerTempFiles().Except(before)];

    // === 非法输入 ===

    [Fact]
    public async Task CreateAsync_EmptyOrNullRom_FailsWithoutSideEffects()
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);

        var (okEmpty, errEmpty) = await runner.CreateAsync([], fourPlayer: false);
        Assert.False(okEmpty);
        Assert.Equal("ROM data is empty", errEmpty);

        var (okNull, errNull) = await runner.CreateAsync(null!, fourPlayer: false);
        Assert.False(okNull);
        Assert.Equal("ROM data is empty", errNull);

        Assert.False(runner.IsRomLoaded);
        Assert.Null(runner.CurrentRomId);
        Assert.Null(runner.CurrentRomInfo);
    }

    [Theory]
    [InlineData(new byte[] { 0x4E, 0x45 })]                                      // 小于最小 17 字节
    [InlineData(new byte[] { (byte)'X', (byte)'X', (byte)'X', (byte)'X',
        1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]                       // 头魔数非法
    public async Task CreateAsync_CorruptRom_Fails_AndCleansTempFile(byte[] corruptRom)
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var tempBefore = SnapshotRunnerTempFiles();

        var (ok, error) = await runner.CreateAsync(corruptRom, fourPlayer: false, romId: "corrupt-rom");

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(runner.IsRomLoaded);
        Assert.Null(runner.CurrentRomId);
        Assert.Equal(0u, runner.FrameCount);

        // 失败路径：临时 ROM 文件必须被清理
        Assert.Empty(NewRunnerTempFilesSince(tempBefore));
    }

    [Fact]
    public async Task CreateAsync_HeaderDeclaresMorePrgThanFile_Fails()
    {
        // 头声明 2×16KiB PRG 但只提供 1KiB 数据 → ROM 解析拒绝
        var truncated = new byte[16 + 1024];
        truncated[0] = (byte)'N';
        truncated[1] = (byte)'E';
        truncated[2] = (byte)'S';
        truncated[3] = 0x1A;
        truncated[4] = 2;

        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var tempBefore = SnapshotRunnerTempFiles();

        var (ok, error) = await runner.CreateAsync(truncated, fourPlayer: false);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Empty(NewRunnerTempFilesSince(tempBefore));
    }

    // === 合法创建 ===

    [Fact]
    public async Task CreateAsync_ValidRom_SetsAllRunnerState()
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var romInfo = new RomHeaderInfo { IsValid = true, MapperNo = 0, PrgRomSize = 16, ChrRomSize = 8 };
        var tempBefore = SnapshotRunnerTempFiles();

        var (ok, error) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romInfo, "lifecycle-valid");

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.True(runner.IsRomLoaded);
        Assert.Equal(0u, runner.FrameCount);
        Assert.Same(romInfo, runner.CurrentRomInfo);
        Assert.Equal("lifecycle-valid", runner.CurrentRomId);

        // 加载期间恰有一个本 Runner 的临时 ROM 文件存活
        Assert.Single(NewRunnerTempFilesSince(tempBefore));
    }

    [Fact]
    public async Task CreateAsync_WhenRomAlreadyLoaded_FailsAndKeepsExistingRom()
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var (first, firstErr) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "first-rom");
        Assert.True(first, firstErr);

        var (second, secondErr) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "second-rom");

        Assert.False(second);
        Assert.Contains("already loaded", secondErr);
        Assert.Equal("first-rom", runner.CurrentRomId);
        Assert.True(runner.IsRomLoaded);
    }

    // === DisposeNesOnly / 重建 ===

    [Fact]
    public async Task DisposeNesOnly_ClearsState_CleansTempFile_AndAllowsRecreate()
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var tempBefore = SnapshotRunnerTempFiles();

        var (ok, err) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "recreate-a");
        Assert.True(ok, err);
        runner.Tick(default);
        runner.Tick(default);
        Assert.Equal(2u, runner.FrameCount);

        runner.DisposeNesOnly();

        Assert.False(runner.IsRomLoaded);
        Assert.Equal(0u, runner.FrameCount);
        Assert.Null(runner.CurrentRomId);
        Assert.Null(runner.CurrentRomInfo);
        Assert.Null(runner.GetFramePixels());
        Assert.Null(runner.GetState());
        Assert.Empty(NewRunnerTempFilesSince(tempBefore));

        // 卸载后可重新创建并正常运行
        var (ok2, err2) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "recreate-b");
        Assert.True(ok2, err2);
        Assert.Equal("recreate-b", runner.CurrentRomId);
        runner.Tick(default);
        Assert.Equal(1u, runner.FrameCount);
    }

    // === Dispose 与释放后契约 ===

    [Fact]
    public async Task Dispose_CleansTempFile_AndSecondDisposeIsIdempotent()
    {
        var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var tempBefore = SnapshotRunnerTempFiles();

        var (ok, err) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "dispose-target");
        Assert.True(ok, err);
        Assert.Single(NewRunnerTempFilesSince(tempBefore));

        runner.Dispose();

        Assert.False(runner.IsRomLoaded);
        Assert.Equal(0u, runner.FrameCount);
        Assert.Null(runner.CurrentRomId);
        Assert.Empty(NewRunnerTempFilesSince(tempBefore));

        // 重复 Dispose：无异常且状态保持已释放
        runner.Dispose();
        Assert.False(runner.IsRomLoaded);
        Assert.Null(runner.CurrentRomId);
    }

    [Fact]
    public async Task DisposedRunner_AllPublicOperations_HaveLockedSafeBehavior()
    {
        var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        var (ok, err) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "disposed-contract");
        Assert.True(ok, err);
        var validState = runner.GetState();
        Assert.NotNull(validState);

        runner.Dispose();

        // CreateAsync → 一致失败（不得静默创建导致泄漏）
        var (createOk, createErr) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "after-dispose");
        Assert.False(createOk);
        Assert.Contains("disposed", createErr);

        // Tick → 安全 no-op，FrameCount 不推进
        runner.Tick(default);
        Assert.Equal(0u, runner.FrameCount);

        // 查询类 → null/false
        Assert.Null(runner.GetState());
        Assert.Null(runner.GetFramePixels());
        Assert.False(runner.GetChannelMute(0));

        // 命令类 → 安全 no-op（一致无异常，而非随机 SemaphoreSlim ObjectDisposedException）
        runner.LoadState(validState!);
        runner.Reset();
        runner.SoftReset();
        runner.SetRenderMethod(VirtualNes.Core.EnumRenderMethod.POST_ALL_RENDER);
        runner.SetVideoMode(true);
        runner.SetChannelMute(0, true);
        runner.SwitchDisk(0);
        runner.DisposeNesOnly();

        // 参数验证优先于释放检查：null 仍抛 ArgumentNullException
        Assert.Throws<ArgumentNullException>(() => runner.LoadState(null!));

        Assert.False(runner.IsRomLoaded);
        Assert.Null(runner.CurrentRomId);
    }

    [Fact]
    public async Task CreateAsync_AfterFailure_RunnerRemainsReusable()
    {
        using var runner = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);

        var (failed, _) = await runner.CreateAsync(
            [(byte)'X', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], fourPlayer: false);
        Assert.False(failed);

        var (ok, err) = await runner.CreateAsync(
            TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "reuse-after-failure");
        Assert.True(ok, err);
        Assert.Equal("reuse-after-failure", runner.CurrentRomId);
        runner.Tick(default);
        Assert.Equal(1u, runner.FrameCount);
    }
}
