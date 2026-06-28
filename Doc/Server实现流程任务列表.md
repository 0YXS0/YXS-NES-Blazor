# Server 层实现流程任务列表

> 基于 `架构设计.md` 第八章、`Server层设计指南.md`、`NES功能列表.md` 拆分。
> 共 46 项任务，分 6 个阶段，按依赖顺序排列。勾选 `[x]` 表示已完成。

---

## 阶段零：基础设施

> 工具类无依赖，可立即开始。为后续实现提供基础支持。

- [x] **0.1 创建 `Utilities/NESPalette.cs`**
  - **说明**：内嵌 64 色 NES 标准调色板 RGBA 值（静态 `byte[64, 4]` 数组）。供 NESHostService 帧缓冲转换和 FrameBufferEncoder 使用。
  - **依赖**：无

- [x] **0.2 创建 `Utilities/RomParser.cs`**
  - **说明**：解析 iNES/FDS/NSF ROM 头部（不创建 NES 实例），提供 `ParseHeader(byte[])` → `RomHeaderInfo`、`ComputeCRC32()`、`DetectRegion()`。
  - **依赖**：Models/Storage/RomHeaderInfo.cs（已定义）

- [x] **0.3 创建 `Utilities/KeyMappingConverter.cs`**
  - **说明**：浏览器 `KeyboardEvent.code` → `EnumButtonType` 转换。包含默认映射（ArrowUp→UP, KeyW→UP, KeyJ→B, KeyK→A 等）。
  - **依赖**：Core 的 `EnumButtonType`

- [x] **0.4 创建 `Utilities/GamepadStateConverter.cs`**
  - **说明**：浏览器 Gamepad API 状态 → `EnumButtonType` 标志位。标准手柄映射（Xbox/PS 按钮→NES 按钮，轴→方向键）。
  - **依赖**：Core 的 `EnumButtonType`

- [x] **0.5 创建 `Utilities/FrameBufferEncoder.cs`**
  - **说明**：RGBA 像素数据编码为 JPEG/PNG/原始数据。提供 `EncodeToJpeg(byte[], width, height, quality)`、`EncodeToPng()`、`WrapRaw()`。JPEG 编码可用 SkiaSharp 或纯 C# 实现。
  - **依赖**：可选 SkiaSharp NuGet

- [x] **0.6 创建 `Utilities/AudioResampler.cs`**
  - **说明**：音频采样率转换（如 48000→44100 Hz），供 AudioService 按需调用。
  - **依赖**：无

---

## 阶段一：核心接口实现 + 基础服务

> 打通日志 → 配置 → ROM 存储 → 平台抽象层 → 音频缓冲 → 输入聚合。
> 完成后 `dotnet build YXS-NES-Blazor.Server` 应编译通过。

- [x] **1.1 实现 `Impl/DebugerImpl.cs`**
  - **文件**：`Impl/DebugerImpl.cs`
  - **实现接口**：`VirtualNes.Core.Debug.IDebugerImpl`
  - **依赖注入**：`ILogger<DebugerImpl>`
  - **说明**：`Log(string)` → `_logger.LogInformation("{Msg}", message)`，`LogError(string)` → `_logger.LogError("{Msg}", message)`。使用结构化日志模板避免字符串插值。
  - **依赖**：无（Core 接口已存在）

- [x] **1.2 实现 `Services/Configuration/ConfigurationService.cs`**
  - **文件**：`Services/Configuration/ConfigurationService.cs`
  - **实现接口**：`IConfigurationService`（已定义）
  - **DI**：`IWebHostEnvironment`
  - **说明**：持有 `EmulatorConfig _config`，`LoadConfig()` 从 `{ContentRoot}/data/config/emulator.json` 反序列化，`SaveConfig()` 序列化写回。`GetConfig()` 返回同一引用（Core 修改配置后立即生效）。`ResetToDefaults()` 新建默认配置。启动时需确保 `data/config/` 目录存在。
  - **依赖**：IConfigurationService（已定义）、Core 的 `EmulatorConfig`

- [x] **1.3 实现 `Services/RomStorage/RomStorageService.cs`**
  - **文件**：`Services/RomStorage/RomStorageService.cs`
  - **实现接口**：`IRomStorageService`（已定义）
  - **DI**：`IWebHostEnvironment`
  - **说明**：
    - `UploadRomAsync(fileName, stream)`：验证 iNES 头 `NES\x1A`，生成 romId（GUID 前 8 位），写入 `{ContentRoot}/data/roms/{romId}.nes`，内存缓存 romBytes（`ConcurrentDictionary`），更新 `roms_metadata.json` 索引。
    - `OpenRomStreamAsync(romId)`：从内存缓存返回 `MemoryStream`（ROM < 1MB，推荐方案 B）。
    - `GetRomList()` / `GetRomInfo()` / `DeleteRomAsync()`：操作元数据索引。
    - `ParseRomHeader()`：调用 RomParser 解析 16 字节 iNES 头。
    - `GetRomBytes()`：返回内存缓存字节。
  - **依赖**：IRomStorageService（已定义）、RomParser（0.2）

- [x] **1.4 实现 `Impl/SupporterImpl.cs`**
  - **文件**：`Impl/SupporterImpl.cs`
  - **实现接口**：`VirtualNes.Core.ISupporterImpl`
  - **DI**：`IRomStorageService`, `IConfigurationService`, `ISaveStateService`, `IWebHostEnvironment`, `IInputPollingService`
  - **说明**：12 个方法实现策略见 `Server层设计指南.md` 第 2.1 节：
    - `OpenRom()` → 从 RomStorageService 内存缓存获取 ROM 流
    - `GetRomPathInfo()` → 返回 ROM 完整路径和目录路径
    - `OpenFile_DISKSYS()` → 检查 `data/bios/DISKSYS.ROM`
    - `SaveSRAMToFile()` / `SaveDISKToFile()` → 委托给 SaveStateService
    - `Config` getter → 返回 `IConfigurationService.GetConfig()`
    - `PrepareDirectory()` / `SaveFile()` / `OpenFile()` → 直接文件 IO
    - `TryGetMapperNo()` → 返回 false（暂不集成 ROM 数据库）
    - `GetControllerState()` → 委托给 InputPollingService
    - `SampleInput()` → 空操作
  - **依赖**：DebugerImpl（1.1）、ConfigurationService（1.2）、RomStorageService（1.3）、InputPollingService（1.7）

- [x] **1.5 实现 `Impl/WebSoundDataBuffer.cs`**
  - **文件**：`Impl/WebSoundDataBuffer.cs`
  - **实现接口**：`VirtualNes.Core.ISoundDataBuffer`
  - **说明**：使用 `System.Threading.Channels.Channel<byte>` 作为无界通道（`SingleWriter=true, SingleReader=true`）。`WriteByte(byte)` → `_channel.Writer.TryWrite(value)`。提供 `ReadSamplesAsync(int sampleCount, CancellationToken)` → 从 Channel 读取 N 个字节打包返回。`ResetBuffer()` → `Writer.Complete()` + 重新创建 Channel。
  - **依赖**：无（Core 接口已存在）

- [x] **1.6 实现 `Services/Audio/AudioService.cs`**
  - **文件**：`Services/Audio/AudioService.cs`
  - **实现接口**：`IAudioService`（已定义）
  - **DI**：`WebSoundDataBuffer`, `INESHostService`
  - **说明**：持有 WebSoundDataBuffer 引用。`SetMute(channel, bool)` 操作内部静音标志。`SetVolume(channel, int)` 0-200。`CollectSamples(count)` → 从 SoundBuffer 取 count 字节。`ResetBuffer()` → 清空音频缓冲。
  - **依赖**：WebSoundDataBuffer（1.5）

- [x] **1.7 实现 `Services/Background/InputPollingService.cs`**
  - **文件**：`Services/Background/InputPollingService.cs`
  - **说明**：维护 `ConcurrentDictionary<string, ControllerState> _inputs`。`SetInput(connectionId, playerIndex, buttonFlags)` 更新字典。`GetAggregatedState()` 遍历字典合并各连接的 buttonFlags 到 `raw0/raw1/raw2/raw3`。`RemoveConnection(connectionId)` 清理断开连接。
  - **依赖**：Core 的 `ControllerState`

- [x] **1.8 实现 `Extensions/CoreIntegrationExtensions.cs`**
  - **文件**：`Extensions/CoreIntegrationExtensions.cs`
  - **说明**：`IApplicationBuilder.InitializeNesCore()` 扩展方法。初始化顺序：① `Debuger.Setup(debuger)` → ② `configService.LoadConfig()` → ③ `Supporter.Setup(supporter)` → ④ 确保 `data/` 子目录存在。
  - **依赖**：DebugerImpl（1.1）、ConfigurationService（1.2）、SupporterImpl（1.4）

---

## 阶段二：NES 实例 + 帧循环

> 模拟器核心跑起来——加载 ROM → 帧循环 → 画面输出 → 音频采集 → 存档。
> 完成后可编写控制台测试程序验证帧循环。

- [x] **2.1 实现 `Services/NES/NESHostService.cs`**
  - **文件**：`Services/NES/NESHostService.cs`
  - **实现接口**：`INESHostService`（已定义）
  - **DI**：`ILogger<NESHostService>`, `IRomStorageService`, `SupporterImpl`, `WebSoundDataBuffer`, `IInputPollingService`
  - **说明**：NES 实例封装，核心职责：
    - 持有 `NesCore _nes` + `byte[] _frameBuffer`（272×240×4 RGBA）+ `object _nesLock`
    - `LoadRomAsync(romId)` → 从 RomStorageService 获取 ROM 流 → 写临时文件 → `new NesCore(tempFilePath)` → 初始化帧缓冲
    - `Tick()` → lock(_nesLock) → `pad.Sync(state)`（聚合 InputPollingService + 直接状态 OR）→ `EmulateFrame(true)` → `ConvertFrameBuffer()`（unsafe 指针遍历，调色板索引→RGBA，查 NESPalette 表）→ 触发 `OnFrameReady`
    - `GetCurrentFramePixels()` → 返回 `_frameBuffer` 快照副本
    - `GetSaveState()` / `LoadSaveState()` → lock(_nesLock) 保护
    - `SetControllerState()` → 设置直接状态（与 InputPollingService 聚合 OR 合并）
    - `SetSpeedMultiplier()` → 0.25-4.0 倍速
    - `SetVideoMode()` → 反射调用 NES 内部方法（internal）
    - `SetRenderMethod()` → 直接调用 NES 公开方法
    - `Reset()` / `SoftReset()` / `Pause()` / `Resume()` / `UnloadRom()`
    - 实现 `IDisposable`：UnloadRom() → `_nes.Dispose()` → 清理临时文件
    - 状态机：Idle → Loaded → Running ⇄ Paused
    - Server 层 csproj 已添加 `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`（PPU 指针操作需要）
  - **依赖**：WebSoundDataBuffer（1.5）、InputPollingService（1.7）、SupporterImpl（1.4）、NESPalette（0.1）、IRomStorageService（1.3）
  - **完成时间**：2026-06-28

- [x] **2.2 实现 `Services/Background/FrameTimerService.cs`**
  - **文件**：`Services/Background/FrameTimerService.cs`
  - **生命周期**：`IHostedService`（Singleton）
  - **DI**：`INESHostService`（通过接口注入，`Tick()` 已添加至接口定义）
  - **说明**：
    - 使用 `PeriodicTimer` 驱动帧循环（外层检测间隔变更并重建 Timer，内层固定间隔执行帧模拟）
    - 默认 NTSC ~16.67ms（60fps），支持 PAL 20ms（50fps）。`FrameInterval` 属性动态切换 → 自动重建 PeriodicTimer
    - 倍速：`(int)Ceiling(SpeedMultiplier)` 次 Tick/周期（1x→1次, 2x→2次, 0.5x→隔周期）
    - 帧预算补偿：`Stopwatch.GetTimestamp()` 测量执行耗时 → 超出预算累积"帧债务"（上限 10 帧）→ 后续周期减少 Tick 次数；预算内逐步消减债务
    - ROM 未加载或暂停时跳过 Tick
    - `StopAsync` 取消令牌 → `WaitAsync` 等待循环任务退出
  - **依赖**：NESHostService（2.1）
  - **同时修改**：
    - `INESHostService.cs` — 接口新增 `void Tick()` 方法
    - `StubServices.cs` (Web) — `StubNESHostService` 补上 `Tick() { }` 空实现
  - **完成时间**：2026-06-28

- [x] **2.3 实现 `Services/Background/AudioLoopService.cs`**
  - **文件**：`Services/Background/AudioLoopService.cs`
  - **生命周期**：`IHostedService`（Singleton）
  - **DI**：`INESHostService`, `IAudioService`, `IHubContext<EmulatorHub, IEmulatorClient>`
  - **说明**：
    - 使用 `PeriodicTimer` 双层循环（外层检测采样参数变更重建 Timer，内层固定间隔采集推送）
    - 默认 2048 samples @ 48000Hz → ~42.67ms 间隔
    - `SampleRate` / `SamplesPerTick` 属性动态切换 → 自动重建 PeriodicTimer
    - `CollectAndPushAsync()` → `IAudioService.CollectSamples(count)` → `_hubContext.Clients.All.AudioReady(data)`
    - ROM 未加载或暂停时跳过采集
    - 异常容错：单次采集失败仅记录警告，不中断循环
    - `UpdateParameters(sampleRate, samplesPerTick)` 公开方法供配置变更调用
    - `StopAsync` 取消令牌 → `WaitAsync` 等待循环任务退出
  - **依赖**：NESHostService（2.1）、AudioService（1.6）、EmulatorHub（3.2）、IEmulatorClient（3.1）
  - **完成时间**：2026-06-28

- [x] **2.4 实现 `Services/SaveState/SaveStateService.cs`**
  - **文件**：`Services/SaveState/SaveStateService.cs`
  - **实现接口**：`ISaveStateService`（已定义）
  - **说明**：
    - 即时存档：10 个槽位（0-9），`SaveToSlot(romId, slotIndex, stateData)` → 写入 `{ContentRoot}/data/state/{romId}_slot{n}.vns`，格式与 `State.ToBytes()` 一致（BLOCKHDR "VirtuaNES ST"）
    - SRAM 电池存档：`SaveSRAM(romName, sramData)` → `{ContentRoot}/data/save/{romName}.sav`
    - FDS 磁盘：`SaveDISK(romName, diskData)` → `{ContentRoot}/data/save/{romName}.dsk`
    - 导出/导入：`ExportSlot()` → 返回完整 .vns 文件字节，`ImportSlot()` → 从字节恢复
    - 维护槽位元数据（`{romId}_meta.json`）：缩略图引用、时间戳
  - **依赖**：ISaveStateService（已定义）
  - **完成时间**：2026-06-28

- [x] **2.5 实现 `Services/Background/AutoSaveService.cs`**
  - **文件**：`Services/Background/AutoSaveService.cs`
  - **生命周期**：`IHostedService`（Singleton）
  - **DI**：`INESHostService`, `ISaveStateService`
  - **说明**：定时自动存档（每 N 分钟），保存到自动存档槽。
  - **依赖**：NESHostService（2.1）、SaveStateService（2.4）
  - **完成时间**：2026-06-28

---

## 阶段三：Hub + Web 对接

> SignalR Hub 实现 + DI 注册完成 + 替换 Stub 服务。
> 完成后 `dotnet run` 启动模拟器可玩（单机 MVP）。

- [x] **3.1 实现 `Hubs/IEmulatorClient.cs`**
  - **文件**：`Hubs/IEmulatorClient.cs`
  - **说明**：客户端回调接口。定义 `Task FrameReady(byte[])`, `Task AudioReady(byte[])`, `Task RomLoaded(RomHeaderInfo)`, `Task StateLoaded(byte[])`, `Task Error(string)`。
  - **依赖**：Models（已定义）
  - **完成时间**：2026-06-28（随 2.3 一并完成）

- [x] **3.2 实现 `Hubs/EmulatorHub.cs`**
  - **文件**：`Hubs/EmulatorHub.cs`
  - **路由**：`/hubs/emulator`
  - **DI**：`INESHostService`, `IRomStorageService`, `ISaveStateService`, `IConfigurationService`, `IInputPollingService`, `SupporterImpl`, `ILogger<EmulatorHub>`
  - **说明**：单机模式 Hub（`Hub<IEmulatorClient>` 强类型）。服务端方法：
    - `LoadRom(romId)` → `NesHost.LoadRomAsync()` → `Clients.Caller.RomLoaded(info)`
    - `SendInput(payload)` → `InputPolling.SetInput(Context.ConnectionId, playerIndex, flags)`
    - `Pause()` / `Resume()` / `Reset()` / `SoftReset()` → 委托 NESHostService
    - `RequestSaveState(slot)` → `_supporter.CurrentRomId` → `_nesHost.GetSaveState()` → `_saveStateService.SaveToSlot()` → `Clients.Caller.StateLoaded()`
    - `LoadSaveState(slot)` → `_supporter.CurrentRomId` → `_saveStateService.LoadFromSlot()` → `_nesHost.LoadSaveState()` → `Clients.Caller.StateLoaded()`
    - `SetSpeed(multiplier)` → `NesHost.SetSpeedMultiplier()`
    - `RequestFrame()` → `NesHost.Tick()` → `Clients.Caller.FrameReady(pixels)`
    - `OnConnectedAsync` / `OnDisconnectedAsync` → 日志 + 清理 InputPollingService
  - **依赖**：IEmulatorClient（3.1）、NESHostService（2.1）、SaveStateService（2.4）
  - **完成时间**：2026-06-28

- [x] **3.3 完成 `Extensions/ServiceCollectionExtensions.cs`**
  - **文件**：`Extensions/ServiceCollectionExtensions.cs`
  - **说明**：取消 `AddNesEmulatorServices()` 中所有 TODO 注释，注册全部已实现服务（参考 `架构设计.md` 第 6.1 节）。注册顺序：WebSoundDataBuffer → SupporterImpl → DebugerImpl → 6 个服务接口 → 3 个 HostedService。未实现的服务（ICheatService/IRoomService/NESInstanceManager）以 TODO 注释预留。
  - **依赖**：阶段零~二全部完成
  - **完成时间**：2026-06-28

- [x] **3.4 修改 Web 层 `Program.cs`**
  - **文件**：`YXS-NES-Blazor.Web/Program.cs`
  - **说明**：① `AddRazorComponents().AddInteractiveServerComponents()` — 已存在。② 添加 `app.InitializeNesCore()`（build 之后、Middleware 之前）。③ 添加 `app.MapHub<EmulatorHub>("/hubs/emulator")`（MapRazorComponents 之前）。新增 `using YXS_NES_Blazor.Server.Hubs`。
  - **依赖**：ServiceCollectionExtensions（3.3）、CoreIntegrationExtensions（1.8）
  - **完成时间**：2026-06-28

- [x] **3.5 删除 Stub 服务**
  - **说明**：① 删除 `Program.cs` 中的 `AddStubNesServices()` 调用及 `using YXS_NES_Blazor.Web`。② 删除 `YXS-NES-Blazor.Web/StubServices.cs` 文件。
  - **依赖**：ServiceCollectionExtensions（3.3）
  - **完成时间**：2026-06-28

- [x] **3.6 单机 MVP 验证**
  - **说明**：启动应用 → 上传 ROM → 加载成功 → Canvas 显示画面 → 听到音频 → 键盘操控 → 存档读档正常 → 暂停/复位功能正常。
  - **自动验证结果（2026-06-28）**：
    - ✅ `dotnet build` — 0 错误 / 0 警告
    - ✅ `dotnet run` — 应用启动成功，3 个 IHostedService 正常初始化（FrameTimerService ~60fps / AudioLoopService 48000Hz / AutoSaveService 180s）
    - ✅ DI 容器 — 全部 12 个服务解析成功，无运行时异常
    - ✅ HTTP — `/`, `/emulator`, `/library`, `/settings` 均返回 200
    - ✅ 静态资源 — Blazor Server 框架、Bootstrap、4 个 JS 互操作模块正确加载
  - **待手动验证**（需 ROM 文件 + 浏览器）：
    - 🔲 ROM 上传 → 加载 → NES 实例创建
    - 🔲 Canvas 画面渲染（PPU 帧缓冲 → RGBA → SignalR → 浏览器）
    - 🔲 音频播放（APU → Channel → AudioLoop → SignalR → AudioWorklet）
    - 🔲 键盘/手柄输入（Hub → InputPolling → ControllerState → NES）
    - 🔲 即时存档/读档（SaveStateService 10 槽位）
    - 🔲 暂停/复位/倍速功能
  - **依赖**：3.1-3.5 全部完成
  - **完成时间**：2026-06-28（自动验证通过，手动验证待 ROM 文件）

---

## 阶段四：联机功能

> 房间管理 + 多人联机 Hub + 输入同步 + 画面广播。
> 完成后两个浏览器窗口可联机同屏游戏。

- [ ] **4.1 实现 `Services/Room/NESInstanceManager.cs`**
  - **文件**：`Services/Room/NESInstanceManager.cs`
  - **DI**：无（纯管理类）
  - **说明**：维护 `ConcurrentDictionary<string, NESHostService> _instances`。`GetOrCreate(roomId, romId)` 为每个房间创建独立 NES 实例（复用 NESHostService）。`GetSinglePlayer()` 返回单机实例（key=`__single__`）。`Destroy(roomId)` 清理实例。
  - **依赖**：NESHostService（2.1）

- [ ] **4.2 实现 `Services/Room/RoomService.cs`**
  - **文件**：`Services/Room/RoomService.cs`
  - **实现接口**：`IRoomService`（已定义）
  - **DI**：`NESInstanceManager`
  - **说明**：
    - 维护 `ConcurrentDictionary<string, GameRoom> _rooms`
    - `CreateRoomAsync(connId, req)` → 生成 roomId，房主加入 Player 1
    - `JoinRoomAsync(connId, req)` → 分配空闲 PlayerSlot（1-4）或观战
    - `LeaveRoomAsync(connId)` → 房主离开→转移或解散
    - `KickPlayerAsync()` / `AssignPlayerSlotAsync()`（房主权限）
    - `StartGameAsync()` / `PauseGameAsync()` / `ResumeGameAsync()`
    - `ProcessPlayerInput()` → InputPollingService 按 playerIndex 写入
    - 房间状态机：Waiting → Playing ⇄ Paused → Closing
  - **依赖**：Models/Room/*（已定义）、NESInstanceManager（4.1）、InputPollingService（1.7）

- [ ] **4.3 实现 `Hubs/IMultiplayerClient.cs`**
  - **文件**：`Hubs/IMultiplayerClient.cs`
  - **说明**：联机客户端回调接口。定义 `RoomUpdated`, `PlayerJoined`, `PlayerLeft`, `FrameReceived(FrameDataPayload)`, `RoomListUpdated`, `HostChanged`, `PlayerInputAcknowledged`, `ChatMessageReceived`, `Error`。
  - **依赖**：Models/Game/FrameDataPayload.cs（已定义）、Models/Room/*（已定义）

- [ ] **4.4 实现 `Hubs/MultiplayerHub.cs`**
  - **文件**：`Hubs/MultiplayerHub.cs`
  - **路由**：`/hubs/multiplayer`
  - **DI**：`IRoomService`
  - **说明**：联机 Hub。服务端方法：`CreateRoom`, `JoinRoom`, `LeaveRoom`, `GetRoomList`, `SendInput`, `SendChat`, `KickPlayer`, `AssignSlot`。`OnDisconnectedAsync` 自动调用 `RoomService.LeaveRoomAsync` + `InputPolling.RemoveConnection`。
  - **依赖**：IMultiplayerClient（4.3）、RoomService（4.2）

- [ ] **4.5 实现 `RoomService` 联机帧循环**
  - **说明**：`TickAllRooms()` 方法（由 FrameTimerService 在联机模式激活时调用）：
    1. `CollectInputs(room)` — 收集各 PlayerSlot 的输入（超时 16ms，超时使用上一帧输入）
    2. `MergeToControllerState()` — 按 playerIndex 聚合到 ControllerState
    3. `NES.EmulateFrame()` — 模拟一帧
    4. `FrameBufferEncoder.Encode()` — 编码画面+音频
    5. `HubContext.Clients.Group(roomId).FrameReceived(payload)` — 广播
    6. 连续缺失 > 60 帧 → 标记 `IsConnected = false`
  - **依赖**：FrameTimerService（2.2）、RoomService（4.2）、FrameBufferEncoder（0.5）

- [ ] **4.6 实现断线处理**
  - **说明**：
    - Guest 断线：PlayerSlot 标记 `IsConnected=false`，保留位置等待重连（2 分钟超时后释放）
    - Host 断线：转移房主权限给第一个在线 Guest；无人则解散房间
    - 重连：客户端携带之前的 ConnectionId 重新 JoinRoom，恢复 PlayerSlot
  - **依赖**：RoomService（4.2）、MultiplayerHub（4.4）

- [ ] **4.7 实现 `Extensions/SignalRExtensions.cs`**
  - **文件**：`Extensions/SignalRExtensions.cs`
  - **说明**：SignalR Hub 路由注册扩展（`MapHub<EmulatorHub>("/hubs/emulator")`、`MapHub<MultiplayerHub>("/hubs/multiplayer")`）。如果已在 Program.cs 中直接注册则可跳过。
  - **依赖**：EmulatorHub（3.2）、MultiplayerHub（4.4）

- [ ] **4.8 联机功能联调**
  - **说明**：二浏览器窗口 → 创建房间 → 加入房间 → ROM 加载 → 开始游戏 → 双人同屏操作 → 画面一致 → 聊天消息 → 离开/重连 → 房主转移。
  - **依赖**：4.1-4.7 全部完成

---

## 阶段五：高级功能 + 打磨

> 金手指、倒带、倍速/跳帧、NTSC/PAL 切换、FDS/NSF、4 人模式、观战、录像回放。

- [ ] **5.1 实现 `Services/Cheat/CheatService.cs`**
  - **文件**：`Services/Cheat/CheatService.cs`
  - **实现接口**：`ICheatService`（已定义）
  - **DI**：`INESHostService`
  - **说明**：操作 NES 内部 `m_CheatCode` 和 `m_GenieCode` 列表。`AddCheatCode(entry)` / `RemoveCheatCode(index)` / `ToggleCheatCode(index, enabled)` / `ClearAll()` / `GetAll()`。Game Genie：`AddGenieCode(string code)` / `RemoveGenieCode(index)`。支持 4 种作弊类型（ALWAYS/ONCE/GREATER/LESS）+ 1-4 字节数据长度。
  - **依赖**：NESHostService（2.1）、ICheatService（已定义）

- [ ] **5.2 CheatCodeProcess 每帧自动执行对接**
  - **说明**：验证 `NES.EmulateFrame()` 内部自动调用 `CheatCodeProcess()` 和 `GenieCodeProcess()`，确认金手指生效无需额外处理。
  - **依赖**：CheatService（5.1）

- [ ] **5.3 快进/加速**
  - **说明**：FrameTimerService 根据 `SpeedMultiplier` 每周期调用多次 `Tick()`（2x=2次, 3x=3次, 4x=4次）。支持 50%-400% 自定义速度。
  - **依赖**：FrameTimerService（2.2）、NESHostService（2.1）

- [ ] **5.4 NTSC/PAL 切换**
  - **说明**：`SetVideoMode(bool pal)` 切换制式，动态调整 FrameTimerService 定时器间隔（NTSC ~16.67ms / PAL 20ms）。影响帧率和时序参数。
  - **依赖**：NESHostService（2.1）、FrameTimerService（2.2）

- [ ] **5.5 跳帧逻辑**
  - **说明**：FrameTimerService 帧预算补偿。当 `CfgEmulator.bAutoFrameSkip` 为 true 时，若上次 Tick 超时→累积延迟帧数→后续 Tick 跳过视频输出（`bDraw=false`）但继续 CPU 模拟。支持手动 0-9 档跳帧。
  - **依赖**：FrameTimerService（2.2）

- [ ] **5.6 FDS 磁盘换面支持**
  - **说明**：Mapper 20 游戏支持磁盘 A/B 面切换。检查 `data/bios/DISKSYS.ROM`（用户需自行提供 BIOS）。显示磁盘读写状态。
  - **依赖**：SupporterImpl（1.4）、NESHostService（2.1）

- [ ] **5.7 NSF 音乐播放支持**
  - **说明**：NSF 格式解析（"NESM\x1A" 头），支持切换曲目，显示曲目信息（曲号/作者/版权）。
  - **依赖**：RomParser（0.2）、NESHostService（2.1）

- [ ] **5.8 倒带功能**
  - **说明**：周期性自动保存状态到环形缓冲区（每 1-3 秒一个快照，保留最近 N 个）。`Rewind()` → 从环形缓冲区 `LoadState()` 回退。按键触发回退播放。
  - **依赖**：NESHostService（2.1）、SaveStateService（2.4）

- [ ] **5.9 4 人模式输入**
  - **说明**：InputPollingService 支持多 `playerIndex`（0-3）聚合，`GetAggregatedState()` 将各连接的按钮标志按 playerIndex 合并到 `ControllerState.raw0/raw1/raw2/raw3`。`CfgEmulator.b4Player` 开关。
  - **依赖**：InputPollingService（1.7）

- [ ] **5.10 联机观战模式**
  - **说明**：额外人数位作为观众（Spectator），仅接收画面和音频广播，不参与输入。房间 `SpectatorIds` 列表管理。
  - **依赖**：RoomService（4.2）、MultiplayerHub（4.4）

- [ ] **5.11 联机主机迁移**
  - **说明**：房主断开时自动将房主权限转移给第一个在线 Guest。转移逻辑：遍历 `Slots` 首个 `IsConnected` 非 Host 玩家 → 设置新 Host → `Clients.Group(roomId).HostChanged(newHostId)`。
  - **依赖**：RoomService（4.2）、MultiplayerHub（4.4）

- [ ] **5.12 联机画面同步等待 / 延迟补偿**
  - **说明**：服务端缓冲 2-3 帧输入，牺牲极小延迟换取流畅体验。当某玩家延迟过高时显示等待状态。根据可用带宽动态调整画质和帧率（静止画面降低推送频率）。
  - **依赖**：联机帧循环（4.5）

- [ ] **5.13 录像回放**
  - **说明**：记录每帧 `ControllerState` 序列 → 序列化保存为 `.vmv` 文件。回放时按帧注入状态到 InputPollingService → 驱动 NES。支持快进、暂停、进度条拖动。
  - **依赖**：InputPollingService（1.7）、NESHostService（2.1）

---

---
## 日志功能完善（2026-06-28）

> 为阶段一~三全部 12 个组件添加结构化日志，覆盖 12 条关键功能流程。

### 变更组件

| 组件 | 变更 | 新增日志点 |
|------|------|-----------|
| CoreIntegrationExtensions | 通过 ILoggerFactory 创建日志器 | 4 步初始化序列 |
| ConfigurationService | 注入 ILogger | Load/Save/Reset/UpdateConfig |
| RomStorageService | 注入 ILogger | Upload/Delete/LoadMetadata/磁盘回退 |
| SupporterImpl | 注入 ILogger | OpenRom/BIOS/SRAM/FDS |
| WebSoundDataBuffer | 注入 ILogger | ResetBuffer |
| AudioService | 注入 ILogger | SetMute/SetVolume/ResetBuffer |
| InputPollingService | 注入 ILogger | SetInput/RemoveConnection |
| SaveStateService | 注入 ILogger | SaveToSlot/LoadFromSlot/DeleteSlot/SRAM |
| NESHostService | 已有 ILogger | Tick 跳过保护 |
| FrameTimerService | 已有 ILogger | 帧预算超时 Warning |
| AudioLoopService | 已有 ILogger | CollectAndPushAsync 跳过保护 |

### 日志级别约定

| 级别 | 场景 |
|------|------|
| Information | 启动/停止、ROM 上传/删除、配置变更、NES 初始化/复位、自动存档 |
| Warning | 配置损坏、文件缺失、帧预算超时、ROM 格式无效 |
| Error | NES 实例构造失败、配置保存失败 |
| Debug | 存档读写、输入连接、音频参数变更、ROM 缓存回退 |

### 启动日志样本

```
info: CoreInit[0] 开始 NES 核心初始化...
info: CoreInit[0] ① Debuger.Setup 完成 — 核心日志已桥接
info: ConfigurationService[0] 配置已加载：...（13816 字节）
info: CoreInit[0] ② LoadConfig 完成 — 配置已就绪
info: RomStorageService[0] 从磁盘恢复 ROM 元数据：1 个 ROM
info: CoreInit[0] ③ Supporter.Setup 完成 — 平台抽象层已就绪
info: CoreInit[0] ④ 数据目录已就绪：...
info: CoreInit[0] NES 核心初始化完成
info: FrameTimerService[0] FrameTimerService 启动，帧间隔 16.67ms（~60fps）
info: AudioLoopService[0] AudioLoopService 启动，采样率 48000Hz，每次 2048 采样
info: AutoSaveService[0] AutoSaveService 启动，间隔 180s，目标槽位 Slot#9
```

## 验证里程碑

| 阶段 | 验证方式 | 预期结果 |
|------|----------|----------|
| 阶段零 | `dotnet build YXS-NES-Blazor.Server` | 6 个 Utilities 类编译通过 |
| 阶段一 | `dotnet build YXS-NES-Blazor.Server` | 3 个 Impl + ConfigService + RomStorageService + AudioService + InputPollingService + CoreIntegrationExtensions 编译通过 |
| 阶段二 | 编写控制台测试程序 | 加载 ROM → 帧循环输出帧计数 → 存档读写 |
| 阶段三 | `dotnet run --project YXS-NES-Blazor.Web` | ROM 上传→加载→Canvas 画面渲染→音频播放→键盘操作→存档读档 |
| 阶段四 | 两浏览器窗口 | 创建/加入房间→双人联机同屏操作→聊天→断线重连 |
| 阶段五 | 逐项功能测试 | 106 项功能（参考 `NES功能列表.md`）全部验收 |

---

> **总计：46 项任务，5 个阶段，6 个验证里程碑**
>
> 实施顺序严格遵循依赖链：阶段零 → 阶段一 → 阶段二 → 阶段三 → 阶段四 → 阶段五。
> 每个阶段内序号越小的任务依赖越少，应优先实施。
