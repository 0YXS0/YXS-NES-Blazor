# Server 层实现流程任务列表

> 基于 `架构设计.md` v1.6、`Server层设计指南.md` v1.5、`NES功能列表.md` v1.1 拆分。
> 共 49 项任务，5 个阶段。勾选 `[x]` = 已完成，`[~]` = 已实现但需适配新设计。

---

## 实施阶段概览

| 阶段 | 名称 | 功能数 | 状态 | 核心交付物 |
|------|------|--------|------|-----------|
| 零 | 基础设施 | 6 | ✅ 完成 | Utilities 工具类 |
| 一 | 核心接口 + 基础服务 | 8 | 8/8 完成 | 日志→配置→ROM→平台抽象→音频→输入 |
| 二 | NES 实例 + 帧循环 + 存档 | 6 | 6/6 完成 | 加载 ROM → 帧循环 → 画面 → 音频 → 存档 |
| 三 | Hub + Web + 用户系统 | 8 | 8/8 完成 | SignalR Hub + DI + Web 对接 + 用户 |
| 四 | 联机功能 | 9 | 7/9 完成 | 房间管理 + 联机 Hub + 输入同步 + 画面广播 |
| 五 | 高级功能 + 打磨 | 11 | 4/11 完成 | 倒带、倍速、FDS/NSF、录像回放、观战 |

### 里程碑路线图

```
阶段零          阶段一           阶段二            阶段三           阶段四           阶段五
[6项] ✅        [8项] ✅          [6项] ✅           [8项] ✅          [9项:7+2]        [11项:4+7]
工具类  ──→  基础服务  ──→  NES跑起来  ──→  Web可用  ──→  联机对战  ──→  打磨优化
              全部完成         全部完成           全部完成         仅剩联调         倍速/制式/4人/房主迁移
```

---

## 阶段零：基础设施

> 工具类无依赖，可立即开始。全部已完成。

- [x] **0.1 `Utilities/NESPalette.cs`** — 64 色 NES 调色板 RGBA 值（静态 `byte[64,4]`）。供帧缓冲转换使用。依赖：无
- [x] **0.2 `Utilities/RomParser.cs`** — iNES/FDS/NSF ROM 头部解析（`ParseHeader(byte[])` → `RomHeaderInfo`、`ComputeCRC32()`、`DetectRegion()`）。依赖：RomHeaderInfo
- [x] **0.3 `Utilities/KeyMappingConverter.cs`** — 浏览器 `KeyboardEvent.code` → `EnumButtonType` 转换。依赖：Core `EnumButtonType`
- [x] **0.4 `Utilities/GamepadStateConverter.cs`** — Gamepad API 状态 → `EnumButtonType` 标志位。依赖：Core `EnumButtonType`
- [x] **0.5 `Utilities/FrameBufferEncoder.cs`** — 256×224 RGBA → JPEG 编码（联机帧广播用，可选 SkiaSharp）。依赖：无
- [x] **0.6 `Utilities/AudioResampler.cs`** — 音频采样率转换（如 48000→44100 Hz）。依赖：无

---

## 阶段一：核心接口实现 + 基础服务

> 打通日志 → 配置 → ROM 存储 → 平台抽象层 → 音频缓冲 → 输入聚合。
> 目标：`dotnet build YXS-NES-Blazor.Server` 编译通过。

- [x] **1.1 `Impl/DebugerImpl.cs`** — Core 层 `IDebugerImpl` 实现。`Log(string)` → `ILogger.LogInformation`。**已完成 (2026-06-28)**
- [x] **1.2 `Services/Configuration/ConfigurationService.cs`** — `IConfigurationService` 实现。**当前为 Singleton。设计文档要求改为 Scoped（需 SupporterImpl 架构重构——Singleton 不能依赖 Scoped）。已完成 (2026-06-28)**
- [x] **1.3 `Services/RomStorage/RomStorageService.cs`** — `IRomStorageService` 实现。ROM 上传/存储/缓存/元数据索引。**已完成 (2026-06-28)**
- [x] **1.4 `Impl/SupporterImpl.cs`** — Core 层 `ISupporterImpl` 实现。12 个方法桥接 Core 到 Server 服务。`SaveSRAMToFile` 已通过 NesUserContext + SaveStateService v2.0 适配 用户隔离。**已完成 (2026-06-28)**
- [x] **1.5 `Impl/WebSoundDataBuffer.cs`** — `ISoundDataBuffer` 实现，`Channel<byte>`（容量 4096, DropOldest）。**已从 DI 移除，由 NESRunner 内部创建。已完成 (2026-06-28)**
- [x] **1.6 `Services/Audio/AudioService.cs`** — `IAudioService` 实现。缓冲管理、声道控制。**已完成 (2026-06-28)**
- [x] **1.7 `Services/Background/InputPollingService.cs`** — `ConcurrentDictionary<string, ControllerState>` 维护每连接输入。**已完成 (2026-06-28)**
- [x] **1.8 `Extensions/CoreIntegrationExtensions.cs`** — `IApplicationBuilder.InitializeNesCore()`：① `Debuger.Setup` → ② `LoadConfig` → ③ `Supporter.Setup` → ④ 创建 data 子目录。**已完成 (2026-06-28)**

---

## 阶段二：NES 实例 + 帧循环 + 存档

> 模拟器核心跑起来——加载 ROM → 帧循环 → 画面输出 → 音频采集 → 存档。
> 目标：控制台测试程序可验证帧循环。

- [x] **2.1 `Services/NES/NESHostService.cs`** — `INESHostService` 实现。封装 NES 实例生命周期，已新增 `string? CurrentRomId` 属性。NESRunner 薄包装模式。**已完成 (2026-07-05)**。
- [x] **2.2 `Services/Background/FrameTimerService.cs`** — Scoped PeriodicTimer 帧循环（~16.67ms）。倍速分数累加器 + 帧债务补偿（上限 10 帧）。`Start()` 含 `_started` 防重复。**已完成 (2026-06-28)**
- [x] **2.3 `Services/Background/AudioLoopService.cs`** — Scoped PeriodicTimer 音频采集（~21.33ms @ 1024 samples）。C# 事件推送（非 SignalR）。**已完成 (2026-06-28)**
- [x] **2.4 `Services/SaveState/SaveStateService.cs`** — `ISaveStateService` 实现。**v2.0 升级完成 (2026-07-05)**：所有方法增加 `userName` 参数、新增 `SaveDISK` 和 `MigrateFromFlatFormat()`、用户隔离路径 `data/state/{userName}/{romId}/`、AtomicFileWriter 原子写入。
- [x] **2.5 `Services/Background/AutoSaveService.cs`** — 自动存档（180s 间隔，槽位 9）。**已完成 (2026-07-05)**：已改为 `_nesHost.CurrentRomId`（Scoped）+ `_userService.CurrentUserName`，移除 `SupporterImpl` 依赖。
- [x] **2.6 适配 `SupporterImpl.SaveSRAMToFile` 至 用户隔离路径** — `SaveSRAMToFile` 已通过 `NesUserContext.Current`（AsyncLocal）获取 userName，写入 `data/save/{userName}/{romName}.sav`。`SaveDISKToFile` 已委托给 `SaveStateService.SaveDISK`。**已完成 (2026-07-05)**。

---

## 阶段三：Hub + Web 对接 + 用户系统

> SignalR Hub + DI 完成 + 替换 Stub 服务 + 引入 用户隔离。
> 目标：`dotnet run` 单机可玩，存档按 User 隔离。

- [x] **3.1 `Hubs/IEmulatorClient.cs`** — 客户端回调接口（FrameReady, RomLoaded, StateLoaded, Error）。音频通过 C# 事件推送（非 SignalR），无需 AudioReady 回调。**已完成 (2026-06-28)**
- [x] **3.2 `Hubs/EmulatorHub.cs`** — 单机 SignalR Hub（`/hubs/emulator`），`Hub<IEmulatorClient>`。存档方法已改为 `_nesHost.CurrentRomId` + `_userService.CurrentUserName`，注入 `UserService`（移除 `SupporterImpl` 依赖）。**已完成 (2026-07-05)**。
- [x] **3.3 `Extensions/ServiceCollectionExtensions.cs`** — `AddNesEmulatorServices()` DI 注册。当前：Singleton 7 项（DebugerImpl/SupporterImpl/Config/RomStorage/SaveState/NESInstanceMgr/RoomService）+ Scoped 7 项（InputPolling/NESHost/Audio/User/FrameTimer/AudioLoop/AutoSave）。WebSoundDataBuffer 已从 DI 移除，AudioService 改为工厂方法。**已完成 (2026-07-05)**
- [x] **3.4 修改 Web 层 `Program.cs`** — `AddRazorComponents().AddInteractiveServerComponents()` + `app.InitializeNesCore()` + `app.MapHub<EmulatorHub>("/hubs/emulator")`。**已完成 (2026-06-28)**
- [x] **3.5 删除 Stub 服务** — 删除 `AddStubNesServices()` 调用及 `StubServices.cs`。**已完成 (2026-06-28)**
- [x] **3.6 单机 MVP 验证** — `dotnet build` 0 错误 / `dotnet run` 启动成功 / DI 全部解析 / HTTP 200。**已完成 (2026-06-28)**
- [x] **3.7 实现 `Services/Profile/UserService.cs`** — Scoped 服务。`CurrentUserName` 属性、"Default" 默认值、`InitializeFromCookie()`（HMAC 签名验证）、`SwitchTo/Create/ChangePin/Delete/GetAllProfiles`、`OnProfileChanged` 事件。PIN 5 次失败锁定制。`CookieSigner` HMAC 机制 + `UserPinHasher`。**已完成 (2026-07-05)**。详细设计见 `用户管理架构设计.md`。
- [x] **3.8 修复 CurrentRomId 线程安全 + 用户系统集成** — ① `INESHostService` 新增 `string? CurrentRomId` 属性；② `EmulatorHub` 存档方法改为 `_nesHost.CurrentRomId` + `_user.CurrentUserName`；③ `AutoSaveService` 改为注入 `UserService` 并传入 `userName`；④ `SupporterImpl.CurrentRomId` 标记为"仅 NES 构造期间使用"。**已完成 (2026-07-05)**。

---

## 阶段四：联机功能

> 房间管理 + 多人联机 Hub + 输入同步 + 画面广播。
> 目标：两个浏览器窗口可联机同屏游戏。
>
> **前提已就绪：NESRunner + 单机改造 + 联机基础设施全部完成（4.0-4.7）。**
> 剩余：4.8 联机功能联调（需 `MapHub<MultiplayerHub>` 路由 + 两浏览器端到端测试）。

- [x] **4.0 抽取 `Services/NES/NESRunner.cs`** — 统一 NES 引擎类（不绑定 DI）。封装：`CreateAsync`（含 `_createLock` + finally 释放）、`Tick`（锁内 ConvertFrameBuffer）、`GetFramePixels`、`GetState`/`LoadState`、`Reset`/`SoftReset`、`Dispose`（含超时保护）。**已完成 (2026-07-05)**。详见 `Doc/单机与联机统一管理方案.md` 第三章。
- [x] **4.1 改造单机 NESHostService 为 NESRunner 薄包装** — 删除 `_nes`/`_frameBuffer`/`ConvertFrameBuffer`/Tick 核心逻辑，委托给 `_runner`。**已完成 (2026-07-05)**。详见 `Doc/单机与联机统一管理方案.md` 第四章。
- [x] **4.2 `Services/Room/NESInstanceManager.cs`** — Singleton。`ConcurrentDictionary<string, NESRunner>` 管理。`CreateAsync(roomId, romId)` → NESRunner → 存入字典。`Destroy(roomId)` → `runner.Dispose()` + 异常保护。实现 `INESInstanceManager` 接口。**已完成 (2026-07-05)**。
- [x] **4.3 `Services/Room/GameRoom.cs`** — Internal 类。持有 `NESRunner Runner`、`PlayerInputState[4]`、`ManualResetEventSlim PauseEvent`、`HostUserName`。无独立 NesLock/AudioCollector（NESRunner 内部提供）。`CollectInputs()` OR 合并 4 槽位。**已完成 (2026-07-05)**。
- [x] **4.4 `Services/Room/RoomService.cs`** — Singleton `IRoomService` 实现。房间 CRUD + 游戏流程 + `RunFrameLoop`（帧预算补偿 + try-catch + OCE）。`StartGameAsync` → 创建 NESRunner → 启动帧循环。`DestroyRoom` → 停止循环 → `MigrateRoomSavesToUser`。**已完成 (2026-07-05)**。
- [x] **4.5 `Hubs/IMultiplayerClient.cs`** — 联机客户端回调接口。`RoomUpdated`, `PlayerJoined/Left`, `ReceiveFrame`, `HostChanged`, `Kicked`, `RoomClosed`, `GameStarted/Paused/Resumed/Reset`, `Error`。**已完成 (2026-07-05)**。
- [x] **4.6 `Hubs/MultiplayerHub.cs`** — 联机 SignalR Hub（`/hubs/multiplayer`），`Hub<IMultiplayerClient>`。完整 12 方法 + `OnDisconnectedAsync` 自动 LeaveRoom。注入 Scoped UserService。**已完成 (2026-07-05)**。
- [x] **4.7 联机存档归属与迁移** — ISaveStateService 已实现 `SaveRoomState/LoadRoomState/DeleteRoomState/MigrateRoomSavesToUser`（`data/rooms/{roomId}/state/{romId}/` 路径）。RoomService.DestroyRoom 自动迁移到房主用户。**已完成 (2026-07-05)**。
- [ ] **4.8 联机功能联调** — 两浏览器窗口：创建房间 → 加入 → ROM 加载 → 开始游戏 → 双人同屏 → 离开/重连 → 房主转移。

---

## 阶段五：高级功能 + 打磨

> 倒带、倍速/跳帧、NTSC/PAL 切换、FDS/NSF、4 人模式、观战、录像回放。

- [x] **5.1 快进/加速** — FrameTimerService 分数累加器已实现，`SetSpeedMultiplier` 支持 25%-400%（Math.Clamp）。**已完成 (2026-06-28)**。
- [x] **5.2 NTSC/PAL 切换** — `NESRunner.SetVideoMode(bool pal)` 反射调用 + FrameTimerService 双层循环动态重建 PeriodicTimer。**已完成 (2026-07-05)**。
- [ ] **5.3 跳帧逻辑** — `CfgEmulator.bAutoFrameSkip` 启用时帧债务补偿跳过视频输出（`bDraw=false`）。
- [ ] **5.4 FDS 磁盘换面** — Mapper 20 支持，检查 `data/bios/DISKSYS.ROM`。
- [ ] **5.5 NSF 音乐播放** — NSF 格式解析（`NESM\x1A` 头），切换曲目，显示曲目信息。
- [ ] **5.6 倒带功能** — 周期性 `GetState()` → 环形缓冲区 → `LoadState()` 回退。
- [x] **5.7 4 人模式输入** — `InputPollingService.SetInput(connectionId, playerIndex, buttonFlags)` 已支持 0-3 玩家。`GameRoom.CollectInputs()` OR 合并 4 槽位到 `ControllerState`。**已完成 (2026-07-05)**。
- [ ] **5.8 联机观战模式** — `SpectatorIds` 列表，仅接收画面/音频广播。
- [x] **5.9 联机主机迁移** — `RoomService.LeaveRoomAsync` 已实现：房主断开 → 首个在线 Guest 成为新 Host → 广播 `HostChanged`。**已完成 (2026-07-05)**。
- [ ] **5.10 联机延迟补偿** — 缓冲 2-3 帧输入，动态调整画质/帧率。
- [ ] **5.11 录像回放** — 记录每帧 `ControllerState` 序列 → `.vmv` 文件 → 回放注入。

---

## 验证里程碑

| 阶段 | 验证方式 | 预期结果 |
|------|----------|----------|
| 阶段零 | `dotnet build YXS-NES-Blazor.Server` | 6 个 Utilities 编译通过 |
| 阶段一 | `dotnet build YXS-NES-Blazor.Server` | 3 Impl + Config + ROM + Audio + Input + CoreInit 编译通过 |
| 阶段二 | 控制台测试程序 | ROM 加载 → 帧循环 → 帧计数 → 存档读写（含 用户隔离路径） |
| 阶段三 | `dotnet run --project YXS-NES-Blazor.Web` | ROM 上传 → Canvas 渲染 → 音频 → 按键 → 存档按 User 隔离 |
| 阶段四 | 两浏览器窗口 | 创建/加入房间 → 双人联机 → 房主存档归属 → 断线重连 |
| 阶段五 | 逐项功能测试 | 98 项功能（参考 `NES功能列表.md`）全部验收 |

---

> **总计：49 项任务，5 个阶段，6 个验证里程碑**
>
> 实施顺序严格遵循依赖链：阶段零 → 阶段一 → 阶段二 → 阶段三 → 阶段四 → 阶段五。
> `[~]` 标记表示代码已实现但需按当前设计文档适配（主要涉及 用户隔离和接口升级）。
>
> **文档版本：** v2.0 | **重写日期：** 2026-07-05 | **重写原因：** 基于 4 轮架构审视后，根据实际代码实现状态和设计文档 v1.4-v1.6 完全重写
