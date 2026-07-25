using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Core;

/// <summary>
/// 对应 v3.0 §7 与《架构设计》多实例隔离要点：
/// APU 高通滤波状态必须是实例字段（曾为 static 导致多实例音频互相污染），
/// 并通过双 Runner 验证音频管线互不写入。进入 NesCore 串行集合。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class ApuIsolationTests
{
    private readonly NesCoreFixture _fixture;

    public ApuIsolationTests(NesCoreFixture fixture) => _fixture = fixture;

    /// <summary>NTSC 每帧 8bit PCM 采样字节数：48000Hz / 60fps × 1 字节</summary>
    private const int BytesPerNtscFrame = 800;

    [Fact]
    public void Apu_HighPassFilterState_IsInstanceField_NotStatic()
    {
        // 契约锁定：HPF 状态 tmp 为实例字段，不允许恢复为 static（多实例共享会污染音频）
        var instanceField = typeof(APU).GetField("tmp", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(instanceField);
        Assert.False(instanceField!.IsStatic);
        Assert.Equal(typeof(double), instanceField.FieldType);

        Assert.Null(typeof(APU).GetField("tmp", BindingFlags.Static | BindingFlags.NonPublic));
        Assert.Null(typeof(APU).GetField("tmp", BindingFlags.Static | BindingFlags.Public));
    }

    [Fact]
    public async Task TwoRunners_AudioPipelines_AreFullyIsolated()
    {
        using var runner1 = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);
        using var runner2 = new NESRunner(NullLogger<NESRunner>.Instance, _fixture.Supporter);

        var rom1 = TestRomFactory.BuildNrom(batteryBacked: false);
        var rom2 = TestRomFactory.BuildNrom(backgroundColor: 0x16, batteryBacked: false);

        var (ok1, err1) = await runner1.CreateAsync(rom1, fourPlayer: false, romId: "apu-iso-a");
        var (ok2, err2) = await runner2.CreateAsync(rom2, fourPlayer: false, romId: "apu-iso-b");
        Assert.True(ok1, err1);
        Assert.True(ok2, err2);

        // Runner1 产出一帧音频，Runner2 未 Tick → 缓冲保持为空
        runner1.Tick(default);
        var samples1 = runner1.SoundBuffer.TryCollectSamples(4096);
        Assert.Equal(BytesPerNtscFrame, samples1.Length);
        Assert.Empty(runner2.SoundBuffer.TryCollectSamples(4096));

        // Runner2 产出两帧音频，Runner1 已被采空 → 不受影响
        runner2.Tick(default);
        runner2.Tick(default);
        var samples2 = runner2.SoundBuffer.TryCollectSamples(8192);
        Assert.Equal(BytesPerNtscFrame * 2, samples2.Length);
        Assert.Empty(runner1.SoundBuffer.TryCollectSamples(4096));

        // Runner1 复位清空自身音频缓冲 → Runner2 新产出的音频不受影响
        runner2.Tick(default);
        runner1.Reset();
        Assert.Empty(runner1.SoundBuffer.TryCollectSamples(4096));
        Assert.Equal(BytesPerNtscFrame, runner2.SoundBuffer.TryCollectSamples(4096).Length);
    }
}
