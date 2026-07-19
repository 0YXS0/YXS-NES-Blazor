using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.Background;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// 对应《测试与验收策略》v3.0 §8.2：音频循环服务。
/// 使用 <see cref="ManualTimeProvider"/> 替代真实时钟。
/// 测试焦点：Start/Stop 幂等性、ROM未加载/暂停/空缓冲守卫。
/// </summary>
public sealed class AudioLoopServiceTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeNesHostService _fakeHost = new();
    private readonly FakeAudioService _fakeAudio = new();
    private readonly AudioLoopService _sut;
    private readonly List<byte[]> _receivedAudio = new();

    public AudioLoopServiceTests()
    {
        _sut = new AudioLoopService(
            NullLogger<AudioLoopService>.Instance, _fakeHost, _fakeAudio, _time);
        _sut.OnAudioData += data => _receivedAudio.Add(data);
    }

    public void Dispose()
    {
        _sut.OnAudioData -= data => _receivedAudio.Add(data);
        _sut.Dispose();
    }

    // === Start / Stop 幂等性 ===

    [Fact]
    public async Task Start_Idempotent()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Start();
        _sut.Start(); // _started 守卫忽略
        await _sut.StopAsync();
    }

    [Fact]
    public async Task StopAsync_Idempotent()
    {
        _fakeHost.SetRomLoaded(true);
        _sut.Start();
        await _sut.StopAsync();
        await _sut.StopAsync(); // 安全
    }

    // === Start → Stop → Restart（覆盖联机退出后切回单机场景） ===

    [Fact]
    public async Task Start_Stop_Restart_ProducesAudioAfterRestart()
    {
        _fakeHost.SetRomLoaded(true);

        // 第一轮
        _fakeAudio.PendingResults.Enqueue([0x80, 0x81]);
        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMilliseconds(30));
        // ★ PeriodicTimer continuation 异步调度，需等待 CollectSamples 被实际调用
        await _fakeAudio.Collected.WaitUntilAsync(1, TestTimeouts.Hang);
        var firstRoundCount = _receivedAudio.Count;
        await _sut.StopAsync();

        _receivedAudio.Clear();

        // 第二轮（模拟 LeaveRoom 后重新加载 ROM）
        _fakeAudio.PendingResults.Enqueue([0x90, 0x91, 0x92]);
        _sut.Start();
        await _time.WaitForTimerCountAsync(2, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMilliseconds(30));
        await _fakeAudio.Collected.WaitUntilAsync(2, TestTimeouts.Hang);

        Assert.True(firstRoundCount > 0,
            $"第一轮应收到音频，实际 {firstRoundCount}");
        Assert.NotEmpty(_receivedAudio);
        var data = _receivedAudio[0];
        Assert.Equal(3, data.Length);
        Assert.Equal(0x90, data[0]);
        await _sut.StopAsync();
    }

    // === ROM 未加载 / 暂停 ===

    [Fact]
    public async Task RomNotLoaded_NoAudioPush()
    {
        _fakeHost.SetRomLoaded(false);
        _fakeAudio.PendingResults.Enqueue([0x80, 0x81]);

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMilliseconds(21));

        Assert.Empty(_receivedAudio);
        await _sut.StopAsync();
    }

    [Fact]
    public async Task Paused_NoAudioPush()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeHost.SetPaused(true);
        _fakeAudio.PendingResults.Enqueue([0x80, 0x81]);

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMilliseconds(21));

        Assert.Empty(_receivedAudio);
        await _sut.StopAsync();
    }

    // === 空缓冲 ===

    [Fact]
    public async Task EmptyBuffer_NoAudioEvent()
    {
        _fakeHost.SetRomLoaded(true);
        _fakeAudio.PendingResults.Enqueue(null); // 空缓冲

        _sut.Start();
        await _time.WaitForTimerCountAsync(1, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMilliseconds(21));

        Assert.Empty(_receivedAudio);
        await _sut.StopAsync();
    }

    // === 异常处理 ===

    [Fact]
    public async Task CollectSamplesException_IsCaughtAndLoopSurvives()
    {
        // 通过反射直接调用 private CollectAndPushAsync，
        // 绕过 PeriodicTimer 调度限制，验证异常处理路径
        _fakeHost.SetRomLoaded(true);
        _fakeAudio.ThrowOnNextCollect = new InvalidOperationException("模拟采集失败");

        var method = typeof(AudioLoopService).GetMethod("CollectAndPushAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        // 不应抛异常——try-catch 在方法内部捕获
        var task = (Task)method.Invoke(_sut, [CancellationToken.None])!;
        await task;

        // 循环应存活（后续调用不崩溃）
        _fakeAudio.PendingResults.Enqueue([0x80, 0x81]);
        task = (Task)method.Invoke(_sut, [CancellationToken.None])!;
        await task;
    }



}
