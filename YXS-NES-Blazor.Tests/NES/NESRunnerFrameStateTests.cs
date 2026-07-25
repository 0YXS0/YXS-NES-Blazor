using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.NES;
using YXS_NES_Blazor.Server.Utilities;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.NES;

/// <summary>
/// 对应 v3.0 §7 与阶段 002 契约第 6 条：NESRunner 帧与状态——
/// 固定输入序列下的 FrameCount、256×224×4 RGBA、深拷贝、关键帧/状态摘要黄金值、
/// GetState/LoadState 可恢复、Reset/SoftReset/SetVideoMode/声道静音边界、
/// OnFrameReady 锁外触发与订阅者异常韧性。
/// 黄金值仅针对自制 Mapper 0 ROM + 默认配置 + 固定输入序列。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class NESRunnerFrameStateTests : IDisposable
{
    private readonly NesCoreFixture _fixture;
    private readonly NESRunner _runner;

    /// <summary>默认 ROM（bg=$21）空输入 Tick 3 帧后帧缓冲的 SHA-256 黄金值</summary>
    private const string Frame3Sha256 =
        "CA2C52233EADAADD86CF1BDE845E81B3951D31C6AC6D84B8AEAF536DE39B1ABA";

    /// <summary>默认 ROM 空输入 Tick 3 帧后 GetState() 字节的 SHA-256 黄金值</summary>
    private const string State3Sha256 =
        "029C57411E695D594751E0A823762AEF2401CA2CEE71F6BEBD7881C4521D5352";

    private const int FrameBytes = 256 * 224 * 4;

    public NESRunnerFrameStateTests(NesCoreFixture fixture)
    {
        _fixture = fixture;
        _runner = new NESRunner(NullLogger<NESRunner>.Instance, fixture.Supporter);
        var (ok, error) = _runner
            .CreateAsync(TestRomFactory.BuildNrom(batteryBacked: false), fourPlayer: false, romId: "frame-state")
            .GetAwaiter().GetResult();
        Assert.True(ok, error);
    }

    public void Dispose() => _runner.Dispose();

    private void TickFrames(int count)
    {
        for (int i = 0; i < count; i++)
            _runner.Tick(default);
    }

    // === FrameCount 与帧缓冲 ===

    [Fact]
    public void Tick_FixedSequence_AdvancesFrameCount_AndProducesFullRgbaFrame()
    {
        TickFrames(3);

        Assert.Equal(3u, _runner.FrameCount);
        var frame = _runner.GetFramePixels();
        Assert.NotNull(frame);
        Assert.Equal(FrameBytes, frame!.Length);
    }

    [Fact]
    public void GetFramePixels_ReturnsIndependentDeepCopy()
    {
        TickFrames(1);

        var copy1 = _runner.GetFramePixels()!;
        var copy2 = _runner.GetFramePixels()!;

        Assert.NotSame(copy1, copy2);
        Assert.Equal(copy1, copy2);

        // 篡改副本不影响 Runner 内部帧缓冲
        copy1[0] ^= 0xFF;
        var copy3 = _runner.GetFramePixels()!;
        Assert.Equal(copy2, copy3);
    }

    [Fact]
    public void Frame_AfterThreeFrames_IsBackgroundColor_AndMatchesGoldenSha256()
    {
        TickFrames(3);
        var frame = _runner.GetFramePixels()!;

        // 程序把调色板 $3F00 写为 $21 并开启背景渲染 → 全帧应为该背景色
        uint expectedRgba = NESPalette.GetColor(TestRomFactory.DefaultBackgroundColor);
        int matching = 0;
        for (int i = 0; i < frame.Length; i += 4)
        {
            uint pixel = BitConverter.ToUInt32(frame, i);
            if (pixel == expectedRgba) matching++;
        }
        Assert.Equal(FrameBytes / 4, matching);

        // 黄金值锁定整条 PPU→调色板→RGBA 转换管线
        Assert.Equal(Frame3Sha256, TestRomFactory.Sha256Hex(frame));
    }

    // === 存档状态 ===

    [Fact]
    public void GetState_IsDeterministic_SameInputProducesSameState()
    {
        // 同一 Runner 内：Tick 3 帧 → GetState → Reset → 重新 Tick 3 帧 → GetState 应相同
        TickFrames(3);
        var state1 = TestRomFactory.Sha256Hex(_runner.GetState()!);

        // Reset 后重新来
        _runner.Reset();
        TickFrames(3);
        var state2 = TestRomFactory.Sha256Hex(_runner.GetState()!);

        Assert.Equal(state1, state2);
    }

    [Fact]
    public void GetState_LoadState_RoundTrip_ReproducesSameFramePath()
    {
        TickFrames(3);
        var snapshot = _runner.GetState()!;

        TickFrames(2);
        var frameAt5 = _runner.GetFramePixels()!;
        var stateAt5 = _runner.GetState()!;

        // 回滚到第 3 帧快照，重放相同输入（空输入）两帧
        _runner.LoadState(snapshot);
        TickFrames(2);

        Assert.Equal(frameAt5, _runner.GetFramePixels()!);
        Assert.Equal(stateAt5, _runner.GetState()!);
    }

    [Fact]
    public void LoadState_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _runner.LoadState(null!));
    }

    // === OnFrameReady ===

    [Fact]
    public void OnFrameReady_DeliversDeepCopy_AndAllowsReentrantCallsWithoutDeadlock()
    {
        var received = new List<byte[]>();
        byte[]? reentrantState = null;
        byte[]? reentrantPixels = null;

        _runner.OnFrameReady += frame =>
        {
            received.Add(frame);
            // 锁外触发契约：回调内重入受锁方法不得死锁
            reentrantState = _runner.GetState();
            reentrantPixels = _runner.GetFramePixels();
        };

        TickFrames(2);

        Assert.Equal(2, received.Count);
        Assert.InRange(received[0].Length, 1, 57345);
        Assert.NotSame(received[0], received[1]);
        Assert.NotNull(reentrantState);
        Assert.NotNull(reentrantPixels);
        // received[^1] 是 RLE 格式，reentrantPixels 是 RGBA（GetFramePixels 未改）
        var decodedIndices = Rle16Encoder.Decode(received[^1]);
        Assert.Equal(256 * 224, decodedIndices.Length);
        for (int i = 0; i < decodedIndices.Length; i++)
        {
            uint expectedRgba = NESPalette.GetColor(decodedIndices[i]);
            uint actualRgba = BitConverter.ToUInt32(reentrantPixels, i * 4);
            Assert.Equal(expectedRgba, actualRgba);
        }

        // 事件送达的是深拷贝：篡改 RLE 副本不影响 Runner 帧缓冲
        var savedFrame = _runner.GetFramePixels()!;
        received[^1][0] ^= 0xFF;
        Assert.Equal(savedFrame, _runner.GetFramePixels()!);
    }

    [Fact]
    public void OnFrameReady_SubscriberThrows_LaterTicksStillRunAndNotify()
    {
        int calls = 0;
        _runner.OnFrameReady += _ =>
        {
            calls++;
            if (calls == 1)
                throw new InvalidOperationException("subscriber failure");
        };

        TickFrames(2);

        // 第一次订阅者抛异常被兜底吞掉；帧计数与后续通知不受影响
        Assert.Equal(2u, _runner.FrameCount);
        Assert.Equal(2, calls);
    }

    // === RLE 交叉验证 ===

    [Fact]
    public void OnFrameReady_RleRoundTrip_MatchesGetFramePixels()
    {
        byte[]? receivedRle = null;
        _runner.OnFrameReady += frame => receivedRle = frame;

        TickFrames(1);
        Assert.NotNull(receivedRle);
        Assert.InRange(receivedRle!.Length, 1, 57345);

        // 解码 RLE → 调色板索引
        var indices = Rle16Encoder.Decode(receivedRle);
        Assert.Equal(256 * 224, indices.Length);

        // 调色板查表 → RGBA，逐像素与 GetFramePixels() 比对
        var rgba = _runner.GetFramePixels()!;
        Assert.Equal(256 * 224 * 4, rgba.Length);

        for (int i = 0; i < indices.Length; i++)
        {
            uint expectedRgba = NESPalette.GetColor(indices[i]);
            uint actualRgba = BitConverter.ToUInt32(rgba, i * 4);
            Assert.Equal(expectedRgba, actualRgba);
        }
    }

    // === Reset / SoftReset / 制式切换 ===

    [Fact]
    public void Reset_ClearsSoundBuffer_AndEmulationContinues()
    {
        TickFrames(1);
        Assert.NotEmpty(_runner.SoundBuffer.TryCollectSamples(4096));

        TickFrames(1);
        _runner.Reset();

        Assert.Empty(_runner.SoundBuffer.TryCollectSamples(4096));
        Assert.Equal(2u, _runner.FrameCount); // Reset 不清帧计数（锁定现状）

        TickFrames(1);
        Assert.Equal(3u, _runner.FrameCount);
        Assert.NotEmpty(_runner.SoundBuffer.TryCollectSamples(4096));
    }

    [Fact]
    public void SoftReset_ClearsSoundBuffer_AndEmulationContinues()
    {
        TickFrames(1);
        _runner.SoftReset();

        Assert.Empty(_runner.SoundBuffer.TryCollectSamples(4096));

        TickFrames(1);
        Assert.Equal(2u, _runner.FrameCount);
    }

    [Fact]
    public void SetVideoMode_TogglesPerFrameAudioBytes_BetweenNtscAndPal()
    {
        // NTSC：48000Hz / 60fps × 8bit = 800 字节/帧
        TickFrames(1);
        Assert.Equal(800, _runner.SoundBuffer.TryCollectSamples(4096).Length);

        // PAL：48000Hz / 50fps = 960 字节/帧
        _runner.SetVideoMode(pal: true);
        _runner.SoundBuffer.ResetBuffer();
        TickFrames(1);
        Assert.Equal(960, _runner.SoundBuffer.TryCollectSamples(4096).Length);

        // 切回 NTSC
        _runner.SetVideoMode(pal: false);
        _runner.SoundBuffer.ResetBuffer();
        TickFrames(1);
        Assert.Equal(800, _runner.SoundBuffer.TryCollectSamples(4096).Length);
    }

    // === 声道静音边界 ===

    [Fact]
    public void ChannelMute_SetAndGet_WithinRange_RoundTrips()
    {
        // 初始（构造后）所有声道 m_bMute[…]=true
        Assert.True(_runner.GetChannelMute(0));
        Assert.True(_runner.GetChannelMute(15));

        _runner.SetChannelMute(0, false);
        Assert.False(_runner.GetChannelMute(0));
        Assert.True(_runner.GetChannelMute(1));

        _runner.SetChannelMute(0, true);
        Assert.True(_runner.GetChannelMute(0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(16)]
    [InlineData(int.MaxValue)]
    public void ChannelMute_OutOfRangeChannel_IsSafeNoOpAndFalse(int channel)
    {
        _runner.SetChannelMute(channel, true);

        Assert.False(_runner.GetChannelMute(channel));
        // 越界写入不得破坏合法声道状态
        Assert.True(_runner.GetChannelMute(0));
    }
}
