using Microsoft.Extensions.Hosting;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Server.Services.Background;

/// <summary>
/// 音频循环服务（每电路独立实例）。
/// 以固定间隔从 <see cref="WebSoundDataBuffer"/> 消费 PCM 音频采样，
/// 通过 <see cref="OnAudioData"/> 事件推送给 Blazor 页面。
/// </summary>
/// <remarks>
/// <para><b>生命周期：</b>由 Emulator.razor 组件管理（Start/Stop），每个浏览器标签页独立。
/// ROM 未加载或模拟暂停时跳过采集。</para>
/// </remarks>
public class AudioLoopService : IDisposable
{
    private readonly ILogger<AudioLoopService> _logger;
    private readonly Serilog.ILogger _log;
    private readonly INESHostService _nesHost;
    private readonly IAudioService _audioService;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 音频数据就绪事件（仅通知当前电路的 Blazor 页面）。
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
    private bool _disposed;
    private bool _started;

    public AudioLoopService(
        ILogger<AudioLoopService> logger,
        INESHostService nesHost,
        IAudioService audioService,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _log = Serilog.Log.Logger
            .ForContext("SourceContext", typeof(AudioLoopService).FullName!)
            .ForContext("LogCategory", "Single")
            .ForContext("InstanceTag", nesHost.InstanceTag);
        _nesHost = nesHost;
        _audioService = audioService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 启动音频循环后台任务。
    /// </summary>
    public void Start()
    {

        if (_started)
        {
            _log.Information("AudioLoopService 已启动（SSR 预渲染/交互式渲染双重初始化），忽略重复调用");
            return;
        }
        _started = true;

        var interval = CollectionInterval;
        _log.Information(
            "AudioLoopService 启动，采样率 {Rate}Hz，每次 {Count} 采样，间隔 {Interval:F2}ms",
            SampleRate, SamplesPerTick, interval.TotalMilliseconds);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAudioLoop(_cts.Token));
    }

    /// <summary>
    /// 停止音频循环。
    /// </summary>
    public async Task StopAsync()
    {

        if (_disposed) return;
        _log.Information("AudioLoopService 正在停止...");

        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { /* CTS 已释放 */ }

        if (_loopTask != null)
        {
            try
            {
                await _loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 预期行为
            }
        }

        _log.Information("AudioLoopService 已停止");
        _started = false;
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

            using var timer = new PeriodicTimer(currentInterval, _timeProvider);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    // 检测采样参数变更，重建 PeriodicTimer
                    if (SamplesPerTick != currentSamplesPerTick || SampleRate != currentSampleRate)
                    {
                        _log.Debug(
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
                // 通知当前电路的 Blazor 页面（每电路独立实例）
                OnAudioData?.Invoke(audioData);
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "音频采集或推送失败");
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

        _log.Information(
            "音频参数更新：{Rate}Hz / {Count} samples，间隔 {Interval:F2}ms",
            SampleRate, SamplesPerTick, CollectionInterval.TotalMilliseconds);
    }

    // === IDisposable ===

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
