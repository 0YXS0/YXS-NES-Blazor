# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES 模拟器，C# 实现。三层架构：

```
VirtualNes.Core  ←  YXS-NES-Blazor.Server  ←  YXS-NES-Blazor.Web
   (模拟器核心)         (业务逻辑层)              (Blazor UI 层)
```

* **VirtualNes.Core** — VirtuaNES (C++) 移植，CPU/PPU/APU/Mapper/ROM/MMU
* **YXS-NES-Blazor.Server** — 业务逻辑中间层，NES 实例管理、SignalR、ROM 存储、联机房间等
* **YXS-NES-Blazor.Web** — Blazor Server 前端，纯 UI 层，DI 调用 Server 层

> 目录名用连字符（`YXS-NES-Blazor.Server`），C# 命名空间用下划线（`YXS_NES_Blazor.Server`）。

设计文档（13 份，详见 `Doc/`）：

| 文档 | 版本 | 用途 |
|------|------|------|
| `Doc/架构设计.md` | v1.7 | 三层架构总览、接口定义、数据流 |
| `Doc/Server层设计指南.md` | v1.6 | Server 层类/方法级设计契约、线程模型、生命周期 |
| `Doc/NES功能列表.md` | v1.1 | 98 项功能目录（P0-P2 优先级） |
| `Doc/Web页面布局.md` | v1.1 | 9 页面 + 18 控件 UI 布局 |
| `Doc/Server实现流程任务列表.md` | v2.0 | 49 项任务、5 阶段，39/49 已完成 |
| `Doc/存档格式.md` | v2.3 | .vns 二进制格式、用户隔离目录结构 |
| `Doc/用户管理架构设计.md` | v1.5 | User 系统（名+PIN认证、配置跟随、跨设备同步） |
| `Doc/单机与联机统一管理方案.md` | v1.4 | NESRunner 统一引擎设计、共享状态访问协议 |
| `Doc/联机实施方案.md` | v1.4 | 联机房间管理、帧循环、SignalR Hub 详细设计 |
| `Doc/健康检查与监控.md` | v1.0 | 健康端点、SRAM 崩溃保护、NES 实例泄漏检测 |
| `Doc/安全设计.md` | v1.0 | 密码哈希、SignalR 速率限制、输入净化、ROM 上传安全 |
| `Doc/日志架构设计.md` | v1.0 | Serilog 日志架构（实例追溯、错误分流、异步防阻塞） |
| `Doc/测试策略.md` | v1.0 | xUnit+Moq 测试框架 |

## 构建与运行

```bash
dotnet build                                      # 构建整个解决方案
dotnet watch --project YXS-NES-Blazor.Web          # 开发热重载
dotnet run --project YXS-NES-Blazor.Web            # http://localhost:5279
```

`.slnx` 格式（需 VS 2022 17.9+ / dotnet CLI 9.0+）。无测试项目。

## 技术栈

| | VirtualNes.Core | Server | Web |
|-|-|-|-|
| 目标框架 | `netstandard2.0` | `net10.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新 | 最新 |
| 特殊标记 | `AllowUnsafeBlocks` | `AllowUnsafeBlocks` | `InteractiveServer` |
| 关键依赖 | `System.Memory` 4.6.0 | `Serilog`, `Microsoft.AspNetCore.App` | `Serilog.AspNetCore`, `Serilog.Sinks.File`, `Serilog.Sinks.Async`, `Serilog.Sinks.Map`, `Serilog.Enrichers.Thread`, Bootstrap |

`Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、`System.Threading.Channels`。

## Web UI 结构

**页面 (Pages/):**

| 页面 | 路由 | 功能 |
|------|------|------|
| Home | `/` | 首页/模拟器入口 |
| Emulator | `/emulator/{romId}` | 模拟器主页面，管理 FrameTimer/AudioLoop/AutoSave 生命周期 |
| RomLibrary | `/library` | ROM 库管理（上传/收藏/历史） |
| Lobby | `/lobby` | 联机大厅（房间列表/创建/加入） |
| Room | `/room/{roomId}` | 联机房间（玩家列表/聊天/游戏） |
| Settings | `/settings` | 全局快捷键/输入配置 |
| About | `/about` | 关于页面 |

**核心控件 (Controls/):**

| 控件 | 功能 |
|------|------|
| `NESCanvas` | 渲染 NES 帧画面（Bootstrap 4 Canvas，JS 互操作） |
| `VirtualGamepad` | 虚拟手柄触控/点击输入 |
| `SaveStatePanel` / `SaveManagerModal` / `SaveThumbnail` | 存档快速存取 / 弹窗管理 / 缩略图预览 |
| `ControlBar` | 模拟器控制栏（播放/暂停/重置/倍速等） |
| `RomUploader` | ROM 文件拖拽上传 |
| `InputConfigPanel` / `VideoConfigPanel` / `AudioConfigPanel` | 输入/视频/音频配置面板 |
| `ShortcutConfigPanel` / `ShortcutReferenceModal` | 快捷键配置与参考表 |
| `UserSelector` / `UserSettingsPanel` / `NavUserButton` | 用户切换 / PIN 管理 / 导航栏用户按钮 |
| `PlayerList` / `ChatPanel` | 联机房间玩家列表与聊天 |
| `FpsOverlay` / `ErrorToast` | FPS 实时叠加层 / 错误 Toast 提示 |
| `RomInfoCard` | ROM 信息卡片展示 |

**布局 (Layout/):** `MainLayout`（含 `NavMenu` 导航栏、`nes_user` Cookie 自动登录）、`ReconnectModal`（SignalR 断线重连提示）

## 服务生命周期

| 生命周期 | 服务 | 原因 |
|---------|------|------|
| **Singleton** | DebugerImpl, SupporterImpl, ConfigurationService, RomStorageService, SaveStateService, NESInstanceManager, RoomService（7 项） | 静态 Core 依赖或全局共享 |
| **Scoped** | NESHostService, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService, UserService（7 项） | 每个浏览器标签页独立 NES 实例和配置 |

> WebSoundDataBuffer 已从 DI 移除——由 NESRunner 内部创建，通过 `INESHostService.SoundBuffer` 暴露。
> AudioService 通过工厂方法注册，从 `INESHostService.SoundBuffer` 获取音频缓冲引用。
> ConfigurationService 仍为 Singleton（改为 Scoped 需 SupporterImpl 架构重构：Singleton 不能依赖 Scoped）。

**FrameTimerService / AudioLoopService / AutoSaveService** 由 `Emulator.razor` 管理生命周期（`OnAfterRenderAsync(firstRender)` 调用 `Start()`，`DisposeAsync()` 调用 `StopAsync()`）。三者均有 `_started` 防重复调用和 `_disposed` 守卫。

## 架构要点

### NESRunner 统一引擎（已实现）

`Server/Services/NES/NESRunner.cs` — 不绑定 DI 生命周期，被单机 NESHostService 和联机 GameRoom 共用。封装：
- **生命周期**: `CreateAsync(romBytes, fourPlayer, romInfo, romId)`（`_createLock` 内原子设置 CurrentRomId + NES 构造）、`Dispose()`（SemaphoreSlim.Wait 3s 超时）、`CreateNsfAsync(romBytes)`、`SwitchDisk(side)`（反射调 Mapper）
- **帧循环**: `Tick(ControllerState)` — 锁内 pad.Sync → EmulateFrame → apu.Process → **ConvertFrameBuffer** → FrameCount++
- **状态**: `GetState()`/`LoadState()`/`Reset()`/`SoftReset()`（均在 `_nesLock` 下）
- **控制**: `SetRenderMethod`/`SetVideoMode`(反射)/`SetChannelMute`/`GetChannelMute`(反射)
- **输出**: `OnFrameReady` 事件（锁外深拷贝触发）、`SoundBuffer` 属性、`GetFramePixels()`
- **NesUserContext**: `_userName` 字段 + `SetUserName()` — Tick/Dispose 中设置 `NesUserContext.Current.Value`，finally 清理。确保 `_nes.Dispose()` 内的 SRAM 保存回调能获取正确 userName
- 内部使用 `SemaphoreSlim _nesLock(1,1)` + 静态 `_createLock(1,1)`

NESHostService 为 NESRunner 的 Scoped 薄包装——注入 `UserService`，构造时调用 `_runner.SetUserName()`，负责输入聚合和 CurrentRomId 管理。

### 联机架构（Phase 4，7/9 完成）

- **INESInstanceManager / NESInstanceManager** (Singleton) — `ConcurrentDictionary<string, NESRunner>` 管理房间级 NESRunner
- **GameRoom** — 内部类，持有 `NESRunner Runner`、`PlayerInputState[4]`、`ManualResetEventSlim PauseEvent`、`HostUserName`。无独立 NesLock/AudioCollector
- **IRoomService / RoomService** (Singleton) — 房间 CRUD + `RunFrameLoop`（PeriodicTimer + 帧债务补偿 double + try-catch + OCE）。含观战支持、房主验证、房间限制(20)/清理(30min/3min)、`_connToRoom` 字典、`RoomListUpdated` 广播
- **IMultiplayerClient** — 联机客户端回调（13 方法：RoomUpdated/RoomListUpdated/PlayerJoined/PlayerLeft/ReceiveFrame/HostChanged/Kicked/RoomClosed/GameStarted/Paused/Resumed/Reset/Error）
- **IEmulatorClient** — 单机客户端回调（帧推送/音频推送/状态变更等）
- **MultiplayerHub** (`/hubs/multiplayer`) — 15 Hub 方法 + OnDisconnectedAsync 自动 LeaveRoom。注入 UserService + ISaveStateService
- **EmulatorHub** (`/hubs/emulator`) — 单机 Hub，注入 NESHostService + IUserService + ISaveStateService，处理输入/存档/配置同步
- **FrameBufferEncoder** — 纯 C# JPEG 编码器（无外部依赖），联机帧广播用
- 联机存档：`data/rooms/{roomId}/state/{romId}/`，DestroyRoom 时 MigrateRoomSavesToUser

### 用户系统（已实现）

- **UserService** (Scoped) — `CurrentUserName`(默认"Default")、`InitializeFromCookie()`(HMAC)、`SwitchTo/Create/ChangePin/Delete/GetAllProfiles`、`OnProfileChanged` 事件
- **CookieSigner** — HMACSHA256 签名/验证（`nes_user` Cookie）
- **UserPinHasher** — `SHA256(PIN+":"+userName)`，5 次失败锁定 5 分钟
- **NesUserContext** — `AsyncLocal<string?>` 隐式传递 userName 给 Singleton 服务（NESRunner Tick/Dispose 设置，SupporterImpl 读取）
- **配置跟随**: `IConfigurationService.LoadProfileConfig(userName)` — 读取 `data/users/{userName}/config.json`，**字段级原地复制**到 `_config`（不替换引用，Core 层自动感知）
- **ROM 收藏/历史**: `IRomStorageService` 新增 `GetFavorites/AddFavorite/RemoveFavorite/IsFavorite` + `GetPlayHistory/AddPlayHistory`（`data/users/{userName}/rom_favorites.json`、`rom_history.json`）
- **Cookie 自动登录**: `MainLayout.razor` 注入 `UserService` + `IHttpContextAccessor`，`OnInitialized` 中 `InitializeFromCookie("nes_user")` — HMAC 验证失败自动回退 Default
- **用户切换配置热加载**: `Emulator.razor` 订阅 `UserService.OnProfileChanged` → `ConfigService.LoadProfileConfig(userName)`
- **UserInfo** 模型 — `Models/Profile/UserInfo.cs`；**PlayHistoryEntry** — `Models/Storage/PlayHistoryEntry.cs`

### 存档系统（v2.0 已实现）

- **用户隔离**: `data/state/{userName}/{romId}/slot_n.vns`、`data/save/{userName}/{romName}.sav`
- **联机房间**: `data/rooms/{roomId}/state/{romId}/`，关闭时迁移到房主
- **旧格式迁移**: `data/state/{romId}_slot{n}.vns` → `data/state/Default/{romId}/`，启动时一次性执行（`.migrated_v2` 标记）
- **原子写入**: `Utilities/AtomicFileWriter.cs` 应用于所有存档操作（写 .tmp + File.Move）
- `ISaveStateService` 所有方法含 `userName` 参数。SaveStateService 为 Singleton——调用方传 userName，不注入 Scoped 依赖

### 工具类（Server/Utilities/）

| 工具类 | 用途 |
|--------|------|
| `AtomicFileWriter` | 原子文件写入（写 .tmp → File.Move），存档操作使用 |
| `AudioResampler` | 音频重采样（NES 原始采样率 → 目标输出采样率） |
| `FrameBufferEncoder` | 纯 C# JPEG 编码器，联机帧广播用 |
| `GamepadStateConverter` | `GamepadState` ↔ JSON 自定义序列化 |
| `KeyMappingConverter` | 键盘映射 ↔ JSON 自定义序列化 |
| `NESPalette` | NES 调色板（`GetColor()` 索引 0-63 查表转 RGBA） |
| `RomParser` | ROM 文件头解析（iNES/NES 2.0 格式） |

### 线程安全

* **ConvertFrameBuffer 在锁内执行** — NESRunner.Tick() 的 `_nesLock` 内，防止 Use-After-Dispose
* `SupporterImpl.CurrentRomId` 仅 NES 构造期间使用，受 NESRunner 静态 `_createLock` + finally 释放 + 锁内通过 `SupporterImpl` cast 设置
* 存/读档通过 Scoped `INESHostService.CurrentRomId` 定位 ROM，不依赖 Singleton `_supporter.CurrentRomId`
* EmulatorHub/AutoSaveService 从 `_nesHost.CurrentRomId` + `_userService.CurrentUserName` 获取上下文
* `WebSoundDataBuffer` 使用有界 `Channel<byte>`（4096, DropOldest, SPSC）
* `InputPollingService` 使用 `ConcurrentDictionary` 按 ConnectionId 隔离
* **Singleton 不能注入 Scoped 依赖**。SaveStateService 通过调用方传 `userName`；SupporterImpl 通过 `NesUserContext.Current` (AsyncLocal) 获取 userName
* 联机 `PlayerInputState.ButtonFlags` 为 `volatile uint`（x64 原子读写）
* `RoomService._connToRoom` 为 `ConcurrentDictionary<string, string>`（O(1) 连接→房间查找）

### 日志

- **Serilog** 替代自研 FileLogger（3 个旧文件已删除）
- `Web/Program.cs` 配置：全量 + 错误 + Map 按实例路由 + Console，`bufferSize:1000`，`.Enrich.WithThreadId()`
- **日志目录结构**：
  - `data/logs/nes-{date}.log`（全量 Debug+, 7天）
  - `data/logs/nes-error-{date}.log`（Warning+, 14天）
  - `data/logs/rooms/{roomId}/nes-{date}.log`（`WriteTo.Map` 按 InstanceTag 自动路由，7天）
  - `data/logs/single/{instanceId}/nes-{date}.log`（同上，3天）
- **实例标识**: `NESHostService` — `Interlocked.Increment` 计数器 `"Single 0001"`；`RoomService.RunFrameLoop` — `"Room {roomId}"`。通过 `LogContext.PushProperty("InstanceTag", ...)` 传播
- **Core 噪音抑制**: `DebugerImpl` 级别覆写为 Warning
- `ShortSourceContextEnricher` 简化 `{SourceContext}` 为类名
- `LogCleanupHostedService`（IHostedService）每 6 小时清理 rooms(7d)/single(3d) 过期目录
- `Web/GlobalUsings.cs` 含 `global using Serilog; Serilog.Context; Serilog.Events;`

### 重要约定

**Program.cs 启动流程：**

```
① Serilog 配置（全量+错误+Map按实例路由+Console，bufferSize:1000）
② builder.Host.UseSerilog() 替换默认日志
③ AddHttpContextAccessor()
④ AddNesEmulatorServices() — Server 层所有服务注册
⑤ AddNesSignalR() — SignalR Hub 注册
⑥ AddHostedService<LogCleanupHostedService>()
⑦ AddRazorComponents().AddInteractiveServerComponents()
⑧ app.InitializeNesCore() — 必须在任何 NES 操作前执行
⑨ MapHub("/hubs/emulator") + MapHub("/hubs/multiplayer")
⑩ MapRazorComponents<App>().AddInteractiveServerRenderMode()
```

**Dispose 模式：** `Emulator.razor` 必须 `IAsyncDisposable` + `async ValueTask DisposeAsync()`，每个后台服务 StopAsync 独立 try-catch。NESRunner 为同步 `IDisposable`（SemaphoreSlim.Wait 3s 超时保护）。

**初始化顺序：** `CoreIntegrationExtensions.InitializeNesCore()`：① `Debuger.Setup` → ② `LoadConfig` → ③ `Supporter.Setup` → ④ 创建 data 子目录（roms/save/state/config/bios/users/logs）→ ⑤ 存档迁移 `MigrateFromFlatFormat()`

**PPU 像素格式：** `GetScreenPtr()` 返回 `uint*`（调色板索引 0-63），`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表转 RGBA。

**存档路径常量：** `SaveStateService` 内部 `GetStateRomDir(userName, romId)` → `data/state/{userName}/{romId}/`；`GetUserSaveDir(userName)` → `data/save/{userName}/`。

**帧预算补偿：** 单机 FrameTimerService（int 债务）和联机 RunFrameLoop（double 债务）均实现，上限 10 帧。

**联机 Hub 路由：** `/hubs/emulator`（EmulatorHub，单机）+ `/hubs/multiplayer`（MultiplayerHub，联机）。均在 `Program.cs` 中 `MapHub`。

**Cookie 认证：** `Program.cs` 注册 `AddHttpContextAccessor()`。`MainLayout.razor` 在 `OnInitialized` 中读取 `nes_user` Cookie → `UserService.InitializeFromCookie()`。Cookie 值格式 `{userName}:{HMACSHA256}`。服务重启后密钥变化自动回退 Default。
