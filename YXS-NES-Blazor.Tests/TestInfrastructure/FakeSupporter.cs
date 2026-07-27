using System.Collections.Concurrent;
using VirtualNes.Core;
using VirtualNes.Core.Debug;
using YXS_NES_Blazor.Server.Services.User;

namespace YXS_NES_Blazor.Tests.TestInfrastructure;

/// <summary>
/// 内存 Fake <see cref="ISupporterImpl"/>：
/// OpenRom 只打开测试生成的临时文件；SRAM/FDS 写入记录到内存（含 <see cref="NesUserContext"/> 用户名）；
/// Config 使用独立 <see cref="EmulatorConfig"/>。不触碰仓库 data、不创建目录。
/// </summary>
internal sealed class FakeSupporter : ISupporterImpl
{
    /// <summary>独立配置实例（默认 48000Hz / 8bit / 声音开启），不与产品配置共享</summary>
    public EmulatorConfig Config { get; } = new EmulatorConfig();

    /// <summary>SRAM 保存记录：(NesUserContext 用户名, ROM 名, SRAM 数据副本)</summary>
    public ConcurrentQueue<(string UserName, string RomName, byte[] Data)> SavedSram { get; } = new();

    /// <summary>FDS 磁盘保存记录</summary>
    public ConcurrentQueue<(string UserName, string RomName, byte[] Data)> SavedDisk { get; } = new();

    /// <summary>SaveFile 调用记录：(目录, 文件名, 数据长度)</summary>
    public ConcurrentQueue<(string DirectPath, string FileName, int Length)> SavedFiles { get; } = new();

    public Stream OpenRom(string fname) => File.OpenRead(fname);

    public void GetRomPathInfo(string fname, out string fullPath, out string directPath)
    {
        fullPath = Path.GetFullPath(fname);
        directPath = Path.GetDirectoryName(fullPath) ?? string.Empty;
    }

    public Stream OpenFile_DISKSYS() => null!;

    public void SaveSRAMToFile(byte[] sramContent, string romName)
        => SavedSram.Enqueue((NesUserContext.Current.Value ?? "Default", romName, (byte[])sramContent.Clone()));

    public Stream? LoadSRAMFromFile(string romName) => null;

    public void SaveDISKToFile(byte[] diskFileContent, string romName)
        => SavedDisk.Enqueue((NesUserContext.Current.Value ?? "Default", romName, (byte[])diskFileContent.Clone()));

    public void PrepareDirectory(string directPath)
    {
        // 内存 Fake：不创建任何真实目录
    }

    public void SaveFile(byte[] fileData, string directPath, string fileName)
        => SavedFiles.Enqueue((directPath, fileName, fileData.Length));

    public Stream OpenFile(string directPath, string fileName) => null!;

    public bool TryGetMapperNo(ROM rom, out int mapperNo)
    {
        mapperNo = 0;
        return false;
    }

    public ControllerState GetControllerState() => default;

    public void SampleInput(uint frameCount)
    {
        // 输入由测试通过 Tick(state) 注入，无需轮询
    }
}

/// <summary>
/// 内存 Fake <see cref="IDebugerImpl"/>：丢弃常规日志，收集错误日志供断言。
/// </summary>
internal sealed class FakeDebuger : IDebugerImpl
{
    public ConcurrentQueue<string> Errors { get; } = new();

    public void Log(string message)
    {
        // Core 构造日志噪音：丢弃
    }

    public void LogError(string message) => Errors.Enqueue(message);
}
