using System.Threading.Channels;

namespace YXS_NES_Blazor.Server.Impl;

/// <summary>
/// NES 音频数据缓冲区实现。
/// 使用 <see cref="Channel{T}"/> 作为无锁 SPSC（单生产者/单消费者）通道，
/// 接收 APU 以 48000Hz 速率写入的 8-bit PCM 采样，供 <see cref="AudioLoopService"/> 批量消费。
/// </summary>
public class WebSoundDataBuffer : VirtualNes.Core.ISoundDataBuffer
{
    private Channel<byte> _channel;

    public WebSoundDataBuffer()
    {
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
    /// 获取当前缓冲区中可用的采样数。
    /// </summary>
    public int AvailableSamples => _channel.Reader.Count;

    /// <summary>
    /// 清空并重建音频缓冲区（在 Reset/LoadState/Dispose 时调用）。
    /// 先将旧 Channel 标记为完成以释放等待的读取方，再创建新 Channel。
    /// </summary>
    public void ResetBuffer()
    {
        var oldChannel = Interlocked.Exchange(ref _channel, CreateChannel());
        oldChannel.Writer.Complete();
    }

    /// <summary>
    /// 创建配置为 SPSC 的无界 Channel。
    /// SingleWriter = true（APU 单线程写入）、SingleReader = true（AudioLoopService 单线程读取）
    /// 以禁用内部锁，最大化吞吐量。
    /// </summary>
    private static Channel<byte> CreateChannel()
    {
        return Channel.CreateUnbounded<byte>(new UnboundedChannelOptions
        {
            SingleWriter = true,
            SingleReader = true
        });
    }
}
