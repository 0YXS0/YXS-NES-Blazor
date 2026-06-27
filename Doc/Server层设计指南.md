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

| 属性 | 值 |
|------|-----|
| 项目名 | `YXS-NES-Blazor.Server` |
| 目标框架 | `net10.0` |
| 根命名空间 | `YXS_NES_Blazor.Server` |
| 项目引用 | `VirtualNes.Core` |
| 框架引用 | `Microsoft.AspNetCore.App` |

### 1.2 模块依赖图

```
┌─────────────┐  ┌─────────────┐  ┌─────────────────┐
│   Impl/     │  │  Services/  │  │     Hubs/       │
│             │  │             │  │                 │
│ SupporterImp│◄─┤NESHostSvc   │◄─┤ EmulatorHub     │
│ DebugerImpl │  │RoomService  │  │ MultiplayerHub  │
│ SoundBuffer │◄─┤AudioService │  │                 │
└─────────────┘  │RomStorage   │  └────────┬────────┘
                 │ConfigSvc    │           │
                 │SaveStateSvc │           │
                 │CheatService │           │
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

1. **所有服务注册为 Singleton** — Blazor Server 每个 Circuit 共享同一服务端，NES 实例全局唯一（单机模式）或按房间持有（联机模式）
2. **帧循环严格串行** — NES 核心非线程安全，所有 `EmulateFrame()` 调用必须通过单一 Timer 线程
3. **IO 异步化** — 文件操作使用 `async` 方法，但 NES 核心调用（`EmulateFrame`/`GetState`/`LoadState`）为同步
4. **配置热生效** — 音量、跳帧、静音等配置变更应即时反映到运行中的 NES 实例

---

## 二、Impl — 核心接口实现

### 2.1 SupporterImpl

**文件：** `Impl/SupporterImpl.cs`
**命名空间：** `YXS_NES_Blazor.Server.Impl`
**生命周期：** Singleton
**实现接口：** `VirtualNes.Core.ISupporterImpl`

**依赖注入：**
| 依赖 | 用途 |
|------|------|
| `IRomStorageService` | ROM 文件流操作 |
| `IConfigurationService` | 提供 `EmulatorConfig` 实例 |
| `ISaveStateService` | SRAM/DISK 文件读写 |
| `IWebHostEnvironment` | 获取 ContentRoot 路径 |

**方法实现策略：**

| ISupporterImpl 方法 | 实现策略 |
|---------------------|---------|
| `OpenRom(string fname)` | 将 `fname` 解析为 romId，调用 `IRomStorageService.OpenRomStreamAsync(romId).Result` |
| `GetRomPathInfo(string fname, out fullPath, out directPath)` | fullPath = ROM 文件完整路径；directPath = roms 目录路径；均从 RomStorageService 获取 |
| `OpenFile_DISKSYS()` | 检查 `{ContentRoot}/data/bios/DISKSYS.ROM`，不存在则返回 null（FDS 模拟需要用户提供 BIOS） |
| `SaveSRAMToFile(byte[], romName)` | 委托给 `ISaveStateService.SaveSRAM(romName, data)`，写入 `{ContentRoot}/data/save/{romName}.sav` |
| `SaveDISKToFile(byte[], romName)` | 委托给 `ISaveStateService.SaveDISK(romName, data)`，FDS 磁盘差异数据 |
| `Config { get }` | 返回 `IConfigurationService.GetConfig()` |
| `PrepareDirectory(string path)` | `Directory.CreateDirectory(path)` |
| `SaveFile(byte[], path, fileName)` | `File.WriteAllBytes(Path.Combine(path, fileName), data)` |
| `OpenFile(string path, string fileName)` | `File.OpenRead(Path.Combine(path, fileName))` |
| `TryGetMapperNo(ROM rom, out int mapperNo)` | 返回 false（暂不集成 ROM 数据库），由 Core 使用头文件中的 mapper 号 |
| `GetControllerState()` | 委托给 `IInputPollingService.GetAggregatedState()` |
| `SampleInput(uint frameCount)` | 空操作（输入由 SignalR 主动推送，无需轮询采样） |

**注意事项：**
- `OpenRom()` 是同步调用（NES 构造函数同步），但底层可能涉及异步文件 IO，建议在调用前确保文件已就绪
- `Config` getter 每次返回同一引用，使得 Core 层修改配置字段后立即生效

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
- NES 核心在构造和运行时频繁输出日志（Mapper 号、PRG/CHR 大小、SRAM 加载等），日志量约 10-20 条/次加载
- 使用结构化日志模板，避免字符串插值带来的性能开销

---

### 2.3 WebSoundDataBuffer

**文件：** `Impl/WebSoundDataBuffer.cs`
**命名空间：** `YXS_NES_Blazor.Server.Impl`
**生命周期：** Singleton
**实现接口：** `VirtualNes.Core.ISoundDataBuffer`

**内部数据结构：** 使用 `System.Threading.Channels.Channel<byte>` 作为无界通道

```
WriteByte(byte value)
    → _channel.Writer.TryWrite(value)

// 供 AudioLoopService 消费
IAsyncEnumerable<byte[]> ReadSamplesAsync(int sampleCount, CancellationToken ct)
    → 从 Channel 中读取 sampleCount 个字节，打包为 byte[]
```

**设计要点：**
- APU 调用 `WriteByte` 非常频繁（48000Hz × 8bit = 每秒 48000 次调用），`Channel<T>` 的无锁设计适合此场景
- `AudioLoopService` 以固定间隔（~42ms，即 2048 samples @ 48000Hz）批量消费
- Channel 设置 `SingleWriter = true`（APU 单线程写入）、`SingleReader = true`（AudioLoopService 单线程读取）以禁用内部锁
- 在 Reset/LoadState/Dispose 时需清空 Channel（`_channel.Writer.Complete()` + 重新创建）

---

## 三、Services — 业务服务

### 3.1 NESHostService — NES 主机服务

**文件：** `Services/NES/INESHostService.cs` + `NESHostService.cs`
**命名空间：** `YXS_NES_Blazor.Server.Services.NES`
**生命周期：** Singleton

#### 3.1.1 公共接口

```csharp
public interface INESHostService
{
    // === 生命周期 ===
    Task<RomHeaderInfo> LoadRomAsync(string romId, Stream romStream);
    void UnloadRom();
    void Pause();
    void Resume();
    void Reset();
    void SoftReset();

    // === 状态查询 ===
    bool IsRunning { get; }         // 是否正在执行帧循环
    bool IsRomLoaded { get; }       // 是否已加载 ROM
    bool IsPaused { get; }         // 是否暂停中
    uint FrameCount { get; }       // 当前帧计数
    RomHeaderInfo CurrentRomInfo { get; }
    double SpeedMultiplier { get; }

    // === 帧数据 ===
    byte[] GetCurrentFramePixels(); // 272×240 RGBA32
    event Action<byte[]> OnFrameReady;

    // === 控制 ===
    void SetControllerState(ControllerState state);
    void SetSpeedMultiplier(double multiplier);  // 1.0=正常, 2.0=2x, 0.5=半速
    void SetRenderMethod(EnumRenderMethod method);
    void SetVideoMode(bool pal);                 // true=PAL, false=NTSC

    // === 存档 (State 对象序列化) ===
    byte[] GetSaveState();
    void LoadSaveState(byte[] stateData);

    // === 音频 ===
    WebSoundDataBuffer SoundBuffer { get; }
}
```

#### 3.1.2 NES 实例封装

```
NESHostService 内部持有：
    NES _nes;                    // VirtualNes.Core.NES 实例
    byte[] _frameBuffer;         // 转换后的 RGBA 像素 (272*240*4 bytes)
    readonly object _nesLock = new();   // 保护 _nes 的读写操作

    // 状态标志
    volatile bool _isRunning;
    volatile bool _isPaused;
    volatile double _speedMultiplier = 1.0;
```

#### 3.1.3 LoadRomAsync 流程

```
1. 确保 Supporter.S 已初始化
2. 如果旧 NES 实例存在 → UnloadRom()
3. 将 romStream 内容写入临时文件（NES 构造函数要求文件路径）
4. new NES(tempFilePath)  // 同步调用，内部触发 Supporter.S 的所有回调
5. ppu.InitBuffer() 已在 NES 构造中调用
6. 解析 ROM 信息 → RomHeaderInfo
7. _isRomLoaded = true
```

**ROM 加载策略选择：**
- **方案 A（推荐）：** 将 ROM 字节写入临时文件，用文件路径构造 NES。简单可靠，但需要磁盘空间
- **方案 B：** 修改使用方式，通过 SupporterImpl.OpenRom() 返回 `MemoryStream`（从 RomStorageService 的内存缓存中获取）。避免磁盘 IO，但需要 RomStorageService 缓存 ROM 内容

**推荐方案 B**，ROM 上传后保留在内存中（ROM 文件通常 < 1MB），`OpenRom()` 直接返回 `new MemoryStream(cachedRomBytes)`。

#### 3.1.4 帧模拟执行 `Tick()`

由 `FrameTimerService` 定时调用，是帧循环的核心入口：

```
void Tick()
{
    if (!_isRomLoaded || _isPaused) return;

    lock (_nesLock)
    {
        // 1. 将控制器状态注入 PAD
        var state = _inputPolling.GetAggregatedState();
        _nes.pad.Sync(state);

        // 2. 执行一帧模拟
        _nes.EmulateFrame(true);
    }

    // 3. 帧缓冲转换 (可在锁外进行)
    ConvertFrameBuffer();

    // 4. 触发帧就绪事件
    OnFrameReady?.Invoke(_frameBuffer);
}
```

**倍速实现：** `FrameTimerService` 根据 `SpeedMultiplier` 调整每周期调用 `Tick()` 的次数。2x → 每定时周期调用 2 次 Tick。`FrameCount` 每次 Tick 后 +1。

#### 3.1.5 PPU 像素格式转换

NES 核心的 `ppu.GetScreenPtr()` 返回 `uint*`，每个 uint 是 **6 位调色板索引**（0-63），不是 RGBA。

转换流程：
```
对每个像素 (272×240):
    paletteIndex = screenPtr[i]
    r = NES_PALETTE[paletteIndex].R
    g = NES_PALETTE[paletteIndex].G
    b = NES_PALETTE[paletteIndex].B
    frameBuffer[i*4+0] = r  // R
    frameBuffer[i*4+1] = g  // G
    frameBuffer[i*4+2] = b  // B
    frameBuffer[i*4+3] = 255 // A
```

**NES 标准调色板**（64 色）内置在 `PPU.cs` 的 `CreateCOLORMAP()` 中（4 套不同配色的调色板表），选择默认配色（表 0），或者根据 `CfgGraphics.bPaletteFile` 加载自定义调色板。

由于 Core 的调色板数据在 `PPU.CreateCOLORMAP()` 生成的 byte 数组中（值 0x00-0x3F 为 64 色索引映射），完整 RGB 值需查标准 NES 色表。**Server 层需内嵌一份 64 色的 RGB 数组。**

#### 3.1.6 线程安全策略

```
操作                     锁保护
─────────────────────    ──────────
Tick()                  _nesLock (全部)
GetSaveState()          _nesLock  (读取 NES 内部状态)
LoadSaveState()         _nesLock  (修改 NES 内部状态)
LoadRomAsync()          _nesLock  (替换 _nes 实例)
GetCurrentFramePixels() 无锁 (_frameBuffer 在锁外替换)
Reset/SoftReset()       _nesLock
Dispose                 _nesLock
```

`GetCurrentFramePixels()` 返回 `_frameBuffer` 的快照副本（`byte[]` clone），避免外部修改。

---

### 3.2 FrameTimerService — 帧循环定时器

**文件：** `Services/Background/FrameTimerService.cs`
**生命周期：** IHostedService (Singleton)
**依赖：** `INESHostService`

**核心逻辑：**

```
定时器间隔 = 1000ms / 60fps ≈ 16.67ms (NTSC) 或 20ms (PAL)

每 Tick:
    if (NES 未运行或暂停) return;

    int framesToRun = (int)Math.Ceiling(nesHost.SpeedMultiplier);
    for (int i = 0; i < framesToRun; i++)
        nesHost.Tick();
```

**高精度定时器选项：**
- **方案 A：** `System.Threading.Timer` — 足够满足 60fps 需求，简单可靠
- **方案 B：** `PeriodicTimer` (.NET 6+) — 异步友好
- **推荐：** `PeriodicTimer` — 与 ASP.NET Core 的异步模型更好集成

**跳帧逻辑：**
当 `CfgEmulator.bAutoFrameSkip` 为 true 时：
- 如果上次 Tick 执行耗时超过 1 帧时间 → 累积的延迟帧数 → 后续 Tick 跳过视频输出（内部标记 `bDraw = false`）但继续模拟 CPU
- 跟踪帧预算：理想间隔 16.67ms，实际间隔超出部分在下一次补偿

---

### 3.3 AudioLoopService — 音频循环服务

**文件：** `Services/Background/AudioLoopService.cs`
**生命周期：** IHostedService (Singleton)
**依赖：** `INESHostService`, `IAudioService`, `IHubContext<EmulatorHub, IEmulatorClient>`

**核心逻辑：**

```
每 ~42ms (2048 samples @ 48000Hz) 循环:

1. 从 WebSoundDataBuffer 读取约 2048 字节 PCM 数据
2. 如果启用了单机模式 → 通过 EmulatorHub 推送给连接的客户端
3. 联机模式下 → 由 RoomService 将音频与画面帧绑定后广播
```

**注意：** 音频采集速率应与 APU 的采样率设置匹配。APU 通过 `CfgSound.nRate` 和 `CfgSound.nBits` 决定输出参数，AudioLoopService 需监听配置变更动态调整采集块大小。

---

### 3.4 InputPollingService — 输入轮询服务

**文件：** `Services/Background/InputPollingService.cs`
**生命周期：** Singleton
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

**连接断开清理：** 当 SignalR `OnDisconnectedAsync` 触发时调用 `RemoveConnection(connectionId)`。如果该玩家已分配到 Player N（联机模式），同时需要通知 RoomService 将 Player N 位置标记为"等待重连"。

**单机 vs 联机：**
- 单机模式：只有一个 connection（当前用户），P1 输入映射到 `raw0`
- 联机模式：每个 connection 的 playerIndex 由房间的玩家分配决定

---

### 3.5 RoomService — 房间管理服务

**文件：** `Services/Room/IRoomService.cs` + `RoomService.cs` + `NESInstanceManager.cs`
**生命周期：** Singleton

#### 3.5.1 房间数据结构

```
class GameRoom
{
    string RoomId;                    // GUID 前 8 位
    string RoomName;
    string Password;                  // null = 公开
    int MaxPlayers;                   // 2-4
    DateTime CreatedAt;

    RoomState State;                  // Waiting / Playing / Paused
    string HostConnectionId;
    string RomId;                     // 从 ROM 库选择的 ID

    List<PlayerSlot> Slots;           // Player 1-4 分配
    List<string> SpectatorIds;        // 观战者连接 ID
    string CurrentGame;               // 游戏名称

    // 联机同步
    Queue<FrameDataPayload> FrameHistory;  // 最近 N 帧用于重传
    long SyncedFrameCount;
}

enum RoomState { Waiting, Playing, Paused, Closing }

class PlayerSlot
{
    int PlayerIndex;                 // 0-3 (对应 Player 1-4)
    string ConnectionId;             // SignalR ConnectionId
    string Nickname;
    long LastInputFrame;             // 最后收到输入的帧号
    bool IsConnected;
}
```

#### 3.5.2 RoomService 公共方法

| 方法 | 说明 |
|------|------|
| `Task<RoomInfo> CreateRoomAsync(string connId, CreateRoomRequest req)` | 创建房间，房主加入 Player 1 |
| `Task<RoomInfo> JoinRoomAsync(string connId, JoinRoomRequest req)` | 加入已有房间 |
| `Task LeaveRoomAsync(string connId)` | 离开房间；房主离开 → 转移房主或解散 |
| `List<RoomListItem> GetRoomList()` | 公开房间列表（过滤私有） |
| `RoomInfo GetRoomInfo(string roomId)` | 单个房间详情 |
| `Task KickPlayerAsync(string roomId, string targetConnId, string requestorConnId)` | 房主踢人 |
| `Task AssignPlayerSlotAsync(string roomId, string connId, int slotIndex)` | 房主调整玩家分配 |
| `Task StartGameAsync(string roomId, string connId)` | 房主开始游戏（加载 ROM → 开始模拟） |
| `Task PauseGameAsync(string roomId)` | 暂停 |
| `Task ResumeGameAsync(string roomId)` | 继续 |

#### 3.5.3 联机帧循环

由 `FrameTimerService` 驱动，当联机模式激活时，调用 `RoomService.TickAllRooms()`：

```
TickAllRooms():
    foreach room in _rooms.Values:
        if room.State != RoomState.Playing: continue;

        // 1. 收集输入 (超时 16ms)
        var inputs = CollectInputs(room);

        // 2. 聚合
        var mergedState = MergeToControllerState(inputs, room.Slots);

        // 3. 模拟
        var nesInstance = _instanceManager.Get(room.RoomId);
        nesInstance.SetControllerState(mergedState);
        nesInstance.Tick();  // 包含 EmulateFrame + 帧缓冲转换

        // 4. 编码
        var framePixels = nesInstance.GetCurrentFramePixels();
        var audioSamples = _audioService.CollectSamples(sampleCount);
        var payload = _frameEncoder.Encode(framePixels, audioSamples, quality);

        // 5. 广播
        await _hubContext.Clients.Group(room.RoomId).FrameReceived(payload);
```

#### 3.5.4 输入收集超时策略

```
CollectInputs(room):
    foreach slot in room.Slots:
        if slot.IsConnected && HasNewInput(slot.ConnectionId):
            use latest input
        else:
            use previous frame input (last known good)
            如果连续缺失 > 60 帧 → 标记 slot.IsConnected = false
```

#### 3.5.5 断线处理

- Guest 断线：其 PlayerSlot 标记 `IsConnected = false`，保留位置等待重连（2 分钟超时后释放）
- Host 断线：将房主权限转移给第一个在线的 Guest；如果无人在线 → 解散房间
- 重连：客户端携带之前的 ConnectionId 重新 JoinRoom，恢复 PlayerSlot 分配

---

### 3.6 NESInstanceManager — NES 实例工厂

**文件：** `Services/Room/NESInstanceManager.cs`
**生命周期：** Singleton

```
内部数据结构:
    ConcurrentDictionary<string, INESHostService> _instances;

方法:
    INESHostService GetOrCreate(string roomId, string romId)
        → 如果已存在 → 返回
        → 否则: new NESHostService_instance, LoadRomAsync(romId), 存入字典, 返回

    void Destroy(string roomId)
        → 获取实例, UnloadRom, 从字典移除

    INESHostService GetSinglePlayer()
        → 返回或创建单机模式实例 (特殊 key: "__single__")
```

**单机 vs 联机实例分离：**
- 单机使用专用实例（key = `__single__`）
- 联机每个房间一个独立实例

---

### 3.7 RomStorageService — ROM 存储服务

**文件：** `Services/RomStorage/IRomStorageService.cs` + `RomStorageService.cs`
**生命周期：** Singleton
**依赖：** `IWebHostEnvironment`

#### 3.7.1 公共接口

```csharp
public interface IRomStorageService
{
    Task<RomUploadResult> UploadRomAsync(string fileName, Stream fileStream);
    Task<Stream> OpenRomStreamAsync(string romId);
    List<RomFileInfo> GetRomList();
    RomFileInfo GetRomInfo(string romId);
    Task DeleteRomAsync(string romId);
    RomHeaderInfo ParseRomHeader(string romId);
    byte[] GetRomBytes(string romId);       // 内存缓存访问
}
```

#### 3.7.2 存储策略

```
{ContentRoot}/data/roms/
    {guid}.nes              — ROM 文件
    roms_metadata.json      — 元数据索引

roms_metadata.json:
[
    {
        "Id": "a1b2c3d4",
        "FileName": "SuperMarioBros.nes",
        "FileSize": 40976,
        "UploadedAt": "2026-06-27T12:00:00Z",
        "HeaderInfo": {
            "GameName": "Super Mario Bros",
            "MapperNo": 0,
            "PROM_Size": 2,     // 2 × 16KB = 32KB PRG
            "CROM_Size": 1,     // 1 × 8KB = 8KB CHR
            "Mirroring": "Horizontal",
            "CRC32": "D445F698",
            "Region": "NTSC",
            "IsVsUnisystem": false,
            "IsFDS": false
        }
    }
]
```

#### 3.7.3 ROM 上传流程

```
UploadRomAsync(fileName, stream):
    1. 读取全部字节 → byte[] romBytes
    2. 验证 iNES 头 ("NES" + 0x1A) / FDS 头 / NSF 头
    3. 生成 romId = Guid.NewGuid().ToString("N")[..8]
    4. 写入 {ContentRoot}/data/roms/{romId}.nes
    5. 临时构造 ROM 对象解析头部 → RomHeaderInfo
    6. 缓存 romBytes 到内存 (_romCache[romId] = romBytes)
    7. 更新 roms_metadata.json
    8. 返回 RomUploadResult { RomId, HeaderInfo }
```

#### 3.7.4 ROM 信息解析（不创建 NES 实例）

`ParseRomHeader()` 仅解析 iNES 头的 16 字节：

```csharp
public RomHeaderInfo ParseRomHeader(byte[] first16KB)
{
    // iNES 头：4 字节 ID + 1 字节 PRG 大小 + 1 字节 CHR 大小 + 1 字节控制1 + 1 字节控制2 + 8 字节保留
    var header = NESHEADER.Read(first16KB.AsSpan());
    
    return new RomHeaderInfo
    {
        IsValid = header.CheckValid(),
        MapperNo = (header.control1 >> 4) | (header.control2 & 0xF0),
        PrgRomSize = header.PRG_PAGE_SIZE * 16,    // KB
        ChrRomSize = header.CHR_PAGE_SIZE * 8,     // KB
        HasSRAM = (header.control1 & 0x02) != 0,
        Mirroring = (header.control1 & 0x01) != 0 ? "Vertical" : "Horizontal",
        FourScreen = (header.control1 & 0x08) != 0,
        HasTrainer = (header.control1 & 0x04) != 0,
        IsVsUnisystem = (header.control2 & 0x01) != 0,
    };
}
```

---

### 3.8 ConfigurationService — 配置管理服务

**文件：** `Services/Configuration/IConfigurationService.cs` + `ConfigurationService.cs`
**生命周期：** Singleton
**依赖：** `IWebHostEnvironment`

```
内部数据:
    EmulatorConfig _config;           // 运行时配置（Core 直接引用）
    readonly string _configFilePath;  // {ContentRoot}/data/config/emulator.json

方法:
    EmulatorConfig GetConfig()                    → 返回 _config 引用
    void SaveConfig()                             → JSON 序列化到文件
    void LoadConfig()                             → 从文件反序列化
    void ResetToDefaults()                        → _config = new EmulatorConfig()
    void UpdateConfig(Action<EmulatorConfig> apply) → apply(_config); SaveConfig()
```

**配置变更通知：** 修改 `_config` 的字段后，由于 SupporterImpl.Config 返回同一引用，Core 层在下一次 `SoundSetup()` 或帧循环中自动感知变更。音量等实时变更项需要额外调用 `apu.SoundSetup()`。

---

### 3.9 SaveStateService — 存档管理服务

**文件：** `Services/SaveState/ISaveStateService.cs` + `SaveStateService.cs`
**生命周期：** Singleton

#### 3.9.1 公共接口

```csharp
public interface ISaveStateService
{
    // 即时存档 (State 序列化数据)
    void SaveToSlot(string romId, int slotIndex, byte[] stateData);
    byte[] LoadFromSlot(string romId, int slotIndex);
    void DeleteSlot(string romId, int slotIndex);
    List<SaveSlotInfo> GetSlotsForRom(string romId);

    // SRAM 电池存档
    void SaveSRAM(string romName, byte[] sramData);
    byte[] LoadSRAM(string romName);

    // FDS 磁盘存档
    void SaveDISK(string romName, byte[] diskData);

    // 导出/导入
    byte[] ExportSlot(string romId, int slotIndex);     // 返回完整 .vns 文件字节
    void ImportSlot(string romId, int slotIndex, byte[] data);
}
```

#### 3.9.2 存储路径

```
{ContentRoot}/data/
    state/
        {romId}_slot{0..9}.vns
        {romId}_meta.json       ← 槽位元数据 (缩略图引用、时间戳)
    save/
        {romName}.sav            ← SRAM 电池存档
        {romName}.dsk            ← FDS 磁盘差异
```

#### 3.9.3 存档文件格式（.vns）

```
.vns 文件 = State.ToBytes() 直接序列化:
    BLOCKHDR "VirtuaNES ST" (12字节 ID + 版本 + 扩展信息)
    各 BLOCKHDR: REG DATA, RAM DATA, MMU DATA, MMC DATA, CTR DATA, SND DATA, DISKDATA, EXCTRDAT
```
格式与 Core 层的 `State.ToBytes()` 输出完全一致，确保与原版 VirtuaNES 互操作。

---

### 3.10 AudioService — 音频管理服务

**文件：** `Services/Audio/IAudioService.cs` + `AudioService.cs`
**生命周期：** Singleton
**依赖：** `INESHostService`

```
职责:
    - 持有 WebSoundDataBuffer 引用，管理音频采集
    - 供 AudioLoopService 获取待发送的音频块
    - 管理声道静音/音量配置（直接修改 CfgSound.nVolume[] / 内部静音标志）

方法:
    void SetMute(int channel, bool muted)
    void SetVolume(int channel, int volume)    // 0-200
    byte[] CollectSamples(int count)            // 从 SoundBuffer 取 count 字节
    void ResetBuffer()                          // 清空音频缓冲
```

---

### 3.11 CheatService — 金手指管理服务

**文件：** `Services/Cheat/ICheatService.cs` + `CheatService.cs`
**生命周期：** Singleton
**依赖：** `INESHostService`

```csharp
public interface ICheatService
{
    void AddCheatCode(CheatCodeEntry entry);
    void RemoveCheatCode(int index);
    void ToggleCheatCode(int index, bool enabled);
    void ClearAll();
    List<CheatCodeEntry> GetAll();

    // Game Genie
    void AddGenieCode(string code);
    void RemoveGenieCode(int index);
    void ClearGenieCodes();
}
```

**实现：** 直接操作 NES 内部的 `m_CheatCode` 和 `m_GenieCode` 列表。`CheatCodeProcess()` 每帧自动由 `EmulateFrame()` 调用，无需额外处理。

---

## 四、Hubs — SignalR 实时通信

### 4.1 EmulatorHub — 单机模拟器 Hub

**文件：** `Hubs/EmulatorHub.cs`
**路由：** `/hubs/emulator`
**依赖：** `INESHostService`, `IRomStorageService`, `ISaveStateService`, `IConfigurationService`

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
        → byte[] data = SaveStateService.SaveToSlot(romId, slot, NesHost.GetSaveState())
        → Clients.Caller.SaveStateReady(slot, data)

    Task LoadSaveState(int slot)
        → byte[] data = SaveStateService.LoadFromSlot(romId, slot)
        → NesHost.LoadSaveState(data)

    Task SetSpeed(double multiplier)
        → NesHost.SetSpeedMultiplier(multiplier)

    Task RequestFrame()         // 手动请求帧 (暂停时单帧步进)
        → NesHost.Tick(); Clients.Caller.FrameReady(framePixels)

客户端回调 (服务端→客户端):
    FrameReady(byte[] pixelData)
    AudioReady(byte[] audioData)
    RomLoaded(RomHeaderInfo info)
    Error(string message)
```

### 4.2 MultiplayerHub — 多人联机 Hub

**文件：** `Hubs/MultiplayerHub.cs`
**路由：** `/hubs/multiplayer`
**依赖：** `IRoomService`

```
服务端方法:
    Task<RoomInfo> CreateRoom(CreateRoomRequest req)
    Task<RoomInfo> JoinRoom(JoinRoomRequest req)
    Task LeaveRoom(string roomId)
    Task<List<RoomListItem>> GetRoomList()
    Task SendInput(string roomId, GameInputPayload input)
    Task SendChat(string roomId, string message)
    Task KickPlayer(string roomId, string playerConnId)
    Task AssignSlot(string roomId, string connId, int slotIndex)

客户端回调 (服务端→房间内客户端):
    RoomUpdated(RoomInfo room)
    PlayerJoined(PlayerInfo player)
    PlayerLeft(string playerId)
    FrameReceived(FrameDataPayload frame)
    ChatMessageReceived(string senderId, string message)
    HostChanged(string newHostId)
    Error(string message)

连接生命周期:
    OnConnectedAsync()
        → (不自动加入房间)
    OnDisconnectedAsync(Exception? ex)
        → RoomService.LeaveRoomAsync(Context.ConnectionId)
        → InputPolling.RemoveConnection(Context.ConnectionId)
```

---

## 五、Models — 数据传输对象

### 5.1 Room 相关

```csharp
// Models/Room/RoomInfo.cs
class RoomInfo
{
    string RoomId;
    string RoomName;
    int MaxPlayers;
    int CurrentPlayers;
    bool IsPrivate;
    string GameName;
    string RomId;
    string HostConnectionId;
    RoomState State;              // Waiting / Playing / Paused
    List<PlayerSlot> Slots;
    DateTime CreatedAt;
}

// Models/Room/RoomListItem.cs
class RoomListItem
{
    string RoomId;
    string RoomName;
    int Players;
    int MaxPlayers;
    bool HasPassword;
    string GameName;
    DateTime CreatedAt;
}

// Models/Room/CreateRoomRequest.cs
class CreateRoomRequest
{
    string RoomName;
    int MaxPlayers;              // 2-4
    bool IsPrivate;
    string Password;             // null if public
    string RomId;                // ROM library ID or null (will choose later)
}

// Models/Room/JoinRoomRequest.cs
class JoinRoomRequest
{
    string RoomId;
    string Password;
}

// Models/Room/PlayerInfo.cs
class PlayerInfo
{
    string ConnectionId;
    string Nickname;
    int PlayerIndex;             // 0-3 (-1 = spectator)
    bool IsConnected;
}

// Models/Room/PlayerSlot.cs
class PlayerSlot
{
    int SlotIndex;               // 0-3
    string ConnectionId;         // null = open slot
    string Nickname;
    bool IsConnected;
    long LastInputFrame;
}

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
    long FrameCount;             // 客户端期望的帧号
    int? ZapperX;                // 光枪 X 坐标 (0-255)
    int? ZapperY;                // 光枪 Y 坐标 (0-239)
}

// Models/Game/FrameDataPayload.cs
class FrameDataPayload
{
    long FrameCount;
    byte[] PixelData;            // JPEG 或 RGBA
    int Width;                   // 272
    int Height;                  // 240
    string Encoding;             // "jpeg_q80", "jpeg_q50", "rgba"
    byte[] AudioData;            // PCM 音频 (可选)
    int AudioSampleRate;
    int AudioChannels;
}

// Models/Game/GameSessionInfo.cs
class GameSessionInfo
{
    string RomId;
    string GameName;
    int MapperNo;
    string Region;               // NTSC / PAL
    DateTime StartedAt;
    long TotalFrames;
}

// Models/Game/GameSpeed.cs
enum GameSpeed { Normal = 1, Double = 2, Triple = 3, Quad = 4 }
```

### 5.3 Storage 相关

```csharp
// Models/Storage/RomFileInfo.cs
class RomFileInfo
{
    string RomId;
    string FileName;
    long FileSize;
    string GameName;
    DateTime UploadedAt;
    RomHeaderInfo HeaderInfo;
}

// Models/Storage/RomUploadResult.cs
class RomUploadResult
{
    bool Success;
    string RomId;
    string ErrorMessage;
    RomHeaderInfo HeaderInfo;
}

// Models/Storage/SaveSlotInfo.cs
class SaveSlotInfo
{
    int SlotIndex;
    DateTime SavedAt;
    long FrameCount;
    string GameName;
    string RomId;
    int FileSize;
    bool HasScreenshot;
}

// Models/Storage/RomHeaderInfo.cs
class RomHeaderInfo
{
    bool IsValid;
    string GameName;
    int MapperNo;
    int PrgRomSize;              // KB
    int ChrRomSize;              // KB
    bool HasSRAM;
    bool HasTrainer;
    string Mirroring;            // "Horizontal" / "Vertical" / "FourScreen"
    uint CRC32;
    string Region;               // "NTSC" / "PAL"
    bool IsVsUnisystem;
    bool IsFDS;
    bool IsNSF;
}
```

### 5.4 Config 相关

```csharp
// Models/Config/AppSettings.cs
class AppSettings
{
    string RomStoragePath;
    string SaveStoragePath;
    string StateStoragePath;
    string DefaultRegion;           // "NTSC" / "PAL"
    double DefaultVolume;           // 0.0-2.0, default 1.0
    int MaxSaveSlots;
}

// Models/Config/KeyMapping.cs
class KeyMapping
{
    string KeyCode;                  // 浏览器 KeyboardEvent.code
    EnumButtonType NesButton;       // 映射到 NES 按钮
}

// Models/Config/ControllerProfile.cs
class ControllerProfile
{
    string Name;
    Dictionary<int, EnumButtonType> KeyMap;  // keyCode → NES button
    int RapidA;                     // 连发速率 (0=off, 1=10fps, 2=15fps, 3=20fps, 4=30fps)
    int RapidB;
}
```

---

## 六、Utilities — 工具类

### 6.1 FrameBufferEncoder

**文件：** `Utilities/FrameBufferEncoder.cs`
**职责：** 将 RGBA 像素数据编码为 JPEG/PNG/原始数据

```
方法:
    byte[] EncodeToJpeg(byte[] rgba, int width, int height, int quality)
    byte[] EncodeToPng(byte[] rgba, int width, int height)
    byte[] WrapRaw(byte[] rgba, int width, int height)   // 仅打包元信息

使用方案:
    - JPEG 编码: 使用 SkiaSharp (需添加 NuGet 包) 或 System.Drawing.Common
    - 或使用纯 C# JPEG 编码器 (如参考 JpegEncoder 开源实现)
```

### 6.2 KeyMappingConverter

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

可配置: 通过 InputConfigPanel.razor 自定义，持久化到 CfgController.nButton[player][64]
```

### 6.3 GamepadStateConverter

**文件：** `Utilities/GamepadStateConverter.cs`
**职责：** 浏览器 Gamepad API 状态 → `EnumButtonType` 标志

```
标准游戏手柄映射:
    axes[0] < -0.5 → LEFT
    axes[0] >  0.5 → RIGHT
    axes[1] < -0.5 → UP
    axes[1] >  0.5 → DOWN
    buttons[0]     → A (Xbox: A / PS: Cross)
    buttons[1]     → B (Xbox: B / PS: Circle)
    buttons[8]     → SELECT (Xbox: View / PS: Share)
    buttons[9]     → START (Xbox: Menu / PS: Options)
    buttons[12]    → UP (D-Pad Up)
    buttons[13]    → DOWN (D-Pad Down)
    buttons[14]    → LEFT (D-Pad Left)
    buttons[15]    → RIGHT (D-Pad Right)
```

### 6.4 RomParser

**文件：** `Utilities/RomParser.cs`
**职责：** 解析 iNES/FDS/NSF ROM 头部，不创建 NES 实例

```
方法:
    RomHeaderInfo ParseHeader(byte[] romBytes)
    uint ComputeCRC32(byte[] data, int offset, int length)
    string DetectRegion(string fileName)    // "(E)" / "(Europe)" → PAL

特殊处理:
    - FDS 头: "FDS" + 0x1A, diskno = PRG_PAGE_SIZE
    - NSF 头: "NESM" + 0x1A, 128 字节 NSF 头
    - VS-Unisystem: control2 & 0x01
```

### 6.5 NESPalette

**文件：** `Utilities/NESPalette.cs`
**职责：** 64 色 NES 标准调色板 RGB 值

```
内部: 静态 64×3 字节数组，存储 64 色对应的 R、G、B

索引 → RGB:
    palette[0]  = (84, 84, 84)    // 灰
    palette[1]  = (0, 30, 116)    // 深蓝
    palette[2]  = (8, 16, 144)    // 蓝
    ...
    palette[63] = (252, 252, 252)  // 白

使用: FrameBufferEncoder 和 NESHostService.ConvertFrameBuffer() 使用此表
```

---

## 七、Extensions — DI 注册

### 7.1 ServiceCollectionExtensions

**文件：** `Extensions/ServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddNesEmulatorServices(this IServiceCollection services)
{
    // === Impl (核心接口实现) ===
    services.AddSingleton<WebSoundDataBuffer>();
    services.AddSingleton<SupporterImpl>();
    services.AddSingleton<DebugerImpl>();

    // === Services ===
    services.AddSingleton<INESHostService, NESHostService>();
    services.AddSingleton<IConfigurationService, ConfigurationService>();
    services.AddSingleton<IRomStorageService, RomStorageService>();
    services.AddSingleton<ISaveStateService, SaveStateService>();
    services.AddSingleton<IAudioService, AudioService>();
    services.AddSingleton<ICheatService, CheatService>();

    // 房间管理
    services.AddSingleton<IRoomService, RoomService>();
    services.AddSingleton<NESInstanceManager>();

    // 输入轮询 (单例，所有 Circuit 共享)
    services.AddSingleton<IInputPollingService, InputPollingService>();

    // === Background Services ===
    services.AddHostedService<FrameTimerService>();
    services.AddHostedService<AudioLoopService>();

    // === Utilities ===
    services.AddSingleton<FrameBufferEncoder>();

    return services;
}
```

### 7.2 CoreIntegrationExtensions

**文件：** `Extensions/CoreIntegrationExtensions.cs`

```csharp
public static IApplicationBuilder InitializeNesCore(this IApplicationBuilder app)
{
    // 初始化顺序很重要：
    // 1. 先初始化 Debuger（日志可用）
    var debuger = app.ApplicationServices.GetRequiredService<DebugerImpl>();
    VirtualNes.Core.Debug.Debuger.Setup(debuger);

    // 2. 加载配置
    var configService = app.ApplicationServices.GetRequiredService<IConfigurationService>();
    configService.LoadConfig();

    // 3. 初始化 Supporter（依赖 Config 已加载）
    var supporter = app.ApplicationServices.GetRequiredService<SupporterImpl>();
    VirtualNes.Core.Supporter.Setup(supporter);

    // 4. 确保数据目录存在
    var env = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>();
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "roms"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "save"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "state"));
    Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "data", "config"));

    return app;
}
```

---

## 八、线程安全与并发模型

### 8.1 全局并发模型

```
                              ┌────────────────────┐
                              │   FrameTimerService │  单线程 Timer
                              │   (唯一帧循环线程)    │
                              └──────────┬─────────┘
                                         │ Tick()
                                         ▼
                              ┌────────────────────┐
                              │   NESHostService    │  _nesLock 保护
                              │   NES 实例           │
                              │   EmulateFrame()    │
                              └──────────┬─────────┘
                                         │ 帧就绪事件
              ┌──────────────────────────┼──────────────────────┐
              ▼                          ▼                       ▼
    ┌─────────────────┐   ┌─────────────────┐   ┌─────────────────────┐
    │ OnFrameReady     │   │ WebSoundDataBuffer│  │ SignalR HubContext   │
    │ → 复制帧缓冲     │   │ Channel<byte>     │   │ → 广播给客户端       │
    │ (无锁)           │   │ (无锁 SPSC)       │   │ (线程安全)           │
    └─────────────────┘   └─────────────────┘   └─────────────────────┘

  SignalR 消息线程:
  ┌──────────────────────────────────────────────────┐
  │ Hub.OnSendInput()  →  InputPolling.SetInput()     │
  │ Hub.OnPause()      →  NesHost.Pause() (_nesLock)  │
  │ Hub.OnLoadState()  →  NesHost.LoadSaveState()     │
  └──────────────────────────────────────────────────┘
```

### 8.2 关键锁策略

| 资源 | 保护方式 | 原因 |
|------|----------|------|
| NES 实例 (EmulateFrame/GetState/LoadState) | `lock(_nesLock)` | NES 核心完全非线程安全 |
| WebSoundDataBuffer | `Channel<byte>` SPSC | 高吞吐量，避免锁竞争 |
| RoomService._rooms | `ConcurrentDictionary` | 多连接并发操作房间 |
| InputPollingService._inputs | `ConcurrentDictionary` | 多 SignalR 线程并发写入 |
| ConfigurationService._config | 读无锁 / 写交换引用 | 配置读取频繁，写入罕见 |
| RomStorageService._romCache | `ConcurrentDictionary` | 上传/访问并发 |

### 8.3 死锁预防

- Timer 回调中不要 `await` Hub 方法（使用 `_ = Task.Run(() => hubContext.Clients.All.SendAsync(...))` 或 fire-and-forget）
- Hub 方法中调用 NES 操作时，使用 `Task.Run(() => { lock(_nesLock) { ... } })` 避免阻塞 SignalR 消息循环
- 帧循环（Timer）永远不在锁内等待外部输入

---

## 九、生命周期与状态机

### 9.1 NESHostService 状态机

```
                    LoadRomAsync()
    [Idle] ─────────────────────────→ [Loaded]
      │                                  │
      │                                  ├── Resume() → [Running]
      │                                  │                  │
      │                                  │                  ├── Pause() → [Paused]
      │                                  │                  │              │
      │                                  │                  │←─ Resume() ─┘
      │                                  │                  │
      │                                  │                  ├── Reset() → [Loaded]
      │                                  │                  │
      │                                  │←── UnloadRom() ──┘
      │←─────────────────────────────────┘
    [Idle]
```

### 9.2 房间状态机

```
    CreateRoom()
    [Waiting] ──────────────────────→ 等待玩家加入
      │                                    │
      │ StartGame()                        │ JoinRoom()
      ▼                                    ▼
    [Playing]  ←── Resume() ── [Paused]   成员满 → 开始倒计时
      │              ▲              │
      │              └── Pause() ───┘
      │
      │ AllPlayersLeave()
      ▼
    [Closing] → 清理 NES 实例 → 移除房间
```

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

<!-- 可选 NuGet 包 (按需添加) -->
<!--
    SkiaSharp                           — JPEG/PNG 编码 (跨平台)
    System.Threading.Channels           — 已在框架中内置
    Microsoft.AspNetCore.SignalR.Core   — 已在框架引用中
-->
```

**依赖最小化原则：** Server 层几乎不需要额外的 NuGet 包。`Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、IHostedService 等所有需要的类型。仅在需要 JPEG 编码时考虑 SkiaSharp（推荐）或 `System.Drawing.Common`（仅 Windows）。
