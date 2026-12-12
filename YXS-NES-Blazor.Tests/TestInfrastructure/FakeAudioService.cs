using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using YXS_NES_Blazor.Server.Services.Audio;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 可控 Fake <see cref="IAudioService"/>：CollectSamples 返回预设队列数据并记录调用，
/// 供 AudioLoopService 循环测试做确定性驱动。
/// </summary>
internal sealed class FakeAudioService : IAudioService
{
    /// <summary>预设返回队列。空队列时 CollectSamples 返回 null（模拟缓冲区无数据）。</summary>
    public ConcurrentQueue<byte[]?> PendingResults { get; } = new();

    /// <summary>CollectSamples 调用记录（maxSamples 参数）</summary>
    public ConcurrentQueue<int> CollectRequests { get; } = new();

    /// <summary>CollectSamples 调用信号</summary>
    public CountingSignal Collected { get; } = new();

    /// <summary>设置后 CollectSamples 抛出该异常一次（验证循环存活）</summary>
    public Exception? ThrowOnNextCollect;

    public int MasterVolume { get; set; } = 100;

    public byte[]? CollectSamples(int count)
    {
        CollectRequests.Enqueue(count);

        var pending = Interlocked.Exchange(ref ThrowOnNextCollect, null);
        if (pending != null)
        {
            Collected.Pulse();
            throw pending;
        }

        var result = PendingResults.TryDequeue(out var data) ? data : null;
        Collected.Pulse();
        return result;
    }

    public void SetMute(int channel, bool muted) { }

    public void SetVolume(int channel, int volume) { }

    public void ResetBuffer() { }
}

/// <summary>
/// 指向唯一临时目录的 Fake <see cref="IWebHostEnvironment"/>——
/// 隔离 UserService 等真实服务的磁盘副作用，不触碰仓库 data。
/// </summary>
internal sealed class FakeWebHostEnvironment : IWebHostEnvironment
{
    public FakeWebHostEnvironment(string contentRoot) => ContentRootPath = contentRoot;

    public string ApplicationName { get; set; } = "YXS-NES-Blazor.Tests";
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ContentRootPath { get; set; }
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}
