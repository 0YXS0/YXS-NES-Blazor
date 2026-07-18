using YXS_NES_Blazor.Server.Impl;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Audio;

/// <summary>
/// 对应 v3.0 §7/§8：WebSoundDataBuffer（SPSC 有界通道）——
/// 空读取、顺序读取、最多读取、4096 容量 DropOldest、ResetBuffer 释放旧等待者、
/// 重置后新数据可读、双缓冲隔离。并发协调使用信号/条件自旋 + 失败上限，不用 Sleep。
/// </summary>
public sealed class WebSoundDataBufferTests
{
    [Fact]
    public void TryCollectSamples_EmptyBuffer_ReturnsEmptyArray()
    {
        var buffer = new WebSoundDataBuffer(null);

        Assert.Empty(buffer.TryCollectSamples(16));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TryCollectSamples_NonPositiveCount_ReturnsEmptyArray(int maxSamples)
    {
        var buffer = new WebSoundDataBuffer(null);
        buffer.WriteByte(0xAA);

        Assert.Empty(buffer.TryCollectSamples(maxSamples));

        // 数据未被消费
        Assert.Equal(new byte[] { 0xAA }, buffer.TryCollectSamples(4));
    }

    [Fact]
    public void TryCollectSamples_ReturnsBytesInWriteOrder()
    {
        var buffer = new WebSoundDataBuffer(null);
        buffer.WriteByte(1);
        buffer.WriteByte(2);
        buffer.WriteByte(3);

        Assert.Equal(new byte[] { 1, 2, 3 }, buffer.TryCollectSamples(3));
        Assert.Empty(buffer.TryCollectSamples(3));
    }

    [Fact]
    public void TryCollectSamples_CapsAtMaxSamples_AndKeepsRemainder()
    {
        var buffer = new WebSoundDataBuffer(null);
        for (byte i = 1; i <= 5; i++)
            buffer.WriteByte(i);

        Assert.Equal(new byte[] { 1, 2, 3 }, buffer.TryCollectSamples(3));
        Assert.Equal(new byte[] { 4, 5 }, buffer.TryCollectSamples(10));
    }

    [Fact]
    public void WriteByte_BeyondCapacity4096_DropsOldestSamples()
    {
        var buffer = new WebSoundDataBuffer(null);

        // 写入 5000 个可判定序列字节（i % 251）
        const int total = 5000;
        for (int i = 0; i < total; i++)
            buffer.WriteByte((byte)(i % 251));

        var collected = buffer.TryCollectSamples(total);

        // 容量 4096，最旧的 904 个被丢弃 → 剩余为序列尾部 4096 个
        Assert.Equal(4096, collected.Length);
        for (int i = 0; i < collected.Length; i++)
        {
            int sourceIndex = total - 4096 + i;
            Assert.Equal((byte)(sourceIndex % 251), collected[i]);
        }
    }

    [Fact]
    public async Task ResetBuffer_ReleasesPendingReader_InsteadOfBlockingForever()
    {
        var buffer = new WebSoundDataBuffer(null);
        buffer.WriteByte(0x11);

        // 读取 3 个采样：消费掉唯一 1 字节后将等待后续数据
        var readTask = buffer.ReadSamplesAsync(3);

        // 条件自旋等待读取方消费掉预写字节（即已越过第一次 TryRead、即将/已经进入 WaitToReadAsync）。
        // 上限仅作失败保护——无论其停在等待前后，随后的 Complete 都会使 WaitToReadAsync 立即返回 false。
        Assert.True(
            SpinWait.SpinUntil(() => buffer.PendingSampleCount == 0, TestTimeouts.Hang),
            "读取方未在上限时间内消费预写字节");

        buffer.ResetBuffer();

        var result = await readTask.WaitAsync(TestTimeouts.Hang);

        // 旧通道被 Complete → 读取提前结束，返回定长数组：首字节为已读数据，剩余为 0
        Assert.Equal(new byte[] { 0x11, 0, 0 }, result);
    }

    [Fact]
    public void ResetBuffer_AfterReset_NewWritesAreReadable()
    {
        var buffer = new WebSoundDataBuffer(null);
        buffer.WriteByte(0x01);
        buffer.ResetBuffer();

        // 旧数据被丢弃
        Assert.Empty(buffer.TryCollectSamples(4));

        buffer.WriteByte(0x77);
        Assert.Equal(new byte[] { 0x77 }, buffer.TryCollectSamples(4));
    }

    [Fact]
    public void TwoBuffers_AreIndependent()
    {
        var buffer1 = new WebSoundDataBuffer(null);
        var buffer2 = new WebSoundDataBuffer(null);

        buffer1.WriteByte(0xA1);
        buffer1.WriteByte(0xA2);

        // buffer2 不受 buffer1 写入影响
        Assert.Empty(buffer2.TryCollectSamples(4));

        // buffer1 重置不影响 buffer2 的数据
        buffer2.WriteByte(0xB1);
        buffer1.ResetBuffer();

        Assert.Empty(buffer1.TryCollectSamples(4));
        Assert.Equal(new byte[] { 0xB1 }, buffer2.TryCollectSamples(4));
    }

    [Fact]
    public async Task ReadSamplesAsync_WithAvailableData_ReturnsRequestedCount()
    {
        var buffer = new WebSoundDataBuffer(null);
        buffer.WriteByte(9);
        buffer.WriteByte(8);

        var result = await buffer.ReadSamplesAsync(2).WaitAsync(TestTimeouts.Hang);

        Assert.Equal(new byte[] { 9, 8 }, result);
    }
}
