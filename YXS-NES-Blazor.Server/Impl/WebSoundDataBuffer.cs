using System.Threading.Channels;

namespace YXS_NES_Blazor.Server.Impl;

/// <summary>
/// NES 音频数据缓冲区实现。
/// 使用有界 <see cref="Channel{T}"/> 作为无锁 SPSC（单生产者/单消费者）通道，
/// 接收 APU 以 48000Hz 速率写入的 8-bit PCM 采样，供 <see cref="AudioLoopService"/> 批量消费。
/// 容量上限 4096 字节（~85ms @ 48000Hz），超出时丢弃最旧数据以防止音频延迟累积。
/// </summary>
public class WebSoundDataBuffer : VirtualNes.Core.ISoundDataBuffer
{
    private readonly ILogger<WebSoundDataBuffer>? _logger;
    private Channel<byte> _channel;

    public WebSoundDataBuffer(ILogger<WebSoundDataBuffer>? logger = null)
    {
        _logger = logger;
        _channel = CreateChannel();
    }

    /// <summary>
    /// 写入一个 8-bit PCM 音频采样。由 APU 调用，频率极高（~48000 次/秒）。
    /// </summary>
    /// <param name="value">8-bit PCM 采样值</param>
    public void WriteByte(byte value)
    {
        _channel.Writer.TryWrite(value);
    }

    /// <summary>
    /// 从缓冲区异步读取指定数量的采样。
    /// </summary>
    /// <param name="sampleCount">要读取的采样数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>包含 sampleCount 个采样的字节数组</returns>
    public async Task<byte[]> ReadSamplesAsync(int sampleCount, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[sampleCount];
        var reader = _channel.Reader;

        for (int i = 0; i < sampleCount; i++)
        {
            if (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.TryRead(out var value))
                {
                    buffer[i] = value;
                }
                else
                {
                    // 通道被关闭或读取失败，剩余位置填 0
                    break;
                }
            }
            else
            {
                // WaitToReadAsync 返回 false → 通道已完成
                break;
            }
        }

        return buffer;
    }

    /// <summary>
    /// 非阻塞地从缓冲区读取最多 <paramref name="maxSamples"/> 个可用采样。
    /// 不会等待数据到达——若缓冲区为空则立即返回空数组。
    /// 供 <see cref="AudioLoopService"/> 的定时采集循环使用。
    /// </summary>
    /// <param name="maxSamples">最多读取的采样数</param>
    /// <returns>实际读取的采样字节数组，无数据时返回空数组</returns>
    public byte[] TryCollectSamples(int maxSamples)
    {
        if (maxSamples <= 0)
            return [];

        var reader = _channel.Reader;
        var buffer = new byte[maxSamples];
        int read = 0;

        for (int i = 0; i < maxSamples; i++)
        {
            if (reader.TryRead(out var value))
                buffer[read++] = value;
            else
                break;
        }

        if (read == 0)
            return [];

        return read == maxSamples ? buffer : buffer[..read];
    }

    /// <summary>
    /// 当前通道中待读取的采样数（供测试同步观察，不用于业务逻辑）。
    /// </summary>
    internal int PendingSampleCount => _channel.Reader.Count;

    /// <summary>
    /// 清空并重建音频缓冲区（在 Reset/LoadState/Dispose 时调用）。
    /// 先将旧 Channel 标记为完成以释放等待的读取方，再创建新 Channel。
    /// </summary>
    public void ResetBuffer()
    {
        var oldChannel = Interlocked.Exchange(ref _channel, CreateChannel());
        oldChannel.Writer.Complete();
        _logger?.LogDebug("音频缓冲区已重置");
    }

    /// <summary>
    /// 创建配置为 SPSC 的有界 Channel（容量 4096 字节 ≈ 85ms @ 48000Hz）。
    /// SingleWriter = true（APU 单线程写入）、SingleReader = true（AudioLoopService 单线程读取）。
    /// FullMode = DropOldest：缓冲区满时丢弃最旧数据，防止音频延迟无限增长。
    /// </summary>
    private static Channel<byte> CreateChannel()
    {
        return Channel.CreateBounded<byte>(new BoundedChannelOptions(4096)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }
}
