using System.Linq;
using Microsoft.AspNetCore.Hosting;
using VirtualNes.Core;
using YXS_NES_Blazor.Server.Services.Configuration;
using YXS_NES_Blazor.Server.Services.User;
using YXS_NES_Blazor.Server.Services.RomStorage;
using YXS_NES_Blazor.Server.Services.SaveState;

namespace YXS_NES_Blazor.Server.Impl;

/// <summary>
/// NES 核心平台抽象层实现。
/// 将 NES 核心的文件 I/O、配置访问、输入获取等操作桥接到 ASP.NET Core 服务层。
/// 12 个方法实现策略参考 <c>Server层设计指南.md</c> 第 2.1 节。
/// </summary>
public class SupporterImpl : ISupporterImpl
{
    private readonly ILogger<SupporterImpl> _logger;
    private readonly IRomStorageService _romStorage;
    private readonly IConfigurationService _configService;
    private readonly ISaveStateService _saveStateService;
    private readonly IWebHostEnvironment _env;

    /// <summary>
    /// 当前加载的 ROM ID。由 <see cref="NESHostService"/> 在锁内设置，
    /// 使 <see cref="OpenRom"/> 能从 RomStorageService 内存缓存返回 ROM 数据流。
    /// </summary>
    public string? CurrentRomId { get; set; }

    public SupporterImpl(
        ILogger<SupporterImpl> logger,
        IRomStorageService romStorage,
        IConfigurationService configService,
        ISaveStateService saveStateService,
        IWebHostEnvironment env)
    {
        _logger = logger;
        _romStorage = romStorage;
        _configService = configService;
        _saveStateService = saveStateService;
        _env = env;
    }

    // === 文件 I/O 方法 ===

    /// <summary>
    /// 打开 ROM 数据流。优先从 RomStorageService 内存缓存返回（方案 B），
    /// 回退到直接读取磁盘文件（兼容 temp 文件路径）。
    /// </summary>
    /// <param name="fname">ROM 文件路径（由 NES 构造函数传入）</param>
    /// <returns>ROM 数据流</returns>
    public Stream OpenRom(string fname)
    {
        // 方案 B：从 RomStorageService 内存缓存获取
        if (CurrentRomId != null)
        {
            var stream = _romStorage.OpenRomStreamAsync(CurrentRomId).Result;
            if (stream != null)
            {
                _logger.LogDebug("OpenRom：从缓存加载 {RomId}", CurrentRomId);
                return stream;
            }
        }

        // 回退：直接打开磁盘文件（NESHostService 创建的 temp 文件）
        _logger.LogDebug("OpenRom：从磁盘打开 {Path}", fname);
        return File.OpenRead(fname);
    }

    /// <summary>
    /// 获取 ROM 文件路径信息。
    /// </summary>
    /// <param name="fname">ROM 文件路径</param>
    /// <param name="fullPath">完整文件路径</param>
    /// <param name="directPath">所在目录路径</param>
    public void GetRomPathInfo(string fname, out string fullPath, out string directPath)
    {
        fullPath = Path.GetFullPath(fname);
        directPath = Path.GetDirectoryName(fullPath) ?? string.Empty;
    }

    /// <summary>
    /// 打开 FDS 磁碟机 BIOS 文件（DISKSYS.ROM）。
    /// 若文件不存在则返回 null，FDS 模拟需要用户自行提供 BIOS。
    /// </summary>
    /// <returns>BIOS 文件流，不存在时返回 null</returns>
    public Stream? OpenFile_DISKSYS()
    {
        var biosDir = Path.Combine(_env.ContentRootPath, "data", "bios");
        var biosPath = Directory.Exists(biosDir)
            ? Directory.EnumerateFiles(biosDir, "DISKSYS.ROM", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault()
            : null;
        if (biosPath != null)
        {
            _logger.LogInformation("FDS BIOS 已加载：{Path}", biosPath);
            return File.OpenRead(biosPath);
        }

        _logger.LogWarning("FDS BIOS 未找到（{Path}），FDS 游戏将无法运行", biosPath);
        return null;
    }

    /// <summary>
    /// 保存 SRAM 电池存档。通过 <see cref="NesUserContext"/> 获取当前用户名，
    /// 委托给 <see cref="ISaveStateService.SaveSRAM"/> 写入用户隔离路径。
    /// </summary>
    /// <param name="sramContent">SRAM 数据</param>
    /// <param name="romName">ROM 名称</param>
    public void SaveSRAMToFile(byte[] sramContent, string romName)
    {
        var userName = NesUserContext.Current.Value ?? "Default";
        _logger.LogDebug("SRAM 存档：{User}/{RomName}（{Size} 字节）", userName, romName, sramContent.Length);
        _saveStateService.SaveSRAM(userName, romName, sramContent);
    }

    /// <summary>
    /// 加载 SRAM 电池存档。通过 <see cref="NesUserContext"/> 获取当前用户名，
    /// 委托给 <see cref="ISaveStateService.LoadSRAM"/> 从用户隔离路径读取。
    /// </summary>
    /// <param name="romName">ROM 名称</param>
    /// <returns>SRAM 数据流，不存在时返回 null</returns>
    public Stream? LoadSRAMFromFile(string romName)
    {
        var userName = NesUserContext.Current.Value ?? "Default";
        var data = _saveStateService.LoadSRAM(userName, romName);
        if (data == null)
        {
            _logger.LogDebug("SRAM 存档不存在：{User}/{RomName}", userName, romName);
            return null;
        }
        _logger.LogDebug("SRAM 读档：{User}/{RomName}（{Size} 字节）", userName, romName, data.Length);
        return new MemoryStream(data);
    }

    /// <summary>
    /// 保存 FDS 磁盘差异数据。通过 <see cref="NesUserContext"/> 获取当前用户名，
    /// 委托给 <see cref="ISaveStateService.SaveDISK"/> 写入用户隔离路径。
    /// </summary>
    /// <param name="diskFileContent">磁盘差异数据</param>
    /// <param name="romName">ROM 名称</param>
    public void SaveDISKToFile(byte[] diskFileContent, string romName)
    {
        var userName = NesUserContext.Current.Value ?? "Default";
        _logger.LogDebug("FDS 磁盘存档：{User}/{RomName}（{Size} 字节）", userName, romName, diskFileContent.Length);
        _saveStateService.SaveDISK(userName, romName, diskFileContent);
    }

    /// <summary>
    /// 创建目录（若不存在）。
    /// </summary>
    /// <param name="directPath">目录路径</param>
    public void PrepareDirectory(string directPath)
    {
        if (!Directory.Exists(directPath))
            Directory.CreateDirectory(directPath);
    }

    /// <summary>
    /// 保存文件到指定路径。
    /// </summary>
    /// <param name="fileData">文件数据</param>
    /// <param name="directPath">目标目录</param>
    /// <param name="fileName">文件名</param>
    public void SaveFile(byte[] fileData, string directPath, string fileName)
    {
        var fullPath = Path.Combine(directPath, fileName);
        File.WriteAllBytes(fullPath, fileData);
    }

    /// <summary>
    /// 打开指定路径的文件。
    /// </summary>
    /// <param name="directPath">目录路径</param>
    /// <param name="fileName">文件名</param>
    /// <returns>文件流，不存在时返回 null</returns>
    public Stream? OpenFile(string directPath, string fileName)
    {
        var fullPath = Path.Combine(directPath, fileName);
        if (File.Exists(fullPath))
            return File.OpenRead(fullPath);

        return null;
    }

    // === 配置 / 输入 / 工具方法 ===

    /// <summary>
    /// 返回运行时配置的同一引用。Core 层对配置字段的修改立即生效。
    /// </summary>
    public EmulatorConfig Config => _configService.GetConfig();

    /// <summary>
    /// 查询 ROM 数据库获取 Mapper 编号（暂不集成 ROM 数据库）。
    /// </summary>
    /// <returns>始终返回 false，由 Core 使用 ROM 头文件中的 mapper 号</returns>
    public bool TryGetMapperNo(ROM rom, out int mapperNo)
    {
        mapperNo = 0;
        return false;
    }

    /// <summary>
    /// 获取控制器状态。输入由 NESHostService.Tick() 直接注入 PAD.Sync()，
    /// 此路径为保留接口兼容性的空实现。
    /// </summary>
    public ControllerState GetControllerState()
    {
        return default;
    }

    /// <summary>
    /// 输入采样回调（空操作）。输入由 SignalR 主动推送，无需轮询。
    /// </summary>
    /// <param name="frameCount">当前帧计数</param>
    public void SampleInput(uint frameCount)
    {
        // 输入由 SignalR Hub 主动推送至 InputPollingService，无需在此轮询
    }
}
