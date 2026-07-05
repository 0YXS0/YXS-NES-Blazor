# NES 网页模拟器 — Server 层详细设计指南

> 基于 `Doc/架构设计.md` 的三层架构，本文档对中间层 **YXS-NES-Blazor.Server** 提供类/方法级别的详细设计。
>
> **不包含实现代码，仅描述设计契约、职责边界、线程模型和依赖关系。**

---

## 目录

1. [项目概述](#一项目概述)
2. [Impl — 核心接口实现](#二impl--核心接口实现)
3. [Services — 业务服务](#三services--业务服务)
4. [Hubs — SignalR 实时通信](#四hubs--signalr-实时通信)
5. [Models — 数据传输对象](#五models--数据传输对象)
6. [Utilities — 工具类](#六utilities--工具类)
7. [Extensions — DI 注册](#七extensions--di-注册)
8. [线程安全与并发模型](#八线程安全与并发模型)
9. [生命周期与状态机](#九生命周期与状态机)

---

## 一、项目概述

### 1.1 项目元信息

|属性|值|
|-|-|
|项目名|`YXS-NES-Blazor.Server`|
|目标框架|`net10.0`|
|根命名空间|`YXS_NES_Blazor.Server`|
|项目引用|`VirtualNes.Core`|
|框架引用|`Microsoft.AspNetCore.App`|
|特殊标记|`AllowUnsafeBlocks`（PPU 指针操作需要）|

### 1.2 模块依赖图

```
┌─────────────┐  ┌─────────────┐  ┌─────────────────┐
│   Impl/     │  │  Services/  │  │     Hubs/       │
│             │  │             │  │                 │
│ SupporterImp│◄─┤NESHostSvc   │◄─┤ EmulatorHub     │
│ DebugerImpl │  │AudioService │  │                 │
│ SoundBuffer │◄─┤RomStorage   │  └────────┬────────┘
└─────────────┘  │ConfigSvc    │           │
                 │SaveStateSvc │           │
                 │Background/  │           │
                 │InputPolling │───────────┘
                 └─────────────┘
                       │
                       ▼
              ┌─────────────────┐
              │    Models/      │
              │  + Utilities/   │
              │  + Extensions/  │
              └─────────────────┘
```

### 1.3 核心设计原则

1. **共享服务 Singleton，管道服务 Scoped** — RomStorage / SaveState / Debuger / Supporter 为 Singleton（所有电路共享）；ConfigurationService / NESHostService / AudioService / InputPollingService / FrameTimerService / AudioLoopService / AutoSaveService / UserService 为 Scoped（★ Config 改为 Scoped 实现 Per-Circuit 配置隔离；每个 Blazor Circuit 拥有独立的 NES 实例、配置和帧循环）
2. **帧循环严格串行** — NES 核心非线程安全，所有 `EmulateFrame()` 调用通过 `lock(_nesLock)` 保护
3. **后台服务由组件管理** — FrameTimerService / AudioLoopService / AutoSaveService 不是 `IHostedService`，而是普通 `IDisposable` 类，由 `Emulator.razor.OnAfterRenderAsync(firstRender)` 调用 `Start()`，`Dispose()` 调用 `StopAsync()`
4. **音频/帧数据通过 C# 事件传递** — 不再通过 SignalR Hub 推送，改为 `event Action<byte[]> OnFrameReady` / `OnAudioData`，`Emulator.razor` 订阅后直接调用 JS 互操作
5. **配置热生效** — 音量、跳帧、静音等配置变更应即时反映到运行中的 NES 实例

---

## 二、Impl — 核心接口实现

### 2.1 SupporterImpl

**文件：** `Impl/SupporterImpl.cs`
**命名空间：** `YXS_NES_Blazor.Server.Impl`
**生命周期：** Singleton
**实现接口：** `VirtualNes.Core.ISupporterImpl`

**依赖注入：**

|依赖|用途|
|-|-|
|`IRomStorageService`|ROM 文件流操作|
|`IConfigurationService`|提供 `EmulatorConfig` 实例|
|`ISaveStateService`|SRAM/DISK 文件读写|
|`IWebHostEnvironment`|获取 ContentRoot 路径|
|`IInputPollingService`|聚合控制器状态|

**方法实现策略：**

|ISupporterImpl 方法|实现策略|
|-|-|
|`OpenRom(string fname)`|将 `fname` 解析为 romId，从 RomStorageService 内存缓存返回 `MemoryStream`（ROM < 1MB）|
|`GetRomPathInfo(string fname, out fullPath, out directPath)`|fullPath = ROM 完整路径；directPath = roms 目录路径|
|`OpenFile_DISKSYS()`|检查 `{ContentRoot}/data/bios/DISKSYS.ROM`，不存在则返回 null（FDS 需要用户提供 BIOS）|
|`SaveSRAMToFile(byte[], romName)`|通过 `NesUserContext.Current` 获取 userName → 委托给 `ISaveStateService.SaveSRAM(userName, romName, data)`，写入 `data/save/{userName}/{romName}.sav`|
|`SaveDISKToFile(byte[], romName)`|通过 `NesUserContext.Current` 获取 userName → 委托给 `ISaveStateService.SaveDISK(userName, romName, data)`，FDS 磁盘差异数据|
|`Config { get }`|返回 `IConfigurationService.GetConfig()`，同一引用|
|`PrepareDirectory(string path)`|`Directory.CreateDirectory(path)`|
|`SaveFile(byte[], path, fileName)`|`File.WriteAllBytes(Path.Combine(path, fileName), data)`|
|`OpenFile(string path, string fileName)`|`File.OpenRead(Path.Combine(path, fileName))`|
|`TryGetMapperNo(ROM rom, out int mapperNo)`|返回 false（暂不集成 ROM 数据库）|
|`GetControllerState()`|委托给 `IInputPollingService.GetAggregatedState()`|
|`SampleInput(uint frameCount)`|空操作（输入由 SignalR 主动推送）|

**注意事项：**

* `OpenRom()` 是同步调用（NES 构造函数同步），从 RomStorageService 内存缓存获取 ROM 流
* `Config` getter 返回 Scoped ConfigurationService 的 `_config` 引用（Per-Circuit），Core 修改立即生效但不影响其他 Circuit
* **★ Captive Dependency 说明：** SupporterImpl 是 Singleton，ConfigurationService 是 Scoped。`Config` getter 能返回 Per-Circuit 的 `_config` 引用是因为：① `CoreIntegrationExtensions.InitializeNesCore()` 在应用启动时调用一次 `Supporter.Setup(supporter)`；② NES 操作（Tick/Reset）运行在 Per-Circuit 的线程上下文中，而这些操作通过 `NesUserContext`（AsyncLocal）携带了当前 Circuit 的上下文；③ ConfigurationService 在 Circuit 初始化时通过 DI 注入到 NESHostService，NESHostService 在构造 NESRunner 时将其 `_config` 引用传递给 SupporterImpl。如果 NES 操作没有运行在 Circuit 线程上下文中（例如后台自动存档），则回退到全局默认配置。
* **`SupporterImpl.CurrentRomId`**（Singleton 字段）标记为 **"仅 NES 构造期间使用"**——由 NESRunner 静态 `_createLock` 保护。存/读档操作不应读取此字段，改为通过 Scoped `INESHostService.CurrentRomId` 定位 ROM，消除多 Circuit 竞态（详见任务列表 1.12）

---

### 2.2 DebugerImpl

**文件：** `Impl/DebugerImpl.cs`
**命名空间：** `YXS_NES_Blazor.Server.Impl`
**生命周期：** Singleton
**实现接口：** `VirtualNes.Core.Debug.IDebugerImpl`

**依赖注入：** `ILogger<DebugerImpl>`

```text
Log(string message)       → _logger.LogInformation("{Msg}", message)
LogError(string message)  → _logger.LogError("{Msg}", message)
```

**注意事项：**

* NES 核心在构造和运行时频繁输出日志（Mapper 号、PRG/CHR 大小、SRAM 加载等），日志量约 10-20 条/次加载
* 使用结构化日志模板，避免字符串插值带来的性能开销

---

### 2.3 WebSoundDataBuffer

**文件：** `Impl/WebSoundDataBuffer.cs`
**命名空间：** `YXS_NES_Blazor.Server.Impl`
**生命周期：** Scoped（每电路独立音频缓冲）
**实现接口：** `VirtualNes.Core.ISoundDataBuffer`

**内部数据结构：** 使用 `System.Threading.Channels.Channel<byte>`（有界，容量 4096，`BoundedChannelFullMode.DropOldest`）

```
WriteByte(byte value)
    → _channel.Writer.TryWrite(value)

// 供 AudioLoopService 消费
ValueTask<byte[]> ReadSamplesAsync(int sampleCount, CancellationToken ct)
    → 从 Channel 中读取 sampleCount 个字节，打包为 byte[]
```

**设计要点：**

* APU 调用 `WriteByte` 非常频繁（48000Hz × 8bit = 每秒 48000 次调用），`Channel<T>` 的无锁设计适合此场景
* `AudioLoopService` 以固定间隔（~21ms，即 1024 samples @ 48000Hz）批量消费
* 在 Reset / LoadState / Dispose 时需清空 Channel（`_channel.Writer.Complete()` + 重新创建）

---

## 三、Services — 业务服务

### 3.1 NESHostService — NES 主机服务

**文件：** `Services/NES/INESHostService.cs` + `NESHostService.cs`
**命名空间：** `YXS_NES_Blazor.Server.Services.NES`
**生命周期：** Scoped

#### 3.1.1 公共接口

```csharp
public interface INESHostService
{
    // === 生命周期 ===
    Task<bool> LoadRomAsync(string romId);
    void UnloadRom();
    void Pause();
    void Resume();
    void Reset();
    void SoftReset();

    // === 状态查询 ===
    bool IsRunning { get; }
    bool IsRomLoaded { get; }
    bool IsPaused { get; }
    uint FrameCount { get; }
    string? CurrentRomId { get; }              // ★ 当前加载的 ROM ID，供 Hub/AutoSave 定位存档
    RomHeaderInfo? CurrentRomInfo { get; }
    double SpeedMultiplier { get; }

    // === 帧数据 ===
    byte[]? GetCurrentFramePixels();      // 256×224 RGBA32
    event Action<byte[]>? OnFrameReady;   // 帧就绪回调 (C# 事件)

    // === 控制 ===
    void Tick();
    void SetControllerState(ControllerState state);
    void SetSpeedMultiplier(double multiplier);  // 1.0=正常, 2.0=2x
    void SetRenderMethod(EnumRenderMethod method);
    void SetVideoMode(bool pal);                 // true=PAL, false=NTSC

    // === 存档 (State 对象序列化) ===
    byte[]? GetSaveState();
    void LoadSaveState(byte[] stateData);
}
```

#### 3.1.2 NES 实例封装

```
NESHostService 内部持有：
    NES _nes;                           // VirtualNes.Core.NES 实例
    byte[] _frameBuffer;                // 裁剪后 RGBA 像素 (256×224×4 bytes)
    readonly object _nesLock = new();   // 保护 _nes 的读写操作
    ControllerState _directState;       // 直接设置的控制器状态

    // 状态标志
    volatile bool _isRunning;
    volatile bool _isPaused;
    volatile double _speedMultiplier = 1.0;
```

#### 3.1.3 LoadRomAsync 流程

```
1. 确保 Supporter.S 和 Debuger 已初始化
2. 如果旧 NES 实例存在 → UnloadRom()
3. 将 ROM 字节写入临时文件（NES 构造函数要求文件路径）
4. 在 _nesLock 外设置 SupporterImpl.CurrentRomId
5. Task.Run(() => new NES(tempFilePath))  // 避免阻塞调用线程
6. ppu.InitBuffer() 已在 NES 构造中调用
7. 解析 ROM 信息 → RomHeaderInfo
8. _isRomLoaded = true
```

#### 3.1.4 帧模拟执行 `Tick()`

由 `FrameTimerService` 定时调用，是帧循环的核心入口：

```
void Tick()
{
    if (!_isRomLoaded || _isPaused) return;

    NesCore nes;
    lock (_nesLock) { nes = _nes; }  // 本地快照

    if (nes == null) return;

    // 1. 聚合输入（InputPollingService OR 直接状态）
    var pollingState = _inputPolling.GetAggregatedState();
    var state = _directState.Clone();
    state.raw0 |= pollingState.raw0;
    // ... raw1-raw3 同理

    // 2. 锁内模拟 + 帧转换（★ 全程锁内，防 Use-After-Dispose）
    lock (_nesLock)
    {
        nes.pad.Sync(state);
        nes.EmulateFrame(true);  // bDraw = true

        // ★ 锁内帧缓冲转换 (unsafe 指针操作)
        ConvertFrameBuffer(nes);  // 272×240 → 256×224 RGBA
    }

    // 3. 帧计数
    _frameCount++;

    // 5. 深拷贝 + 触发事件
    var clone = new byte[_frameBuffer.Length];
    Array.Copy(_frameBuffer, clone, _frameBuffer.Length);
    OnFrameReady?.Invoke(clone);
}
```

#### 3.1.5 PPU 像素格式转换

NES 核心的 `ppu.GetScreenPtr()` 返回 `uint*`，每个 uint 是 **6 位调色板索引**（0-63），不是 RGBA。

`ConvertFrameBuffer()` 流程：

```
1. 锁定 PPU 屏幕指针
2. 遍历 272×240 像素，裁剪为 256×224 (CropLeft=8, CropTop=8)
3. 裁剪后索引查 NESPalette 表 → RGBA（小端序：byte[R][G][B][A]）
4. 结果写入 _frameBuffer (256×224×4 = 229,376 bytes)

裁剪逻辑：
- 跳过左侧 8 列过扫描
- 跳过顶部 8 行过扫描
- NES 标准可见区域 = 256×224
```

**NES 标准调色板**（64 色 RGBA）内嵌在 `Utilities/NESPalette.cs` 中，为静态 `byte[64, 4]` 数组。

#### 3.1.6 线程安全策略

```
操作                     锁保护
─────────────────────    ──────────
Tick()                  _nesLock (全部 NES 操作)
GetSaveState()          _nesLock (读取 NES 内部状态)
LoadSaveState()         _nesLock (修改 NES 内部状态)
LoadRomAsync()          创建实例在新线程，设置引用在锁内
GetCurrentFramePixels() 无锁 (_frameBuffer clone)
Reset/SoftReset()       _nesLock
Dispose                 _nesLock
```

> **架构演进（2026-07-05）：** 上述 NESHostService 设计为**演变前的原始架构**。
> 根据 `Doc/单机与联机统一管理方案.md`，NESHostService 将重构为 `NESRunner` 的 Scoped 薄包装。
> NESRunner 封装了 NES 构造/销毁、Tick（pad.Sync+EmulateFrame+apu.Process+ConvertFrameBuffer）、
> GetState/LoadState/Reset/SoftReset、帧缓冲转换、音频缓冲等全部 NES 操作。
> NESHostService 保留输入聚合（InputPollingService + _directState）、倍速控制、暂停标志等调度层职责。
>
> **★ 过渡期状态：** 当前代码中 NESRunner **尚未实现**。
> 现有 NESHostService 直接持有 `NES _nes` 实例并内联执行所有 NES 操作（包括 ConvertFrameBuffer、Tick 等）。
> ConvertFrameBuffer 在 Tick() 的 `lock(_nesLock)` 内执行（非锁外），避免 Use-After-Dispose 风险。
> 待 NESRunner 实现后，按统一管理方案第四章重构。
>
> 详见 `Doc/单机与联机统一管理方案.md` 第四章。

---

### 3.2 FrameTimerService — 帧循环定时器

**文件：** `Services/Background/FrameTimerService.cs`
**生命周期：** Scoped（非 IHostedService，由 Emulator.razor 管理）
**依赖：** `INESHostService`

**核心逻辑：**

```
生命周期：
    Start()          → Emulator.razor.OnAfterRenderAsync(firstRender) 调用 (**含 _started 防重复调用**)
    StopAsync()      → Emulator.razor.DisposeAsync() 调用 (含 _disposed 守卫)

定时器：PeriodicTimer，默认 NTSC ~16.67ms（60fps）

防护：_started 标志确保 Start() 不会被重复调用（防止因 Blazor 重渲染导致双帧循环）

倍速实现：
    使用分数累加器 _fractionalFrames += SpeedMultiplier
    当 _fractionalFrames >= 1.0 时，调用 nesHost.Tick()，_fractionalFrames -= 1.0

帧预算补偿：
    Stopwatch.GetTimestamp() 测量 Tick 耗时
    超出预算 → 累积"帧债务"（上限 10 帧）→ 后续周期减少 Tick
    预算内 → 逐步消减债务

ROM 未加载或暂停时跳过 Tick
StopAsync 通过 CancellationTokenSource 取消 → WaitAsync 等待循环退出
```

**注意：** 允许 Scoped 的 FrameTimerService，每个浏览器标签页拥有独立的帧循环线程。

---

### 3.3 AudioLoopService — 音频循环服务

**文件：** `Services/Background/AudioLoopService.cs`
**生命周期：** Scoped（非 IHostedService，由 Emulator.razor 管理）
**依赖：** `INESHostService`, `IAudioService`

**核心逻辑：**

```
生命周期：
    Start()          → Emulator.razor.OnAfterRenderAsync 调用 (**含 _started 防重复调用**)
    StopAsync()      → Emulator.razor.DisposeAsync() 调用 (含 _disposed 守卫)

定时器：PeriodicTimer，默认 1024 samples @ 48000Hz → ~21.33ms 间隔

事件推送（非 SignalR）：
    event Action<byte[]>? OnAudioData
    Emulator.razor 订阅此事件 → 调用 JS 互操作送入 AudioWorklet

每周期流程：
    1. ROM 未加载或暂停 → 跳过
    2. _audioService.CollectSamples(count) → byte[]
    3. OnAudioData?.Invoke(samples)

异常容错：单次采集失败仅记录 Warning，不中断循环
```

**与旧设计的区别：** 不再通过 `IHubContext<EmulatorHub>` 推送音频，改为 C# 事件。音频数据不经过 SignalR，减少序列化开销和延迟。

---

### 3.4 InputPollingService — 输入轮询服务

**文件：** `Services/Background/IInputPollingService.cs` + `InputPollingService.cs`
**生命周期：** Scoped
**依赖：** 无

**核心职责：** 维护每个连接 ID 的最新输入状态，在帧开始时聚合。

```
内部数据结构:
    ConcurrentDictionary<string, ControllerState> _inputs;

方法:
    void SetInput(string connectionId, int playerIndex, uint buttonFlags)
        → _inputs[connectionId] = newState (合并 playerIndex 的按钮)

    ControllerState GetAggregatedState()
        → 遍历 _inputs，将各 connectionId 的 buttonFlags
           按 playerIndex 合并到 raw0/raw1/raw2/raw3

    void RemoveConnection(string connectionId)
        → _inputs.TryRemove(connectionId, out _)

    void Clear()
        → _inputs.Clear()
```

**连接断开清理：** 当 SignalR `OnDisconnectedAsync` 触发时调用 `RemoveConnection(connectionId)`。

---

### 3.5 RoomService — 房间管理服务（规划中，尚未实现）

**文件：** `Services/Room/IRoomService.cs`（仅接口定义）
**生命周期：** **Singleton**（★ 管理跨所有 SignalR 连接的 `_rooms` 和 `_connToRoom` ConcurrentDictionary，必须为 Singleton）
**状态：** 接口已定义，详细设计参见 `Doc/联机实施方案.md` v1.2 和 `Doc/单机与联机统一管理方案.md` v1.1。
联机代码基于 `NESRunner` 统一引擎，`NESInstanceManager` 管理 `NESRunner` 字典（简化版）。

---

### 3.6 RomStorageService — ROM 存储服务

**文件：** `Services/RomStorage/IRomStorageService.cs` + `RomStorageService.cs`
**生命周期：** Singleton
**依赖：** `IWebHostEnvironment`

#### 3.6.1 公共接口

```csharp
public interface IRomStorageService
{
    Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream);
    Task<Stream> OpenRomStreamAsync(string romId);
    List<RomFileInfo> GetRomList();
    RomFileInfo GetRomInfo(string romId);
    Task DeleteRomAsync(string romId);
    RomHeaderInfo ParseRomHeader(string romId);
    byte[]? GetRomBytes(string romId);       // 内存缓存访问
}
```

#### 3.6.2 存储策略

```
{ContentRoot}/data/roms/
    {guid}.nes              — ROM 文件
    roms_metadata.json      — 元数据索引

元数据索引：
[
    {
        "Id": "a1b2c3d4",
        "FileName": "SuperMarioBros.nes",
        "FileSize": 40976,
        "UploadedAt": "2026-06-27T12:00:00Z",
        "HeaderInfo": { ... }
    }
]
```

#### 3.6.3 ROM 上传流程

```
UploadRomAsync(fileName, stream):
    1. 读取全部字节 → byte[] romBytes
    2. 验证 iNES 头 ("NES" + 0x1A) / FDS 头 / NSF 头
    3. 生成 romId = Guid.NewGuid().ToString("N")[..8]
    4. 写入 {ContentRoot}/data/roms/{romId}.nes
    5. 调用 RomParser 解析头部 → RomHeaderInfo
    6. 缓存 romBytes 到内存 (_romCache[romId] = romBytes)
    7. 更新 roms_metadata.json
    8. 返回 RomUploadResult { RomId, HeaderInfo }
```

---

### 3.7 ConfigurationService — 配置管理服务

**文件：** `Services/Configuration/IConfigurationService.cs` + `ConfigurationService.cs`
**生命周期：** **Scoped**（★ 从 Singleton 改为 Scoped，实现 Per-Circuit 配置隔离）

> **变更理由：** 用户跟随配置要求每个 Circuit 拥有独立的 `EmulatorConfig` 实例。Singleton 模式下多 Circuit 切换 User 会互相覆盖配置。改为 Scoped 后，`Supporter.S.Config` 在 Circuit 初始化时指向本 Circuit 的 `_config`。

**依赖：** `IWebHostEnvironment`, `UserService`

```
内部数据:
    EmulatorConfig _config;           // 本 Circuit 的运行时配置（Per-Circuit，Core 直接引用）
    readonly string _configFilePath;  // 全局默认：{ContentRoot}/data/config/emulator.json
    string _userConfigPath;        // 用户专属：{ContentRoot}/data/users/{name}/config.json

方法:
    EmulatorConfig GetConfig()                    → 返回 _config 引用（不替换，Core 层自动感知）
    void LoadProfileConfig(string userName)    → ★ 从 用户专属文件加载，原地更新 _config 字段值
    void SaveConfig()                             → JSON 序列化到 用户专属文件
    void LoadConfig()                             → 从全局默认文件反序列化（初始模板）
    void ResetToDefaults()                        → 重置为全局默认值
    void UpdateConfig(Action<EmulatorConfig> apply) → apply(_config); SaveConfig()
```

**多 Circuit 隔离策略：**
- 每个 Circuit 持有独立的 `EmulatorConfig _config` 实例
- `SupporterImpl.Config` getter 在 Circuit 初始化时通过 `Supporter.Setup` 指向本 Circuit 的 `_config`
- 用户切换时 `LoadProfileConfig` 原地更新字段值，不影响其他 Circuit
- 全局默认 `emulator.json` 仅作为新 User 的初始模板

**配置变更通知：** 修改 `_config` 的字段后，由于 SupporterImpl.Config 返回同一引用，Core 层在下一次 `SoundSetup()` 或帧循环中自动感知变更。音量等实时变更项需要额外调用 `apu.SoundSetup()`。

---

### 3.8 SaveStateService — 存档管理服务

**文件：** `Services/SaveState/ISaveStateService.cs` + `SaveStateService.cs`
**生命周期：** Singleton

#### 3.8.1 公共接口

```csharp
public interface ISaveStateService
{
    // 即时存档 — ★ userName 参数：按用户隔离存档
    void SaveToSlot(string userName, string romId, int slotIndex, byte[] stateData,
        string? gameName = null, string? thumbnailBase64 = null, long frameCount = 0);
    byte[]? LoadFromSlot(string userName, string romId, int slotIndex);
    void DeleteSlot(string userName, string romId, int slotIndex);
    List<SaveSlotInfo> GetSlotsForRom(string userName, string romId);

    // SRAM 电池存档 — ★ userName 参数
    void SaveSRAM(string userName, string romName, byte[] sramData);
    byte[]? LoadSRAM(string userName, string romName);

    // FDS 磁盘存档
    void SaveDISK(string userName, string romName, byte[] diskData);  // ★ 新增 userName

    // 导出/导入
    byte[]? ExportSlot(string userName, string romId, int slotIndex);
    void ImportSlot(string userName, string romId, int slotIndex, byte[] data);

    // ★ 联机房间存档
    void SaveToRoomSlot(string roomId, string romId, int slotIndex, byte[] stateData, ...);
    byte[]? LoadFromRoomSlot(string roomId, string romId, int slotIndex);
    List<SaveSlotInfo> GetRoomSlots(string roomId, string romId);
    void MigrateRoomSavesToUser(string roomId, string romId, string userName);

    // ★ 旧格式迁移（一次性，启动时执行）
    void MigrateLegacySaves(string userName);
}
```

> **接口变更（v2.0）：** 所有即时存档和 SRAM 方法新增 `userName` 参数实现用户隔离。
> 新增联机房间存档方法和旧格式迁移方法。
> 详见 `Doc/存档格式.md` 存档归属与隔离章节。

#### 3.8.2 存储路径

```
{ContentRoot}/data/
    state/
        {userName}/          ← ★ 按 User 隔离
            {romId}/
                slot_{0..9}.vns
                meta.json       ← 槽位元数据 (含 ThumbnailData、FrameCount、SavedAt)
    save/
        {userName}/          ← ★ 按 User 隔离
            {romName}.sav       ← SRAM 电池存档
            {romName}.dsk       ← FDS 磁盘差异
    rooms/                      ← ★ 联机房间临时存档
        {roomId}/
            state/{romId}/...
            save/{romName}.sav
```

#### 3.8.3 元数据与缩略图

`SaveSlotInfo` 包含：
- `SlotIndex` / `SavedAt` / `FrameCount` / `GameName` / `RomId` / `FileSize`
- `ThumbnailData` — Base64 编码的 128×112 RGBA 缩略图（最近邻下采样），约 76KB

#### 3.8.4 存档文件格式（.vns）

```
.vns 文件 = State.ToBytes() 直接序列化:
    FILEHDR2 (22字节 ID + 版本 + 扩展信息)
    各标签块 (长度前缀):
        REG DATA, RAM DATA, MMU DATA, MMC DATA,
        CTR DATA, SND DATA, DISKDATA, EXCTRDAT
```

格式与 Core 层的 `State.ToBytes()` 输出完全一致，确保与原版 VirtuaNES 互操作。

---

### 3.9 AudioService — 音频管理服务

**文件：** `Services/Audio/IAudioService.cs` + `AudioService.cs`
**生命周期：** Scoped
**依赖：** `WebSoundDataBuffer`

```
职责:
    - 持有 WebSoundDataBuffer 引用，管理音频采集
    - 供 AudioLoopService 获取待发送的音频块
    - 管理声道静音/音量配置

方法:
    void SetMute(int channel, bool muted)
    void SetVolume(int channel, int volume)    // 0-200
    byte[] CollectSamples(int count)           // 从 SoundBuffer 取 count 字节
    void ResetBuffer()                         // 清空音频缓冲
```

---

### 3.10 AutoSaveService — 自动存档服务

**文件：** `Services/Background/AutoSaveService.cs`
**生命周期：** Scoped（非 IHostedService，由 Emulator.razor 管理）
**依赖：** `INESHostService`, `ISaveStateService`, **`UserService`**（★ 新增）

```
生命周期：
    Start()          → Emulator.razor.OnAfterRenderAsync 调用 (含 _started 检查)
    StopAsync()      → Emulator.razor.DisposeAsync() 调用 (含 _disposed 守卫)

定时器：PeriodicTimer，默认间隔 180s
目标槽位：Slot #9

每周期：
    if (ROM 未加载) return;
    if (FrameCount == 上次存档的 FrameCount) return;  // 画面无变化则跳过
    var romId = _nesHost.CurrentRomId;  // ★ 从 Scoped INESHostService 获取，非 Singleton
    var userName = _user.CurrentUserName;  // ★ 从 UserService 获取
    获取 _nesHost.GetSaveState()
    调用 _saveStateService.SaveToSlot(userName, romId, 9, stateData, frameCount: currentFrame)
    (不生成缩略图，减小 CPU 开销)

防护机制：_started 标志防止 Start() 重复调用
```

---

### 3.11 UserService — 用户 用户服务

**文件：** `Services/Profile/UserService.cs`
**命名空间：** `YXS_NES_Blazor.Server.Services.Profile`
**生命周期：** Scoped（每 Circuit 独立的 User 上下文）

**核心职责：** 持有当前 Circuit 的 User 身份，提供 用户 CRUD、PIN 验证（含重试锁定制）、Cookie HMAC 签名管理。供 `SaveStateService`、`ConfigurationService`、`RomStorageService` 等组件使用。

**关键方法：** `InitializeFromCookie`、`SwitchTo`、`Create`、`ChangePin`、`Delete`、`GetAllProfiles`，以及 `OnProfileChanged` 事件。

> 完整接口定义、认证流程、用户生命周期、与现有系统集成方案见 **[用户管理架构设计.md](用户管理架构设计.md)**。

**DI 注册：** `services.AddScoped<UserService>()`

---

## 四、Hubs — SignalR 实时通信

### 4.1 EmulatorHub — 单机模拟器 Hub

**文件：** `Hubs/EmulatorHub.cs`
**路由：** `/hubs/emulator`
**依赖：** `INESHostService`, `IRomStorageService`, `ISaveStateService`, `IConfigurationService`, `IInputPollingService`, `SupporterImpl`, `ILogger<EmulatorHub>`

```
服务端方法 (客户端→服务端):
    Task LoadRom(string romId)
        → NesHost.LoadRomAsync(romId)
        → Clients.Caller.RomLoaded(headerInfo)

    Task SendInput(GameInputPayload input)
        → InputPolling.SetInput(Context.ConnectionId, 0, input.ButtonFlags)

    Task Pause()
    Task Resume()
    Task Reset()
    Task SoftReset()

    Task RequestSaveState(int slot)
        → var romId = _nesHost.CurrentRomId  // ★ Scoped，非 Singleton _supporter
        → var userName = _user.CurrentUserName
        → _nesHost.GetSaveState()
        → _saveStateService.SaveToSlot(userName, romId, slot, stateData, frameCount: _nesHost.FrameCount)
        → Clients.Caller.StateLoaded(stateData)

    Task LoadSaveState(int slot)
        → var romId = _nesHost.CurrentRomId  // ★ Scoped，非 Singleton _supporter
        → var userName = _user.CurrentUserName
        → _saveStateService.LoadFromSlot(userName, romId, slot)
        → _nesHost.LoadSaveState(data)
        → Clients.Caller.StateLoaded(data)

    Task SetSpeed(double multiplier)
        → NesHost.SetSpeedMultiplier(multiplier)

客户端回调 (服务端→客户端):
    FrameReady(byte[] pixelData)
    AudioReady(byte[] audioData)
    RomLoaded(RomHeaderInfo info)
    Error(string message)

连接生命周期:
    OnConnectedAsync() → 日志
    OnDisconnectedAsync(Exception?) → RemoveConnection + 日志
```

### 4.2 MultiplayerHub（规划中，尚未实现）

**状态：** 接口和 Hub 类均未创建，待联机阶段。

---

## 五、Models — 数据传输对象

### 5.1 Room 相关（部分已定义，实现待联机阶段）

```csharp
// Models/Room/RoomInfo.cs
class RoomInfo { string RoomId; string RoomName; int MaxPlayers; int CurrentPlayers; ... }

// Models/Room/RoomListItem.cs
class RoomListItem { string RoomId; string RoomName; int Players; int MaxPlayers; ... }

// Models/Room/CreateRoomRequest.cs
class CreateRoomRequest { string RoomName; int MaxPlayers; bool IsPrivate; string? Password; ... }

// Models/Room/JoinRoomRequest.cs
class JoinRoomRequest { string RoomId; string? Password; }

// Models/Room/PlayerSlot.cs
class PlayerSlot { int SlotIndex; string? ConnectionId; string? Nickname; bool IsConnected; ... }

// Models/Room/RoomState.cs
enum RoomState { Waiting, Playing, Paused, Closing }

// Models/Room/PlayerRole.cs
enum PlayerRole { Host, Guest, Spectator }
```

### 5.2 Game 相关

```csharp
// Models/Game/GameInputPayload.cs
class GameInputPayload
{
    int PlayerIndex;             // 0-3
    uint ButtonFlags;            // EnumButtonType 标志组合
}

// Models/Game/FrameDataPayload.cs
// ★ 此 DTO 已更新为 JPEG 版，详见 联机实施方案.md 第 3.6 节
public class FrameDataPayload
{
    public string RoomId { get; set; } = "";
    public long FrameNumber { get; set; }
    public byte[]? FrameJpeg { get; set; }       // JPEG 编码（Q50 ~10KB/帧）
    public byte[]? AudioData { get; set; }
    public int Width { get; set; } = 256;
    public int Height { get; set; } = 224;
}
```

### 5.3 Storage 相关

```csharp
// Models/Storage/RomFileInfo.cs
class RomFileInfo { string RomId; string FileName; long FileSize; string GameName; DateTime UploadedAt; RomHeaderInfo HeaderInfo; }

// Models/Storage/RomUploadResult.cs
class RomUploadResult { bool Success; string RomId; string? ErrorMessage; RomHeaderInfo HeaderInfo; }

// Models/Storage/SaveSlotInfo.cs
class SaveSlotInfo
{
    int SlotIndex;
    DateTime SavedAt;
    long FrameCount;
    string? GameName;
    string? RomId;
    int FileSize;
    string? ThumbnailData;       // Base64 128×112 RGBA 缩略图
}

// Models/Storage/RomHeaderInfo.cs
class RomHeaderInfo
{
    bool IsValid;
    string? GameName;
    int MapperNo;
    int PrgRomSize;              // KB
    int ChrRomSize;              // KB
    bool HasSRAM;
    bool HasTrainer;
    string Mirroring;            // "Horizontal" / "Vertical" / "FourScreen"
    uint CRC32;
    string? Region;               // "NTSC" / "PAL"
    bool IsVsUnisystem;
    bool IsFDS;
    bool IsNSF;
}
```

---

## 六、Utilities — 工具类

### 6.1 NESPalette

**文件：** `Utilities/NESPalette.cs`
**职责：** 64 色 NES 标准调色板 RGBA 值

```
内部: 静态 64×4 字节数组，存储 64 色对应的 R、G、B、A

GetColor(int index) → (byte R, byte G, byte B, byte A)
调色板索引 0-63 对应 6 位颜色值
A 始终为 255（完全不透明）
```

### 6.2 RomParser

**文件：** `Utilities/RomParser.cs`
**职责：** 解析 iNES/FDS/NSF ROM 头部

```
方法:
    RomHeaderInfo ParseHeader(byte[] romBytes)
    uint ComputeCRC32(byte[] data, int offset, int length)
    string DetectRegion(string fileName)  // "(E)" / "(Europe)" → PAL
```

### 6.3 KeyMappingConverter

**文件：** `Utilities/KeyMappingConverter.cs`
**职责：** 浏览器 `KeyboardEvent.code` → `EnumButtonType` 转换

```
浏览器 code → NES 按钮默认映射:
    "ArrowUp" / "KeyW"      → UP
    "ArrowDown" / "KeyS"    → DOWN
    "ArrowLeft" / "KeyA"    → LEFT
    "ArrowRight" / "KeyD"   → RIGHT
    "KeyJ" / "KeyZ"         → B
    "KeyK" / "KeyX"         → A
    "Enter" / "ShiftRight"  → START
    "ShiftLeft" / "Space"   → SELECT
```

### 6.4 GamepadStateConverter

**文件：** `Utilities/GamepadStateConverter.cs`
**职责：** 浏览器 Gamepad API 状态 → `EnumButtonType` 标志

```
标准游戏手柄映射 (Xbox/PS):
    axes[0] < -0.5 → LEFT,  axes[0] > 0.5 → RIGHT
    axes[1] < -0.5 → UP,    axes[1] > 0.5 → DOWN
    buttons[0]     → A (Xbox: A / PS: Cross)
    buttons[1]     → B (Xbox: B / PS: Circle)
    buttons[8]     → SELECT (Xbox: View / PS: Share)
    buttons[9]     → START (Xbox: Menu / PS: Options)
    buttons[12-15] → D-Pad
```

---

## 七、Extensions — DI 注册

### 7.1 ServiceCollectionExtensions

**文件：** `Extensions/ServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddNesEmulatorServices(this IServiceCollection services)
{
    // === 共享服务（Singleton：所有电路共用） ===
    services.AddSingleton<DebugerImpl>();
    services.AddSingleton<SupporterImpl>();
    services.AddSingleton<IRomStorageService, RomStorageService>();
    services.AddSingleton<ISaveStateService, SaveStateService>();

    // === NES 管道服务（Scoped：每个浏览器标签页独立实例） ===
    services.AddScoped<IConfigurationService, ConfigurationService>();  // ★ Scoped（Per-Circuit 配置隔离）
    services.AddScoped<UserService>();                                // ★ 新增
    services.AddScoped<IAudioService, AudioService>();
    services.AddScoped<IInputPollingService, InputPollingService>();
    services.AddScoped<INESHostService, NESHostService>();

    // 帧循环/音频/自动存档（Scoped，由 Emulator.razor 组件生命周期管理）
    services.AddScoped<FrameTimerService>();
    services.AddScoped<AudioLoopService>();
    services.AddScoped<AutoSaveService>();

    // 注：WebSoundDataBuffer 不再注册 DI → 由 NESRunner 内部创建
    //     联机服务（Singleton）：
    //     services.AddSingleton<INESInstanceManager, NESInstanceManager>();
    //     services.AddSingleton<IRoomService, RoomService>();

    return services;
}
```

### 7.2 CoreIntegrationExtensions

**文件：** `Extensions/CoreIntegrationExtensions.cs`

```csharp
public static IApplicationBuilder InitializeNesCore(this IApplicationBuilder app)
{
    // 初始化顺序很重要：
    // 1. Debuger.Setup — 日志可用
    var debuger = app.ApplicationServices.GetRequiredService<DebugerImpl>();
    VirtualNes.Core.Debug.Debuger.Setup(debuger);

    // 2. LoadConfig — 配置就绪（★ ConfigurationService 是 Scoped，需创建 Scope）
    using (var scope = app.ApplicationServices.CreateScope())
    {
        var configService = scope.ServiceProvider.GetRequiredService<IConfigurationService>();
        configService.LoadConfig();
    }

    // 3. Supporter.Setup — 平台抽象层就绪
    var supporter = app.ApplicationServices.GetRequiredService<SupporterImpl>();
    VirtualNes.Core.Supporter.Setup(supporter);

    // 4. 确保数据目录存在
    var env = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>();
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "roms"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "save"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "state"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "config"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "profiles"));   // ★ 用户系统
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "rooms"));      // ★ 联机房间存档
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "bios"));       // ★ FDS BIOS
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "logs"));       // ★ 日志（Serilog）

    return app;
}
```

---

## 八、线程安全与并发模型

### 8.1 全局并发模型

```
                              ┌────────────────────┐
                              │   FrameTimerService │  每电路独立 PeriodicTimer
                              │   (Scoped)          │
                              └──────────┬─────────┘
                                         │ Tick()
                                         ▼
                              ┌────────────────────┐
                              │   NESHostService    │  _nesLock 保护
                              │   NES 实例           │
                              │   EmulateFrame()    │
                              └──────────┬─────────┘
                                         │ 帧就绪事件 (C#)
              ┌──────────────────────────┼──────────────────────┐
              ▼                          ▼                       ▼
    ┌─────────────────┐   ┌─────────────────┐   ┌─────────────────────┐
    │ OnFrameReady     │   │ WebSoundDataBuffer│  │ Emulator.razor       │
    │ → Emulator.razor │   │ Channel<byte>     │   │ → JS 互操作          │
    │ (C# 事件)        │   │ (无锁 SPSC)       │   │ (UI 同步上下文)      │
    └─────────────────┘   └─────────────────┘   └─────────────────────┘
              ▲                          ▲
              │                          │
              │               AudioLoopService (Scoped)
              │               OnAudioData 事件
              │
  SignalR 消息线程:
  ┌──────────────────────────────────────────────────┐
  │ Hub.OnSendInput()  →  InputPolling.SetInput()     │
  │ Hub.OnPause()      →  NesHost.Pause()             │
  │ Hub.OnLoadState()  →  NesHost.LoadSaveState()     │
  └──────────────────────────────────────────────────┘
```

### 8.2 关键锁策略

|资源|保护方式|原因|
|-|-|-|
|NES 实例 (EmulateFrame/GetState/LoadState)|`lock(_nesLock)`|NES 核心完全非线程安全|
|WebSoundDataBuffer|`Channel<byte>` SPSC (Bounded, 4096)|高吞吐量，避免锁竞争|
|InputPollingService._inputs|`ConcurrentDictionary`|多 SignalR 线程并发写入|
|ConfigurationService._config|读无锁 / 写持有引用|配置读取频繁，写入罕见|
|RomStorageService._romCache|`ConcurrentDictionary`|上传/访问并发|

### 8.3 死锁预防

* 锁内不 await（帧循环中无异步调用）
* Hub 方法中调用 NES 操作时，使用 `Task.Run(() => { lock(_nesLock) { ... } })` 避免阻塞 SignalR 消息循环
* 帧循环（PeriodicTimer）永远不在锁内等待外部输入

---

## 九、生命周期与状态机

### 9.1 NESHostService 状态机

```
                    LoadRomAsync()          // 加载后直接 _isRunning=true
    [Idle] ─────────────────────────→ [Running]
      │                                  │
      │                                  ├── Pause() → [Paused]
      │                                  │              │
      │                                  │←─ Resume() ─┘
      │                                  │
      │                                  ├── Reset() / SoftReset() → [Running]
      │                                  │
      │←── UnloadRom() ──────────────────┘
    [Idle]

注：文档早期版本包含 [Loaded] 中间状态（需要手动 Resume），当前代码中 LoadRomAsync
成功后直接设置 _isRunning=true，Loaded 和 Running 已合并。
```

### 9.2 后台服务生命周期（Emulator.razor 管理）

```
Emulator.razor.OnAfterRenderAsync(firstRender=true)
    │
    ├─ FrameTimer.Start()
    ├─ AudioLoop.Start()
    ├─ AutoSave.Start()
    │
    ▼
[Running] ──── 每电路独立，并行运行
    │
    │ Emulator.razor.Dispose()
    │
    ├─ FrameTimer.StopAsync()
    ├─ AudioLoop.StopAsync()
    ├─ AutoSave.StopAsync()
    │
    ▼
[Stopped]  (含 _disposed 守卫，防 ObjectDisposedException)
```

**★ Dispose 模式要求：**

`Emulator.razor` 必须实现 `IAsyncDisposable`（非 `IDisposable`），使用 `async ValueTask DisposeAsync()` 而非 `async void Dispose()`：

- `async void` 中未处理的异常会导致 **AppDomain 级进程崩溃**——Blazor Circuit 断开时 DI 容器可能先释放 Scoped 服务，`StopAsync()` 内的 `await` 抛出的 `ObjectDisposedException` 在 `async void` 中无法被任何 try-catch 捕获
- `DisposeAsync()` 内必须 try-catch 每个后台服务的 `StopAsync()`，确保一个服务的异常不影响其他服务的清理
- 三个后台服务必须实现 `_started` 标志，防止 Stop 后再次 Start 导致双帧循环

### 9.3 金手指功能说明

Core 层 `Cheat.cs` 保留（移植自 VirtuaNES 的 `CHEATCODE` / `GENIECODE` 类和 `CheatCodeProcess()` / `GenieCodeProcess()` 方法），但 **Server 层和 Web 层不暴露任何金手指功能**：

- 无 `CheatService` 实现类
- 无 `ICheatService` DI 注册
- 无 `CheatCodePanel` UI 组件
- 无相关 EmulatorHub 方法
- `NES.cs` 内部的 `m_CheatCode` / `m_GenieCode` 列表始终为空

---

## 十、NuGet 包依赖

```xml
<!-- YXS-NES-Blazor.Server.csproj 外部依赖 -->
<ItemGroup>
    <ProjectReference Include="..\VirtualNes.Core\VirtualNes.Core.csproj" />
</ItemGroup>
<ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
</ItemGroup>

<!-- 无额外 NuGet 包 -->
<!--
    Microsoft.AspNetCore.App 框架引用已包含:
    SignalR、DI、Configuration、Logging、Channel<T> 等所有需要的类型
-->
```

**依赖最小化原则：** Server 层不需要额外的 NuGet 包。`Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、`System.Threading.Channels` 等所有需要的类型。

---

> **文档版本：** v1.6 | **编写日期：** 2026-06-27 | **更新记录：** 2026-07-05 — Profile→User 重命名
