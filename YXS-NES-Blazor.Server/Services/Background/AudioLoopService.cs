using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using YXS_NES_Blazor.Server.Hubs;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 音频循环后台服务。
/// 以固定间隔从 <see cref="WebSoundDataBuffer"/> 消费 PCM 音频采样，
/// 通过 <see cref="EmulatorHub"/> 推送给所有连接的 SignalR 客户端。
/// </summary>
/// <remarks>
/// <para><b>采集间隔：</b>默认 ~42.67ms（2048 samples @ 48000Hz）。
/// <see cref="SamplesPerTick"/> 和 <see cref="SampleRate"/> 属性可在运行时调整，
/// 采集间隔 = SamplesPerTick / SampleRate。</para>
///
/// <para><b>数据流：</b>
/// APU（48000 次/秒 WriteByte）→ WebSoundDataBuffer（Channel&lt;byte&gt;）→
/// AudioLoopService（~42ms 批量消费）→ EmulatorHub → SignalR → 浏览器 AudioWorklet。</para>
///
/// <para><b>生命周期：</b>实现 <see cref="IHostedService"/>（Singleton），
/// 与宿主应用同生命周期。ROM 未加载或模拟暂停时跳过采集。</para>
/// </remarks>
public class AudioLoopService : IHostedService, IDisposable
{
    private readonly ILogger<AudioLoopService> _logger;
    private readonly INESHostService _nesHost;
    private readonly IAudioService _audioService;
    private readonly IHubContext<EmulatorHub, IEmulatorClient> _hubContext;

    /// <summary>
    /// 音频数据就绪事件。Blazor Server 页面可订阅此事件以获取 PCM 音频数据，
    /// 推送到浏览器 JS。与 <see cref="IHubContext{T}"/> 广播并行触发，
    /// 分别服务于单机 Blazor Server 和联机 SignalR 客户端。
    /// </summary>
    public event Action<byte[]>? OnAudioData;

    /// <summary>默认音频采样率（48000 Hz，与 APU 默认输出一致）</summary>
    public const int DefaultSampleRate = 48000;

    /// <summary>默认每次采集的目标采样数（1024 samples ≈ 21.33ms @ 48000Hz，低延迟）</summary>
    public const int DefaultSamplesPerTick = 1024;

    /// <summary>单次采集上限（4096 samples ≈ 85ms），用于排出累积数据</summary>
    private const int MaxCollectPerTick = 4096;

    /// <summary>当前采样率（Hz）。运行时变更后，下次定时器重建时生效。</summary>
    public int SampleRate { get; set; } = DefaultSampleRate;

    /// <summary>每次 Tick 采集的采样数。运行时变更后，下次定时器重建时生效。</summary>
    public int SamplesPerTick { get; set; } = DefaultSamplesPerTick;

    /// <summary>
    /// 获取当前采集间隔。
    /// </summary>
    private TimeSpan CollectionInterval =>
        TimeSpan.FromSeconds((double)SamplesPerTick / SampleRate);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public AudioLoopService(
        ILogger<AudioLoopService> logger,
        INESHostService nesHost,
        IAudioService audioService,
        IHubContext<EmulatorHub, IEmulatorClient> hubContext)
    {
        _logger = logger;
        _nesHost = nesHost;
        _audioService = audioService;
        _hubContext = hubContext;
    }

    // === IHostedService ===

    /// <summary>
    /// 启动音频循环后台任务。
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var interval = CollectionInterval;
        _logger.LogInformation(
            "AudioLoopService 启动，采样率 {Rate}Hz，每次 {Count} 采样，间隔 {Interval:F2}ms",
            SampleRate, SamplesPerTick, interval.TotalMilliseconds);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAudioLoop(_cts.Token), cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止音频循环。
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("AudioLoopService 正在停止...");

        _cts?.Cancel();

        if (_loopTask != null)
        {
            try
            {
                await _loopTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 预期行为
            }
        }

        _logger.LogInformation("AudioLoopService 已停止");
    }

    // === 音频循环 ===

    /// <summary>
    /// 音频采集主循环。外层检测采样参数变更并重建 <see cref="PeriodicTimer"/>，
    /// 内层按固定间隔采集并推送 PCM 数据。
    /// </summary>
    private async Task RunAudioLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var currentSamplesPerTick = SamplesPerTick;
            var currentSampleRate = SampleRate;
            var currentInterval = CollectionInterval;

            using var timer = new PeriodicTimer(currentInterval);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测采样参数变更，重建 PeriodicTimer
                    if (SamplesPerTick != currentSamplesPerTick || SampleRate != currentSampleRate)
                    {
                        _logger.LogDebug(
                            "音频参数变更：采样率 {OldRate}→{NewRate}Hz，块大小 {OldCount}→{NewCount}",
                            currentSampleRate, SampleRate,
                            currentSamplesPerTick, SamplesPerTick);
                        break;
                    }

                    await CollectAndPushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// 从音频缓冲区采集采样并推送给所有客户端。
    /// 每次采集最多 <see cref="MaxCollectPerTick"/> 字节（而非固定 <see cref="SamplesPerTick"/>），
    /// 以排出因定时器不对齐等原因在 Channel 中短暂累积的数据，降低音频延迟。
    /// </summary>
    private async Task CollectAndPushAsync(CancellationToken cancellationToken)
    {
        // ROM 未加载或已暂停时跳过
        if (!_nesHost.IsRomLoaded || _nesHost.IsPaused)
        {
            // 仅在状态切换时记录日志，首次跳过时 Debug 级别
            return;
        }

        try
        {
            // 从音频缓冲区采集 PCM 采样（最多 MaxCollectPerTick，排出累积数据）
            var audioData = _audioService.CollectSamples(MaxCollectPerTick);

            if (audioData != null && audioData.Length > 0)
            {
                // ① 通知 Blazor Server 页面（单机模式）
                OnAudioData?.Invoke(audioData);

                // ② 推送给所有连接的 SignalR 客户端（联机模式）
                await _hubContext.Clients.All.AudioReady(audioData).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "音频采集或推送失败");
        }
    }

    /// <summary>
    /// 更新音频参数（采样率 + 块大小），触发 PeriodicTimer 重建。
    /// </summary>
    /// <param name="sampleRate">新的采样率（Hz），0 表示维持当前值</param>
    /// <param name="samplesPerTick">新的块大小（采样数），0 表示维持当前值</param>
    public void UpdateParameters(int sampleRate = 0, int samplesPerTick = 0)
    {
        if (sampleRate > 0)
            SampleRate = sampleRate;
        if (samplesPerTick > 0)
            SamplesPerTick = samplesPerTick;

        _logger.LogInformation(
            "音频参数更新：{Rate}Hz / {Count} samples，间隔 {Interval:F2}ms",
            SampleRate, SamplesPerTick, CollectionInterval.TotalMilliseconds);
    }

    // === IDisposable ===

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
