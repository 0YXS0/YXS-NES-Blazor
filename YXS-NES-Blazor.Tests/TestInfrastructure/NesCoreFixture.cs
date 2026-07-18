using VirtualNes.Core;
using VirtualNes.Core.Debug;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// Core 静态服务测试集合。<c>DisableParallelization = true</c>——
/// 所有依赖 Core 静态状态（<see cref="Supporter"/>/<see cref="Debuger"/>/GameOption/NESRunner 构造锁）
/// 的测试类必须加入本集合，串行执行以避免静态状态互相污染。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NesCoreCollection : ICollectionFixture<NesCoreFixture>
{
    public const string Name = "NesCore";
}

/// <summary>
/// Core 静态服务夹具：在内存 Fake Supporter/Debuger 与唯一临时目录中初始化 Core 静态服务。
/// 不调用完整 Web 启动扩展、不写仓库 data、不修改全局用户配置或现有 ROM；
/// Dispose 时仅清理本夹具创建的临时目录。
/// </summary>
public sealed class NesCoreFixture : IDisposable
{
    /// <summary>本测试运行唯一的临时根目录（仅存放测试生成的 ROM 文件）</summary>
    public string TempRoot { get; }

    internal FakeSupporter Supporter { get; }
    internal FakeDebuger Debuger { get; }

    public NesCoreFixture()
    {
        TempRoot = Path.Combine(Path.GetTempPath(), "yxs-nes-core-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempRoot);

        Supporter = new FakeSupporter();
        Debuger = new FakeDebuger();

        // Core 静态服务定位器初始化（集合内串行，无并发替换风险）
        VirtualNes.Core.Debug.Debuger.Setup(Debuger);
        VirtualNes.Core.Supporter.Setup(Supporter);
    }

    /// <summary>
    /// 将生成的 ROM 字节写入夹具临时目录（供直接 <c>new NES(path)</c> 的测试使用），
    /// 返回完整路径。文件随夹具 Dispose 清理。
    /// </summary>
    public string WriteRomFile(byte[] romBytes, string fileName)
    {
        var path = Path.Combine(TempRoot, fileName);
        File.WriteAllBytes(path, romBytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(TempRoot, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
