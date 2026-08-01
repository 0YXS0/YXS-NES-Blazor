# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES 模拟器，C# 实现。三层架构：

```
VirtualNes.Core  ←  YXS-NES-Blazor.Server  ←  YXS-NES-Blazor.Web
   (模拟器核心)         (业务逻辑层)              (Blazor UI 层)
```

- **VirtualNes.Core** — [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) (C++) 移植，CPU/PPU/APU/Mapper/ROM/MMU
- **YXS-NES-Blazor.Server** — 业务逻辑中间层，NES 实例管理、SignalR、ROM 存储管理、联机房间等
- **YXS-NES-Blazor.Web** — Blazor Server 前端，纯 UI 层，DI 调用 Server 层

> 目录名用连字符（`YXS-NES-Blazor.Server`），C# 命名空间用下划线（`YXS_NES_Blazor.Server`）。
> **许可证**: GPL v3（AxibugEmuOnline C++ 移植项目）

**目录结构：**

```
YXS-NES-Blazor/
├── VirtualNes.Core/          # 模拟器核心 (netstandard2.0)
│   ├── CPU.cs, PPU.cs, APU.cs, NES.cs, MMU.cs, ROM.cs, PAD.cs
│   ├── Mapper/               # 150+ 映射器 (Mapper000-Mapper255)
│   ├── ApuEX/                # 外部音频芯片 (FDS, MMC5, VRC6, VRC7, N106)
│   ├── PadEX/                # 扩展输入设备 (Zapper, 光枪等)
│   ├── State/                # 存档序列化
│   ├── Supporter/            # 平台抽象层 (静态服务定位器)
│   └── CoreLibs/             # CRC, ROMClasses, NesConfig 等工具
├── YXS-NES-Blazor.Server/    # 业务逻辑层 (net10.0)
│   ├── Services/             # NES/Audio/Background/Room/RomStorage/SaveState/Configuration/User
│   ├── Hubs/                 # EmulatorHub + MultiplayerHub + 客户端接口
│   ├── Models/               # Game/Room/Storage/User DTO（含 MultiplayerActor, JoinRoomResult）
│   ├── Impl/                 # DebugerImpl, SupporterImpl, WebSoundDataBuffer
│   ├── Extensions/           # DI 注册 + Core 初始化
│   ├── Security/             # CookieSigner, UserPinHasher, MultiplayerTicket(联机安全票据), MultiplayerAuthenticationHandler, MultiplayerHubFilter
│   ├── Data/                 # RomDatabase（ROM 元数据 SQLite 访问层）
│   ├── Logging/              # NesLogCategory, NesLogContext, NesLogEnricher, SqliteLogSink, NesLogMaintenanceService
│   └── Utilities/            # AtomicFileWriter, AudioVolumeUtility(PCM音量缩放), Rle16Encoder, NESPalette, SafeStoragePath, AudioResampler 等
├── YXS-NES-Blazor.Web/       # Blazor Server UI (net10.0)
│   ├── Components/
│   │   ├── Pages/            # 8 路由页面 + 基类 + 2 布局组件 (详见下文)
│   │   ├── Controls/         # 20 控件 (详见下文)
│   │   └── Layout/           # MainLayout, NavMenu, ReconnectModal
│   ├── Services/             # Multiplayer/MultiplayerClientService（联机 JS 客户端 C# 控制面）
│   ├── wwwroot/              # 静态资源（CSS, JS, fonts, Bootstrap）
│   └── Program.cs            # 启动入口
├── YXS-NES-Blazor.Tests/     # xUnit 测试（616 项，含 §10 Hub 集成测试）
├── Doc/                      # 11 份设计文档 + 部署指南
├── NesFile/                  # 测试用 ROM
```

设计文档（10 份，入口见 `Doc/README.md`）：

| 文档 | 版本 | 用途 |
|------|------|------|
| `Doc/README.md` | v1.2 | 文档导航、权威口径和维护规则 |
| `Doc/架构设计.md` | v3.2 | 系统边界、运行链路、所有权和核心决策 |
| `Doc/Server层设计.md` | v3.0 | Server 模块契约、线程模型和生命周期 |
| `Doc/Web交互与页面设计.md` | v2.2 | 路由、组件、桌面/移动布局和浏览器交互 |
| `Doc/联机架构设计.md` | v3.1 | Hub、房间 Actor、重连、输入和媒体协议 |
| `Doc/用户与安全设计.md` | v2.1 | 用户生命周期、认证、授权和应用安全 |
| `Doc/数据与持久化设计.md` | v1.1 | ROM、配置、用户、存档、迁移和一致性 |
| `Doc/运维与可观测性设计.md` | v1.1 | 部署、日志、健康检查、指标、备份和恢复 |
| `Doc/测试与验收策略.md` | v3.0 | 架构约束、测试分层、关键场景和发布门槛 |
| `Doc/产品功能与路线图.md` | v3.2 | 功能状态、架构债务和里程碑 |

## 构建与运行

```bash
dotnet build                                      # 构建整个解决方案
dotnet watch --project YXS-NES-Blazor.Web          # 开发热重载
dotnet run --project YXS-NES-Blazor.Web            # http://localhost:5279
dotnet test                                        # 运行所有测试
```

`.slnx` 格式（需 VS 2022 17.9+ / .NET 10.0 SDK / dotnet CLI 9.0+）。

## 技术栈

| | VirtualNes.Core | Server | Web |
|-|-|-|-|
| 目标框架 | `netstandard2.0` | `net10.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新 | 最新 |
| 特殊标记 | `AllowUnsafeBlocks` | `AllowUnsafeBlocks` | `InteractiveServer` |
| 关键依赖 | `System.Memory` 4.6.0 | `Serilog`, `Microsoft.Data.Sqlite`, `Microsoft.AspNetCore.App`, `SignalR.Protocols.MessagePack` | `Serilog.AspNetCore`, `Serilog.Enrichers.Thread`, Bootstrap |

`Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、`System.Threading.Channels`。

## Web UI 结构

### 页面 (Pages/) — 8 个路由页面 + 基类 + 2 个布局组件

| 页面 | 路由 | 功能 |
|------|------|------|
| Emulator | `/` `/emulator` `/emulator/{romId}` `?room={roomId}` | **统一**模拟器页面——继承 `EmulatorPageBase`，按设备分发给 `EmulatorDesktopLayout`/`EmulatorMobileLayout` |
| RomLibrary | `/library` | ROM 只读画廊（浏览/收藏/历史） |
| Lobby | `/lobby` | 联机大厅（房间列表/创建/加入） |
| Room | `/room/{roomId}` | **兼容重定向** → `/emulator?room={roomId}` |
| Settings | `/settings` | 输入/视频/音频/模拟器/控制器/用户设置 |
| About | `/about` | 关于页面 |

**非路由组件：**
- `EmulatorPageBase.cs` — 模拟器共享基类（服务注入、状态字段、生命周期、业务逻辑全部集中在此），`Emulator.razor` 继承它
- `EmulatorDesktopLayout.razor` — 桌面端三栏布局（左面板 | Canvas | 右面板 + 底部 ControlBar）
- `EmulatorMobileLayout.razor` — 移动端双模式布局（竖屏：Canvas+虚拟手柄；横屏：左侧 D-Pad | Canvas | 右侧 A/B + 底部浮动条），通过 `getOrientation()` 检测 + `listenOrientationChange` 监听切换

### 核心控件 (Controls/) — 21 个

| 控件 | 功能 |
|------|------|
| `NESCanvas` | 渲染 NES 帧画面（Canvas 2D，JS 互操作；双击全屏已移除，仅保留单击）；未加载 ROM 时显示"从左侧选择游戏开始"占位提示 |
| `VirtualGamepad` | 虚拟手柄触控输入——支持竖屏全手柄和横屏分体（D-Pad + A/B）两种模式 |
| `SaveStatePanel` / `SaveThumbnail` | 存档卡片网格列表（10 项 CRT 缩略图 + 底部操作栏：存档/读档/删除）|
| `ControlBar` | 桌面端模拟器控制栏（播放/暂停/复位/倍速等；截图和全屏按钮已移除） |
| `ControlBarMobile` | 移动端精简控制栏（暂停/全屏/面板切换；截图已移除） |
| `MobileDrawer` | 移动端滑入式抽屉面板（左侧 ROM 列表/房间信息，右侧存档/玩家列表） |
| `LeftPanel` | 左侧面板：单机=ROM列表，联机=房间信息+ROM列表 |
| `RightPanel` | 右侧面板：单机=存档管理，联机=玩家列表+存档[房主]（标签切换，聊天已移除） |
| `RomList` | ROM 列表（全部/收藏/最近标签+搜索过滤），订阅 `OnRomLibraryChanged` 自动刷新 |
| `InputConfigPanel` / `EmulatorConfigPanel` | 控制器按键映射 / 模拟器参数配置面板 |
| `VideoConfigPanel` / `AudioConfigPanel` | 视频/音频配置面板 |
| `UserSelector` / `UserSettingsPanel` / `NavUserButton` | 用户切换 / PIN 管理 / 导航栏用户按钮 |
| `PlayerList` | 联机房间玩家列表——双层布局（信息行+操作行），`slot-local` 黄色边框标识本地用户，`pl-crown-host` 放大👑标识房主，`pl-slot-select` NES 主题槽位下拉框 |
| `NotificationToast` | 统一 Toast 通知（Success/Warning/Error/Info） |
| `ConfirmDialog` | NES CRT 风格确认对话框（替代 JS confirm()） |

**ControlBar**：`IsHost` 控制播放/暂停+软复位+变速按钮；全屏/截图按钮已移除；🎮按键方案按钮位于控制组内；音量滑块（`Volume`/`VolumeChanged`）调用 JS GainNode。
**FpsOverlay** 已移除。

### 静态资源 (wwwroot/)

| 路径 | 用途 |
|------|------|
| `js/emulatorCanvas.js` | Canvas 像素渲染——`renderNesRle`(RLE16联机/单机)、`renderNesFrame`(RGBA截图/缩略图)、`getCanvasRgba`(联机存档缩略图Canvas捕获) |
| `js/emulatorAudio.js` | Web Audio API 音频流——GainNode 统一单机/联机音量控制，`setAudioVolume(0-100)`，AudioWorklet + ScriptProcessor 双路径 |
| `js/emulatorInput.js` | 键盘/手柄/虚拟手柄 + 多端口独立方案(`portFlags[4]`/`setKeyProfiles`/`setPortAssignment`) + 心跳推送 |
| `js/multiplayerClient.js` | **联机 SignalR 客户端**——MessagePack 协议，SessionStorage 重连，帧/音频 JS 直接消费，5s 间隔 `Ping` 延迟测量→`ReportLatency`，`joinRoom` 重连失败自动回退无 token 重试 |
| `js/mobileOrientation.js` | 移动端方向检测 (`getOrientation`) + 方向变化监听 (`listenOrientationChange`) |
| `js/nes-audio-processor.js` | AudioWorklet 处理器（低延迟音频播放） |
| `js/fullscreen.js` | 全屏 API |
| `js/signalr.min.js` / `js/signalr-protocol-msgpack.min.js` | SignalR 客户端库 + MessagePack 协议 |
| `css/app.css` | NES 复古主题（CRT 暗色背景、NES 红/金配色） |
| `css/app.mobile.css` | **移动端专属样式**——通过 `<link media="(max-width: 768px)">` 条件加载：虚拟手柄、竖屏/横屏布局、控制栏、抽屉面板 |
| `fonts/press-start-2p.woff2` | 自托管像素字体（无 Google Fonts CDN 依赖） |
| `lib/bootstrap/dist/css/` | Bootstrap 5 CSS（仅 CSS，不加载 JS bundle） |

## 全局导入

**Server/GlobalUsings.cs**: `Serilog`, `Serilog.Context`, `VirtualNes.Core`, `VirtualNes.Core.Debug`, `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Logging`, `Microsoft.AspNetCore.SignalR`, `Microsoft.AspNetCore.Builder`

**Web/GlobalUsings.cs**: `Serilog`, `Serilog.Context`, `Serilog.Events`

**Web/Components/_Imports.razor**（Razor 组件自动导入）:
- 标准 Blazor: `Forms`, `Routing`, `Web`, `Virtualization`, `JSInterop`
- Server 层服务: `Services.Background`, `Services.NES`, `Services.Room`, `Services.RomStorage`, `Services.Configuration`, `Services.User`, `Services.SaveState`, `Services.Audio`
- Server 层模型: `Models.User`, `Models.Room`, `Models.Game`, `Models.Storage`
- `VirtualNes.Core`

## 服务生命周期

| 生命周期 | 服务 | 原因 |
|---------|------|------|
| **Singleton** | DebugerImpl, SupporterImpl, ConfigurationService, RomDatabase, RomStorageService, SaveStateService, NESInstanceManager, RoomService, MultiplayerTicketService, NesLogMaintenanceService（10 项） | 静态 Core 依赖或全局共享 |
| **Scoped** | NESHostService, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService, UserService, MultiplayerClientService（8 项） | 每个浏览器标签页独立 NES 实例和配置 |

- **WebSoundDataBuffer**: 已从 DI 移除——由 NESRunner 内部创建，通过 `INESHostService.SoundBuffer` 暴露。
- **AudioService**: 通过工厂方法注册，从 `INESHostService.SoundBuffer` 获取音频缓冲引用。
- **ConfigurationService**: 仍为 Singleton（改为 Scoped 需 SupporterImpl 架构重构：Singleton 不能依赖 Scoped）。
- **MultiplayerClientService** (Scoped): Web 层联机客户端——管理 JS SignalR 连接生命周期 + C# 事件分发。
- **MultiplayerTicketService** (Singleton): 签发联机连接安全票据（HMACSHA256 签名，短时效）。

**FrameTimerService / AudioLoopService / AutoSaveService** 由 `EmulatorPageBase` 管理生命周期（`OnAfterRenderAsync(firstRender)` 调用 `Start()`，`DisposeAsync()` 调用 `StopAsync()`）。三者均有 `_started` 防重复调用和 `_disposed` 守卫。

## 架构要点

### NESRunner 统一引擎

`Server/Services/NES/NESRunner.cs` — 不绑定 DI 生命周期，被单机 NESHostService 和联机 GameRoom 共用。封装：
- **生命周期**: `CreateAsync(romBytes, fourPlayer, romInfo, romId, romStorage)`（`_createLock` 内原子设置 CurrentRomId + NES 构造；`romStorage` 用于 ROM 使用计数追踪）、`Dispose()`（SemaphoreSlim.Wait 3s 超时）、`CreateNsfAsync(romBytes)`、`SwitchDisk(side)`（反射调 Mapper）
- **帧循环**: `Tick(ControllerState)` — 锁内 pad.Sync → EmulateFrame → apu.Process → ConvertFrameBuffer(RGBA) + EncodeRle(RLE16) → FrameCount++。OnFrameReady 事件发送 RLE16 压缩数据（单机联机共用）
- **状态**: `GetState()`/`LoadState()`/`Reset()`/`SoftReset()`（均在 `_nesLock` 下）
- **控制**: `SetRenderMethod`/`SetVideoMode`(反射)/`SetChannelMute`/`GetChannelMute`(反射)
- **输出**: `OnFrameReady` 事件（RLE16 格式，锁外触发）、`SoundBuffer` 属性、`GetFramePixels()`(RGBA 格式，供缩略图/截图用)、`GetFrameRle()`(RLE16 格式，联机发送用)
- **NesUserContext**: `_userName` 字段 + `SetUserName()` — Tick/Dispose 中设置 `NesUserContext.Current.Value`，finally 清理。确保 `_nes.Dispose()` 内的 SRAM 保存回调能获取正确 userName
- 内部使用 `SemaphoreSlim _nesLock(1,1)` + 静态 `_createLock(1,1)`

NESHostService 为 NESRunner 的 Scoped 薄包装——注入 `UserService`，构造时调用 `_runner.SetUserName()`，负责输入聚合和 CurrentRomId 管理。

### ROM 管理

`RomStorageService` 负责 ROM 的存储与管理：

- **浏览器上传**：管理员通过 `/admin/roms` 页面上传 ROM 文件（`.nes`/`.fds`/`.nsf`），调用 `ImportRomFromBytes`
- **`data/roms/` 存储目录**：导入后的 ROM 文件以 `{romId}.nes` 格式存储并设为 `FileAttributes.ReadOnly`
- **SHA-256 去重**：相同内容的 ROM 只入库一次
- **使用计数追踪**：`AddUsage`/`RemoveUsage` 防止删除正在运行的 ROM（标记 `IsLoadable=false` 替代）
- **`OnRomLibraryChanged` 事件**：导入/删除完成后触发，UI（RomList/RomLibrary）自动刷新

### 全局通知控件（CascadingValue 模式）

`MainLayout.razor` 在全局布局中放置 `NotificationToast` 和 `ConfirmDialog`，通过嵌套 `CascadingValue` 传递给所有子页面：

```razor
<NotificationToast @ref="_globalToast" />
<ConfirmDialog @ref="_globalConfirm" />
<CascadingValue Value="_globalToast">
<CascadingValue Value="_globalConfirm">
    @Body
</CascadingValue>
</CascadingValue>
```

子页面通过 `[CascadingParameter]` 获取引用：
```csharp
[CascadingParameter] internal NotificationToast Toast { get; set; } = default!;
[CascadingParameter] private ConfirmDialog Confirm { get; set; } = default!;
```

- **NotificationToast** — 右下角弹出，4 种类型：`Success`/`Warning`/`Error`/`Info`。调用 `Toast.Show(message, type, autoHideMs)`。自动消失 + generation 计数器防竞赛条件
- **ConfirmDialog** — NES CRT 风格确认弹窗，替代 JS `confirm()`。调用 `await Confirm.ShowAsync(title, message)` 返回 `Task<bool>`
- **枚举**: `NotificationType` 定义在 `Controls/NotificationType.cs`

### Emulator 统一页面（基类 + 布局组件分离）

`Emulator.razor` 继承 `EmulatorPageBase`，根据 `_isMobile` 分发到 `EmulatorDesktopLayout`/`EmulatorMobileLayout`。

**EmulatorPageBase** — 所有服务注入、状态字段、生命周期和业务逻辑集中在此基类中：
- **移动端检测**：双重验证——SSR 时 User-Agent 预判（`DetectMobileFromServer()`，无 JS 依赖）+ 交互式渲染时 JS `isMobileDevice()` 精确复核
- **模式检测**：`?room=` 参数或 `Multiplayer.CurrentRoom` → Multiplayer；`NesHost.IsRomLoaded` → Single
- **输入路由**：单机→`NesHost.SetControllerState`，联机→`Multiplayer.SendInputAsync`
- **帧来源**：单机→`NesHost.OnFrameReady`（本地 NESRunner，RLE16 编码），联机→`MultiplayerClientService` 事件→JS 直接解码 RLE
- **切页暂停/恢复**：`DisposeAsync`→`NesHost.Pause()`；`OnInit`→恢复 `_romId`/`_isPaused`；`OnAfterRender`→暂停时推送最后一帧防黑屏
- **联机切页保留**：`DisposeAsync` 仅取消事件订阅（不离开房间），SignalR 连接由 JS 维持；服务端 `OnDisconnectedAsync` 统一进入重连宽限期

**EmulatorDesktopLayout** — 经典三栏布局：LeftPanel | NESCanvas | RightPanel + 底部 ControlBar

**EmulatorMobileLayout** — 双模式：
- **竖屏**：精简状态栏 → Canvas+虚拟手柄 → ControlBarMobile → 抽屉面板（MobileDrawer）
- **横屏**：左侧 D-Pad | Canvas | 右侧 A/B 按钮 + 底部浮动 ControlBarMobile
- 通过 `getOrientation()` 预设方向避免布局闪烁，`listenOrientationChange` 实时切换

### 联机架构（JS SignalR 客户端模式）

联机通信使用 **浏览器端 SignalR 客户端**（非 Blazor Circuit），帧和音频数据在 JS 直接消费，不经过 Blazor Circuit 往返。

**Server 层 (Hub + RoomService):**
- **MultiplayerHub** (`/hubs/multiplayer`) — 15 Hub 方法 + OnDisconnectedAsync。使用 MessagePack Hub Protocol
- **IRoomService / RoomService** (Singleton) — 房间 CRUD + `RunFrameLoop`
- **INESInstanceManager / NESInstanceManager** (Singleton) — `ConcurrentDictionary<string, NESRunner>` 管理房间级 NESRunner
- **GameRoom** — `internal sealed class GameRoom : IAsyncDisposable`，Actor 模型：`Channel<Func<ValueTask>>` 命令队列（容量512，SingleReader）串行化所有状态变更。`Dictionary<string, RoomParticipant> Participants`（替代 ConcurrentDictionary）、`PlayerInputState[4]`、`AsyncManualResetEvent PauseGate`（替代 ManualResetEventSlim）、`RawRoomFrame` 帧管道记录体、`RoomParticipant`（含 ReconnectTokenHash）
- **断线重连**：`MarkDisconnected`（标记 IsConnected=false，保留重连宽限期）→ `JoinRoomAsync` 断线恢复块→恢复原槽位+角色；120s 宽限期后 `PerformCleanup` 清理；`OriginalHostUserId` 确保原房主重连恢复 Host 角色

**Web 层 (JS 客户端 + C# 控制面):**
- **`multiplayerClient.js`** — 浏览器 IIFE 模块，管理 SignalR 连接生命周期：
  - MessagePack Hub Protocol 序列化
  - 大小写转换（JS camelCase ↔ C# PascalCase）
  - **SessionStorage 重连**：`nes_mp_{roomId}` key，存储 `participantId`+`reconnectToken`+`expiresAt`
  - 自动重连 `[0, 2000, 5000, 10000]` 策略 + `onreconnected` 回调恢复房间会话
  - 帧/音频直接消费（RLE 解码 + AudioWorklet 播放），不经过 Blazor Circuit
- **`IMultiplayerClientService` / `MultiplayerClientService`** (Scoped) — C# 控制面：
  - 通过 `IJSRuntime` 调用 JS 客户端方法
  - 15 个 `[JSInvokable]` 回调接收 Hub 推送事件
  - C# 事件分发到 UI（`EmulatorPageBase` 订阅）
  - `EnsureConnectedAsync`：用户切换时自动 dispose+重建连接
  - `GetAccessToken()`：动态签发短时效安全票据
- **`IMultiplayerTicketService` / `MultiplayerTicketService`** (Singleton) — 签发联机连接认证票据（HMACSHA256）

**关键机制：**
- `_connToRoom`：ConcurrentDictionary，connectionId → roomId 映射
- `_roomLocks`：每个房间一个 SemaphoreSlim，保护 Join/Leave/Kick
- **房主回连**：Case 1（旧条目仍在 Players）+ Case 2（旧条目已清但 `OriginalHostUserId` 匹配→恢复Host）
- **玩家管理**：房主可踢出玩家（`KickPlayer`）、将观战者提升为玩家（`PromoteSpectator`）、将玩家降级为观战者（`DemotePlayer`）。提升/降级时同步更新 SignalR 传输组（PlayerGroup ↔ SpectatorGroup）
- **房间号格式**：`CreateRoomId()` 生成 6 位零填充数字（`000000`-`999999`），碰撞时重试最多 5 次
- **联机存档**：房主在 RightPanel 可切换"💾 存档"标签，使用 `SaveStatePanel`；联机存档缩略图通过 JS `getCanvasRgba` 从浏览器 Canvas 捕获（因联机时 NES 运行在服务端，NesHost 已卸载）
- **后台清理**：`PerformCleanup` (5min) 清理 DisconnectedAt > 120s 的幽灵条目
- 联机存档：`data/rooms/{roomId}/state/{romId}/`，DestroyRoom 时 MigrateRoomSavesToUser
- **Rle16Encoder** — 纯 C# RLE16 编码器（无外部依赖），联机帧压缩用

### 用户系统

- **UserService** (Scoped) — `CurrentUserName`(默认"Default")、`InitializeFromCookie(cookieValue, deviceId)`(HMAC + 设备关联)、`SwitchTo/Create/ChangePin/Delete/GetAllUsers`、`OnUserChanged` 事件
- **CookieSigner** — ASP.NET Core Data Protection 签名/验证（密钥持久化到 `data/keys/`，Cookie 跨重启有效）
- **UserPinHasher** — `PBKDF2(SHA256, 120,000迭代, 随机盐)`，兼容旧 SHA256 格式自动升级，5 次失败锁定 5 分钟
- **NesUserContext** — `AsyncLocal<string?>` 隐式传递 userName 给 Singleton 服务（NESRunner Tick/Dispose 设置，SupporterImpl 读取）
- **设备隔离**: UserInfo 含 `DeviceIds` 字段（`List<string>`），`nes_device` Cookie 持久化设备 GUID。`GetAllUsers()` 仅返回当前设备登录过的用户 + Default
- **创建/登录分离**: UserSelector 列表视图底部双按钮——"登录已有用户"（左）、"注册新用户"（右）
- **配置跟随**: `IConfigurationService.LoadUserConfig(userName)` — 读取 `data/users/{userName}/config.json`，**字段级原地复制**到 `_config`（不替换引用，Core 层自动感知）
- **ROM 收藏/历史**: `IRomStorageService` 的 `GetFavorites/AddFavorite/RemoveFavorite/IsFavorite` + `GetPlayHistory/AddPlayHistory`
- **Cookie 自动登录**: `MainLayout.razor` 读取 `nes_user` + `nes_device` Cookie → `InitializeFromCookie(cookieValue, deviceId)`
- **用户切换配置热加载**: `EmulatorPageBase.OnUserChanged` → `ConfigService.LoadUserConfig(userName)`

### 存档系统（v2.0）

- **用户隔离**: `data/state/{userName}/{romId}/slot_n.vns`、`data/save/{userName}/{romName}.sav`
- **联机房间**: `data/rooms/{roomId}/state/{romId}/`，关闭时迁移到房主
- **旧格式迁移**: `data/state/{romId}_slot{n}.vns` → `data/state/Default/{romId}/`，启动时一次性执行（`.migrated_v2` 标记）
- **原子写入**: `Utilities/AtomicFileWriter.cs` 应用于所有存档操作（写 .tmp + File.Move）
- `ISaveStateService` 所有方法含 `userName` 参数
- **SaveStatePanel**: 卡片网格 10 槽位（CRT 缩略图 + 底部操作栏），缩略图由 `GenerateThumbnail`（128×112 RGBA→base64）生成

### 工具类（Server/Utilities/）

| 工具类 | 用途 |
|--------|------|
| `AtomicFileWriter` | 原子文件写入（写 .tmp → File.Move），存档操作使用 |
| `AudioResampler` | 音频重采样（NES 原始采样率 → 目标输出采样率） |
| `Rle16Encoder` | 纯 C# RLE16 编码器（无外部依赖），单机+联机帧压缩，替代原 JPEG |
| `GamepadStateConverter` | `GamepadState` ↔ JSON 自定义序列化 |
| `KeyMappingConverter` | 键盘映射 ↔ JSON 自定义序列化 |
| `NESPalette` | NES 调色板（`GetColor()` 索引 0-63 查表转 RGBA） |
| `RomParser` | ROM 文件头解析（iNES/NES 2.0 格式） |

### 线程安全

- **ConvertFrameBuffer 在锁内执行** — NESRunner.Tick() 的 `_nesLock` 内，防止 Use-After-Dispose
- `SupporterImpl.CurrentRomId` 仅 NES 构造期间使用，受 NESRunner 静态 `_createLock` + finally 释放 + 锁内通过 `SupporterImpl` cast 设置
- 存/读档通过 Scoped `INESHostService.CurrentRomId` 定位 ROM，不依赖 Singleton `_supporter.CurrentRomId`
- `WebSoundDataBuffer` 使用有界 `Channel<byte>`（4096, DropOldest, SPSC），**每 NESRunner 独立创建**
- `InputPollingService` 使用 `ConcurrentDictionary` 按 ConnectionId 隔离
- **Singleton 不能注入 Scoped 依赖**。SaveStateService 通过调用方传 `userName`；SupporterImpl 通过 `NesUserContext.Current` (AsyncLocal) 获取 userName
- 联机 `PlayerInputState.ButtonFlags` 为 `volatile uint`（x64 原子读写）
- `RoomService._connToRoom` 为 `ConcurrentDictionary<string, string>`（O(1) 连接→房间查找）
- `GameRoom.Participants` 为 `ConcurrentDictionary<string, RoomParticipant>` — 使用 `TryAdd`/`TryRemove`（需 `out _` 参数），支持 EnqueueAsync 外 `UpdateSnapshot` 安全读取
- `RoomService._roomLocks` 已移除，改为 `GameRoom.EnqueueAsync()` Actor 模型串行化
- **断线重连**：`MarkDisconnectedAsync`（标记 IsConnected=false，房主断线→立即 `PromoteNextHost` 晋升）→ `JoinRoomAsync` 通过 `ReconnectToken`(SHA256 哈希) + 重连宽限期(120s)恢复原槽位；`OriginalHostUserId` 确保原房主重连恢复 Host 角色。`CleanupRoomAsync` 定时检测 `hostMissing`，无可用 Guest → 销毁房间
- **AtomicFileWriter**: 使用 per-file `SemaphoreSlim`（静态 `ConcurrentDictionary` 缓存）串行化写入 + GUID 前缀临时文件名避免并发冲突。`SemaphoreSlim` 对象不会自动清理（长期运行需关注内存）

### 多实例隔离 ⚠️

多设备同时单机游戏时需注意 Core 层静态状态：
- **APU**: `APU.cs` 的 HPF 状态变量 `tmp` 已改为**实例字段**（修复前为 `static`，多实例共享导致音频互相污染）
- **`_createLock`**: NESRunner 静态 `SemaphoreSlim(1,1)` 序列化 NES 构造，保护 `GameOption`/`CurrentRomId` 全局状态
- 音频/帧管线（WebSoundDataBuffer → AudioLoopService → EmulatorHub）全部 Scoped，每电路独立
- 客户端 AudioContext 每浏览器标签页独立，无跨标签通信

### 日志（SQLite 结构化存储）

日志系统使用 **Serilog + SQLite** 集中存储，替代旧的文件 Sink 架构。

**核心组件**（`Server/Logging/`）：

| 组件 | 职责 |
|------|------|
| `NesLogCategory` | 枚举：`System`/`Single`/`Multiplayer`/`Other`，区分日志来源域 |
| `NesLogContext` | `Begin(category, instanceTag)` 推入 `LogCategory`+`InstanceTag` 到 Serilog 上下文 |
| `NesLogEnricher` | `ILogEventEnricher`，无显式分类时默认 `LogCategory=System` |
| `SqliteLogSink` | Serilog Sink，WAL 模式、有界队列（`Interlocked` 原子计数，10000 上限满时静默丢弃）、每 100ms/100 条批量 INSERT |
| `NesLogMaintenanceService` | `IHostedService`：分级清理（Debug 3d / Info 7d / Warning 30d）+ `incremental_vacuum` + `VACUUM INTO` 备份 + `health-summary.log` 健康检查 |

**SQLite 表设计**：

```sql
CREATE TABLE Logs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Timestamp TEXT NOT NULL,  Level TEXT NOT NULL,
    LogCategory TEXT NOT NULL DEFAULT 'System',  -- 独立列 + 索引
    InstanceTag TEXT,         -- 独立列 + 索引（如 "Single 0001"、"Room 000001"）
    SourceContext TEXT,       -- 独立列（类名）
    ThreadId INTEGER,         -- 独立列
    Message TEXT,  Exception TEXT,  Properties TEXT  -- 其余 JSON
);
-- 索引: IX_Logs_Timestamp, IX_Logs_Level, IX_Logs_Instance, IX_Logs_Category,
--        IX_Logs_Level_Inst, IX_Logs_Cat_Level, IX_Logs_Level_Timestamp
```

**存储目录**：

```
data/logs/
├── logs.db               # 唯一日志存储（SQLite）
├── health-summary.log    # 健康检查文本报告
└── backup/               # 每日 VACUUM INTO 备份（保留 7 个）
```

**InstanceTag 作用域**：
- 单机：`NESHostService` 构造时 `NesLogContext.Begin(Single, "Single 0001")`，`Dispose()` 释放 → **覆盖整个实例生命周期**
- 联机：`RoomService` 每个房间方法 `NesLogContext.Begin(Multiplayer, "Room XXXXXX")` → **覆盖房间操作全流程**
- `NESRunner` 构造函数要求非 null 的 `ILogger<NESRunner>`（单机和联机均传入真实 Logger）

**Serilog 配置**（`Program.cs`）：
```csharp
.Enrich.With<NesLogEnricher>()
.WriteTo.Sink(new SqliteLogSink("data/logs/logs.db"))
#if DEBUG
.WriteTo.Console(Information+)
#endif
```

**关键特性**：
- **帧循环不阻塞**：`Emit()` 仅入队到 `ConcurrentQueue`，后台线程批量写入，`SemaphoreSlim.Wait(0)` 非阻塞刷盘
- **降级保护**：SQLite 初始化失败 → 所有日志操作静默降级为空操作，应用不崩溃
- **分级保留**：Debug 3 天 / Info 7 天 / Warning 30 天 / Error 永久
- **自动备份**：`VACUUM INTO`（备份+压缩一举两得），每天 3:00 + 关闭时
- **健康检查**：每 5 分钟 SQL 聚合查询 → `health-summary.log`（含错误摘要 + 生命周期配对检测）
- **Core 噪音抑制**：`DebugerImpl` 覆写为 Warning

### ROM 管理（SQLite 存储）

ROM 元数据、用户收藏和游玩历史使用 **SQLite** 存储（`data/roms.db`），替代旧的 JSON 文件方案。

**核心组件**：

| 组件 | 路径 | 职责 |
|------|------|------|
| `RomDatabase` | `Server/Data/RomDatabase.cs` | SQLite 访问层：建表、CRUD、WAL 模式、`_readLock`/`_writeLock` 双锁并发控制 |
| `RomStorageService` | `Server/Services/RomStorage/` | 业务逻辑层：ROM 导入/删除、使用计数、SQLite 持久化。注入 `RomDatabase` |

**SQLite 表设计**：

```sql
-- RomMetadata（替代 roms_metadata.json，HeaderInfo 展开为列）
CREATE TABLE RomMetadata (
    RomId TEXT PRIMARY KEY,  FileSize, GameName, UploadedAt, IsLoadable,
    FileHash,
    HeaderIsValid, HeaderGameName, MapperNo, PrgRomSize, ChrRomSize,
    HasSRAM, HasTrainer, Mirroring, CRC32, Region, IsVsUnisystem, IsFDS, IsNSF
);
-- UserFavorites：UserName + RomId 复合主键
-- PlayHistory：Id 自增，按 UserName+PlayedAt 查询，保留最近 20 条/用户
```

**存储目录**：

```
data/
├── roms.db                # ROM 元数据 + 收藏 + 历史（SQLite）
├── roms/{romId}.nes       # ROM 二进制文件（文件系统，不变）
├── logs/logs.db           # 日志数据库（独立）
└── state/                 # 存档（JSON 文件，不变）
```

**关键设计**：
- `IRomStorageService` 接口不变——所有调用方零改动
- 三个 `ConcurrentDictionary`（`_romIndex`、`_hashIndex`、`_sourcePathIndex`）被 SQL 查询替代
- `SaveMetadata()`/`LoadMetadata()` 被删除——SQLite 事务天然原子
- `RomDatabase._readLock` 和 `_writeLock` 使用独立 `SemaphoreSlim(1,1)`，5 秒超时
- 初始化失败时 `_connection == null` → 所有方法静默降级（返回空列表/null/false）
- ROM 二进制文件保留在 `data/roms/{romId}.nes`（文件系统）
- **RomDatabase 列序号**: `ReadRomInfo` 按 20 列（0-19）硬编码序号读取。`RomColumns`、`CREATE TABLE`、`INSERT`、`UPDATE`、`BindRomParams` 必须保持完全一致的列序。增删列时需同步更新全部 5 处

### 按键映射系统（Web 运行时）

`CfgWebKeyMap`（Core 层新增）存储 NES 按钮名 → 浏览器 `KeyboardEvent.code` 字符串映射。

- **配置层**: `CfgWebKeyMap.Player1` — `Dictionary<string,string>`，默认 WASD 方向 + K/J AB + Enter START + Shift SELECT
- **UI 层**: `InputConfigPanel.razor` 修改键位，立即通过 `Config.UpdateConfig()` 持久化到 `emulator.json` → `webKeyMap` 字段
- **JS 桥接**: `EmulatorPageBase.PushKeyMapToJs()` → 序列化 Player1 → `window.setKeyMap(json)`
- **运行时**: `emulatorInput.js` keydown handler 查询 `currentKeyMap[key]`，未匹配时回退到默认映射
- **Numpad 兼容**: `setKeyMap()` 自动补充 NumpadEnter→START、Numpad8/2/4/6→方向键
- **用户切换**: `ConfigurationService.CopyConfigFields` 包含 `webKeyMap` 字段复制

### 多按键方案系统（v2.0）

`CfgWebKeyMap` 支持多套命名按键方案和端口自由分配：

- **数据模型**: `CfgWebKeyMap.Profiles`（`List<CfgKeyProfile>`，每项含 `Name`+`KeyMap`）+ `PortProfileAssignment`（`int[4]`，端口→方案索引）
- **构造默认**: `Profiles` 初始为空，由 `ConfigurationService.EnsureDefaultWebKeyMap()` 填充 "默认" 方案
- **UI 入口**: 
  - Settings 页面 → "按键方案" 标签 → `InputConfigPanel.razor`（方案管理 + 键位编辑 + P1~P4 端口分配）
  - 模拟器桌面端 → ControlBar 🎮 按钮打开 `KeyProfileModal.razor`（单机联机通用，打开时自动暂停游戏）
- **JS 多端口**: `emulatorInput.js` 使用 `portFlags[4]` 替代单一 `currentFlags`，`setKeyProfiles(profilesJson, assignmentJson)` + `setPortAssignment(json)` 独立更新
- **联机防篡改**: `OnInputChangeCombined(raw0~raw3)` 中仅取 `mySlot` 端口的 flags 发送，其余丢弃
- **单机多P**: `NESHostService.LoadRomAsync` 根据活跃端口数自动判断 `fourPlayer`（≥2 个不同方案 → `true`）
- **联机槽位重分配**: 房主在 `PlayerList` 中通过 `<select>` 下拉框移动/交换玩家 NES 端口 → `MultiplayerHub.ReassignSlot` → `RoomService.ReassignSlotAsync`（命令队列串行，占用则交换）
- **CSS**: `app.css` 中 `.pl-slot-select`、`.pl-profile-dropdown`、`.nes-select-sm` 遵循 NES 复古风格

### SSR 安全模式

Blazor Server 的 SSR 预渲染阶段 JS 互操作不可用。必须遵循以下模式：

- **页面级**: `OnInitializedAsync` 中的 JS 调用包裹 `try/catch(InvalidOperationException)`，交互式渲染后 `OnAfterRenderAsync(firstRender)` 补拉数据（参考 `Lobby.razor`）
- **组件级**: 所有 JS 互操作调用方（如 `OnMyProfileChanged`→`JS.InvokeVoidAsync`）用 `try/catch(Exception)` 守卫
- **Hub 方法**: 除 `CreateRoom`/`JoinRoom`/`LeaveRoom` 外，其余方法用 `TryGetActorRoom` 替代 `GetActorRoom`——重连窗口期内静默返回而非抛异常导致 Circuit 崩溃

### UI 设计系统（NES 复古像素风）

所有弹窗和面板遵循 NES CRT 显示器隐喻：
- **CSS 变量**: `app.css` 的 `:root` 定义了 `--nes-darkest`、`--nes-dark`、`--nes-panel`、`--nes-red`、`--nes-gold`、`--nes-cream`、`--nes-font-display` 等令牌
- **弹窗外壳**: `.modal-custom` 3px 粗面板框 + 红色辉光 + CRT 内阴影
- **按钮**: `.nes-btn-user-primary` 3D 按压效果（`box-shadow` 底部阴影 → `:active` 时 `translateY` 下沉）
- **重连弹窗**: `ReconnectModal` 使用像素字体标题 + 像素方块闪烁动画 + NES 红色按钮 + CRT 扫描线

### 移动端适配

- **方向检测**: 服务端 User-Agent 预判（首屏无闪烁）+ 客户端 JS `isMobileDevice()` 复核 + `getOrientation()` 预设方向 + `listenOrientationChange` 实时切换
- **布局分离**: 桌面端 `EmulatorDesktopLayout`（三栏并列）、移动端 `EmulatorMobileLayout`（竖屏/横屏双模式）
- **虚拟手柄**: `VirtualGamepad` 支持 `portrait`（全手柄）、`landscape-dpad`（左 D-Pad）、`landscape-actions`（右 A/B）三种模式
- **抽屉面板**: `MobileDrawer` 组件封装滑入动画，左侧 ROM 列表和右侧存档/聊天通过按钮切换显隐
- **NavMenu**: 汉堡菜单使用 Blazor 原生 `@onclick` 切换（非 Bootstrap JS `data-bs-toggle`），展开时显示遮罩层
- **CSS 条件加载**: `app.mobile.css` 通过 `<link media="(max-width: 768px)">` 仅在移动端加载
- **ROM 库网格**: 所有断点使用 `repeat(auto-fill, minmax(Xpx, 1fr))`，卡片宽度自适应屏幕
- **启动地址**: `launchSettings.json` 使用 `http://0.0.0.0:5279`，局域网内设备可通过本机 IP 访问

### 权限与角色系统

- **UserInfo.Role** — 字符串字段，`"Admin"` 或 `"User"`（默认）。存储在 `data/users/{Name}.json`，新旧 JSON 兼容（缺失时默认 `"User"`）
- **UserService 角色方法**：
  - `IsAdmin(userName?)` — 检查指定用户或当前用户是否为 Admin（每次从磁盘加载，无缓存）
  - `SetUserRole(userName, role)` — 设置角色。校验：操作者必须是 Admin、不能降级自己、不能降级最后一个 Admin。写入审计日志
  - `InternalSetUserRole(userName, role)` — 绕过 IsAdmin 检查的内部方法，供 `AdminBootstrapExtensions` 启动引导使用
  - `AdminDeleteUser(userName)` — 管理员删除用户，强制清理即时存档+SRAM+用户配置。校验：不能删除自己、不能删除 Default、不能删除最后一个 Admin
  - `GetAllUsersGlobal()` — 返回全部用户（不受设备过滤），供管理页面使用
- **管理员引导** — `appsettings.json` 的 `AdminUsers` 配置列表。启动时 `AdminBootstrapExtensions.EnsureAdminUsers()` 自动创建/提升。标记文件 `data/users/.admin-bootstrapped` 确保幂等
- **授权模式** — 页面级 `OnInitialized` 中 `if (!UserService.IsAdmin()) Nav.NavigateTo("/")`，不使用 `[Authorize]`（Blazor Server 不支持开箱即用）。Cookie 不含角色信息（始终从服务端文件读取）
- **管理页面** — `/admin/users`、`/admin/roms`、`/admin/logs`。NavMenu 按 `_isAdmin` + `OnUserChanged` 事件条件渲染，使用 `/` 前缀绝对路径。所有页面订阅 `OnUserChanged` 在角色变更时自动退出

### ROM 管理增强

- **IRomStorageService** 新增：
  - `ImportRomFromBytes(fileName, romBytes)` — 浏览器上传 ROM（SHA-256 去重 + 文件头校验 + 8MB 限制）
  - `RenameRom(romId, newGameName)` — 重命名 GameName（仅元数据，不影响文件）
  - `GetUsageCount/GetAllUsageCounts/IsPendingDelete` — 使用计数与待删除状态查询
- **PendingDelete 机制** — ROM 使用中时标记 `PendingDelete=true` + `IsLoadable=false`，`RemoveUsage` 计数归零时自动物理删除。`RomDatabase.RomMetadata` 表有 `PendingDelete` 列（ALTER TABLE 幂等添加）。`RomFileInfo.PendingDelete` 标记 `[JsonIgnore]`
- **缓存淘汰** — `RomStorageService._romCache` 使用 `ConcurrentDictionary`，`EnsureCacheCapacity` 按 FIFO 淘汰（依赖未定义的迭代顺序，近似而非精确 LRU）
- **时区一致性** — `UploadedAt` 统一使用 `DateTime.UtcNow`（修复了 `ImportRomFromBytes` 中混用 `DateTime.Now` 的问题）

### 日志上下文模式（ForContext vs PushProperty）⚠️

- **核心原则**：`LogContext.PushProperty`（AsyncLocal）在 Blazor Server 中不可靠——DI 构造和 UI 事件处理运行在不同 ExecutionContext。必须使用 `Serilog.ILogger.ForContext()` 创建预附加属性的 Logger。
- **正确模式**（所有单机/联机服务已统一）：
  ```csharp
  _log = Serilog.Log.Logger.ForContext("SourceContext", typeof(MyService).FullName!)
      .ForContext("LogCategory", "Single")     // 或 "Multiplayer"
      .ForContext("InstanceTag", instanceTag); // "Single 0001" / "Room 000001"
  _log.Information("...");  // Serilog 原生方法，非 LogInformation 扩展
  ```
- **DI 注入的 ILogger\<T\> 不能 `as Serilog.ILogger`** — 运行时类型是 `SerilogLogger<T>`（包装器），不直接实现 `Serilog.ILogger` 接口。必须通过 `Serilog.Log.Logger.ForContext(...)` 静态方法创建
- **已弃用**：`NesLogContext.Begin()`（`LogContext.PushProperty` 实现）— 标记 `[Obsolete]`。RoomService 已全部迁移到 `RoomLog(roomId)` 辅助方法
- **Console 输出模板**包含 InstanceTag：`[{Level:u3}] [{LogCategory}] [{InstanceTag}] [{SourceContext}] {Message:lj}`
- **LogQueryService** — Singleton 只读 SQLite 查询，WAL 模式不阻塞写入。支持 Level/Category/InstanceTag/时间/关键词过滤 + ESCAPE 防注入 + 分页（50条/页，上限200）。`GetDistinctInstanceTags()` 供 UI 下拉框
- **日志时间显示** — `AdminLogs.razor.FormatTime` 解析 ISO 8601 UTC 时间戳并转 `ToLocalTime()`

### Mapper016 EEPROM 修复

- `Mapper016` 构造函数初始化 `x24c01 = new X24C01(); x24c02 = new X24C02();`（修复 C++ 移植遗留的 NPE，影响 Datach 系列 ROM）

### 重要约定

**Program.cs 启动流程：**

```
① Serilog 配置（SQLite Sink + NesLogEnricher + #if DEBUG Console + SelfLog）
② builder.Host.UseSerilog() + AddDataProtection（密钥持久化 data/keys/）
③ AddRateLimiter（emulator-connect 30/min/IP + multiplayer-connect 20/min/IP）
④ AddHttpContextAccessor() + AddNesEmulatorServices() + AddNesSignalR()
⑤ AddHostedService（NesLogMaintenanceService）
⑥ AddRazorComponents().AddInteractiveServerComponents()
⑦ app.InitializeNesCore()
⑧ 中间件管道：
   ExceptionHandler(prod) → ForwardedHeaders(XForwardedFor) → StatusCodePages
   → RateLimiter → Auth → CSP/安全头 → Antiforgery
   → MapStaticAssets → MapHub(emulator/multiplayer) → MapRazorComponents
```

**部署模式：** 应用纯 HTTP。TLS 由 nginx 反代或 Kestrel TLS 配置处理。`UseHttpsRedirection` 和 `UseHsts` 已移除。`UseForwardedHeaders(XForwardedFor)` 始终启用——信任 loopback(127.0.0.0/8)，无代理时自动回退 `RemoteIpAddress`。

**CSP:** `script-src 'self' 'unsafe-inline' 'unsafe-eval'`。`'unsafe-eval'` 为 Blazor Server JS 互操作必需。

**Dispose 模式：** `EmulatorPageBase` 实现 `IAsyncDisposable` + `async ValueTask DisposeAsync()`，每个后台服务 StopAsync 独立 try-catch。`EmulatorMobileLayout` 也实现 `IAsyncDisposable`（清理方向监听）。NESRunner 为同步 `IDisposable`（SemaphoreSlim.Wait 3s 超时保护）。

**初始化顺序：** `CoreIntegrationExtensions.InitializeNesCore()`：① `Debuger.Setup` → ② `LoadConfig` → ③ `Supporter.Setup` → ④ 创建 data/、data/roms/ 等子目录 → ⑤ 存档迁移 `MigrateFromFlatFormat()`

**PPU 像素格式 & 统一帧管线：** `GetScreenPtr()` 返回 `uint*`（6-bit 调色板索引 0-63）。`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表生成 RGBA `_frameBuffer`(229KB)，供 `GetFramePixels()`（缩略图/存档用）。同时 `EncodeRle()` 将调色板索引经 `Rle16Encoder.Encode` 压缩为 RLE16 格式（典型 200-2000 字节），通过 `OnFrameReady` 事件发送给单机 Blazor Circuit 和联机 SignalR。JS 端 `renderNesRle` 统一解码+查表渲染到 Canvas。

**存档路径常量：** `SaveStateService` 内部 `GetStateRomDir(userName, romId)` → `data/state/{userName}/{romId}/`；`GetUserSaveDir(userName)` → `data/save/{userName}/`。

**帧预算补偿：** 单机 FrameTimerService（int 债务）和联机 RunFrameLoop（double 债务）均实现，上限 10 帧。

**Data Protection 密钥与 Antiforgery** — 密钥持久化到 `data/keys/`。开发时若清除过该目录，浏览器中旧的 `.AspNetCore.Antiforgery.*` Cookie 无法被新密钥解密，页面提交会抛出 `AntiforgeryValidationException: The antiforgery token could not be decrypted`。**解决**：清除浏览器 Cookie 或用无痕窗口重新打开 `http://localhost:5279`。

**Cookie 认证：** `Program.cs` 注册 `AddHttpContextAccessor()` 和 Data Protection，密钥持久化到 `data/keys/`。`MainLayout.razor` 在 SSR 阶段读取 `nes_user` Cookie，经 PersistentComponentState 传递后调用 `UserService.InitializeFromCookie()`；验证失败回退 Default。Cookie 不含 `Secure` 标志——公网段由 nginx HTTPS 加密。通过 `emulatorInput.js` 中的 `window.setCookie`/`window.clearCookie` 命名函数写入，不再使用 `eval()`。

**SRAM 存档：** `SupporterImpl.SaveSRAMToFile` / `LoadSRAMFromFile` 通过 `NesUserContext` 获取当前用户名，委托 `SaveStateService` 写入/读取 `data/save/{userName}/{romName}.sav`。注意：`ISupporterImpl` 同时有旧式 `OpenFile(path, name)`，但 SRAM 必须用新的 `LoadSRAMFromFile` 才能正确获得用户上下文。

## 测试基础设施

### 核心测试工具

| 工具 | 文件 | 用途 |
|------|------|------|
| `ManualTimeProvider` | `Tests/TestInfrastructure/ManualTimeProvider.cs` | 可控虚拟时钟，`Advance(delta)` 触发定时器回调，替代真实等待 |
| `CountingSignal` | `Tests/TestInfrastructure/CountingSignal.cs` | 线程安全计数信号，`WaitUntilAsync(threshold, timeout)` 异步同步 |
| `TestRomFactory` | `Tests/TestInfrastructure/TestRomFactory.cs` | 确定性 iNES Mapper 0 ROM 生成器，SHA-256 锁定 |
| `NesCoreFixture` | `Tests/TestInfrastructure/NesCoreFixture.cs` | xUnit Collection fixture，初始化 Core 静态状态（串行执行） |

### Fake 服务

| Fake | 实现接口 | 关键能力 |
|------|----------|----------|
| `FakeSupporter` | `ISupporterImpl` | 内存 ROM/SRAM/FDS 操作，记录到 `ConcurrentQueue` |
| `FakeNesHostService` | `INESHostService` | 可设置状态，带 `CountingSignal`（StateProbed/Ticked/SaveStateRead） |
| `FakeRomStorage` | `IRomStorageService` | 内存 ROM 存储，`AddRom` + `GetRomBytes`，支持 `OnRomLibraryChanged` 事件 |
| `FakeSaveStateService` | `ISaveStateService` | 记录存档调用到队列，支持 `ThrowOnNextSave` 一次性异常注入 |
| `FakeAudioService` | `IAudioService` | 预设采样队列，支持 `ThrowOnNextCollect` |
| `FakeMultiplayerTicketService` | `IMultiplayerTicketService` | 绕过 Data Protection，票据格式 `"{userId}|{userName}"` |
| `FakeRoomService` | `IRoomService` | 内存房间管理，支持密码/重连令牌/断线追踪 |

### §10 Hub 集成测试

用 `Host.CreateDefaultBuilder` 构建最小 Kestrel 宿主（无需 Web 项目引用），注入 Fake 服务：
```csharp
Host.CreateDefaultBuilder().ConfigureWebHost(web => {
    web.UseKestrel(); web.UseUrls("http://127.0.0.1:0");
    web.ConfigureServices(services => {
        services.AddAuthentication().AddScheme<..., MultiplayerAuthenticationHandler>(...);
        services.AddAuthorization(options => options.AddPolicy("Multiplayer", ...));
        services.AddSingleton<IMultiplayerTicketService>(new FakeMultiplayerTicketService());
        services.AddSingleton<IRoomService>(new FakeRoomService());
        services.AddSignalR().AddMessagePackProtocol();
    });
    web.Configure(app => { app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        app.UseEndpoints(e => e.MapHub<MultiplayerHub>("/hubs/multiplayer").RequireAuthorization("Multiplayer")); });
});
```
客户端通过 `?access_token={userId}|{userName}` 连接。

### 运行测试

```bash
dotnet test                                          # 全量（616 项，~3s）
dotnet test --filter "FullyQualifiedName~NESHostService"   # 单类
dotnet test --filter "FullyQualifiedName~GameRoomAuthorization" # 单类
dotnet test --filter "test_name"                           # 单个方法
dotnet test --filter "FullyQualifiedName~Integration"      # §10 集成测试（需 Kestrel）
dotnet test --filter "FullyQualifiedName~Architecture"     # 架构/DI 测试
```

### 测试模式规则

- 时间测试用 `ManualTimeProvider`，禁止 `Thread.Sleep`/`Task.Delay`
- 并发测试用 `TaskCompletionSource` 起跑门，禁止依赖线程调度
- Core 测试加入 `[Collection(NesCoreCollection.Name)]` 串行
- 文件测试用 GUID 临时目录，`Dispose` 清理

## 项目阶段状态

| 维度 | 状态 |
|------|------|
| 单机/联机统一界面 | ✅ 已完成：`Emulator.razor` + `EmulatorPageBase` 基类 + 桌面/移动布局分离 + 双击暂停 + 暂停覆盖层 + GainNode 统一音量 |
| 联机架构 | ✅ 已完成：JS SignalR 客户端 + SessionStorage 重连 + MessagePack 协议 + 安全票据 + 房主恢复+断线晋升 + 玩家管理(踢出/提升/降级) + 联机存档(缩略图Canvas捕获) + 延迟测量 + 观战者音频 |
| 帧传输 | ✅ 已完成：RLE16 统一帧管线（单机+联机共用 renderNesRle），无损画质，200-2000字节/帧 |
| UI 优化 | ✅ 已完成：面板240px统一 + CSS令牌扩展(--nes-green/--nes-amber) + 死CSS清理~400行 + 共享标签类 + 设置页精简 + 控制栏音量滑块 + 端口P1-P4 + 卡片双层布局 |
| 权限系统 | ✅ 已完成：Admin/User 二级角色 + UserInfo.Role + SetUserRole/AdminDeleteUser/InternalSetUserRole + 管理员启动引导(appsettings.json) |
| 管理页面 | ✅ 已完成：`/admin/users`用户管理 + `/admin/roms`ROM管理(上传/重命名/删除/PendingDelete) + `/admin/logs`日志查看(过滤/分页/Instance分类) |
| 日志管道 | ✅ 已完成：ForContext 替代 PushProperty(AsyncLocal) + NESRunner/RoomService/MultiplayerHub 日志上下文 + LIKE ESCAPE 防注入 |
| Phase 5 待实现 | Rewind、速度模式(50%/200%)、PAL/NTSC 切换、4P 适配器、FDS/NSF 支持、录像回放、房主迁移 |
| 测试 | `YXS-NES-Blazor.Tests` 含 616 项测试，覆盖 §6-§12 全部 xUnit 可达节 80%+；§10 Hub 集成已落地；§13-18 需 Playwright/Kestrel 专项环境 |
| Mapper016 | ✅ 修复：EEPROM 芯片初始化（x24c01/x24c02），Datach 系列 ROM 不再 NPE |
| CI/CD | `.github/workflows/` 目录存在但为空 |
| 代码风格 | 无 `.editorconfig`（不强制编码风格规范） |
| Core 警告/移植审查 | ✅ 已完成：72→0 警告消除 + 18 个 C++ 移植 Bug 修复（CRAM 映射/PPU 裁剪/ISB 周期/EEPROM 指针等） |

## 关键陷阱与注意事项 ⚠️

### C++ 移植常见错误模式

本项目从 [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) (C++) 移植，以下模式曾多次出现，审查代码时重点检查：

| 模式 | 示例 | 后果 |
|------|------|------|
| **`i` 与 `1` 字形混淆** | `bank * 8 + 1` 应为 `bank * 8 + i`；`*(int*)p[4]` 应为 `*((int*)&p[4])` | 循环全部迭代使用同一值；野指针崩溃 |
| **值类型与 null 比较** | `if (irq_enable != null)` 对 `byte` 类型 | 永远为 true，IRQ 逻辑失效 |
| **自赋值** | `cur_sample = cur_sample;` / `irq_counter = irq_counter;` | 无操作，应为其他变量 |
| **C++ fall-through 被误加 break** | switch case 在 C++ 有意贯穿，C# 移植时机械添加 `break;` | 逻辑截断（如 Mapper062 $8700） |
| **`#if FALSE` 包裹的正确实现** | `#if FALSE//0` 中注释掉的方法（如 Mapper003.WriteLow） | 功能缺失 |
| **循环变量未使用** | `for (i=0;i<N;i++) { ... + 1; }` — `i` 未出现在循环体 | 同 `i`/`1` 混淆 |
| **指针运算优先级** | `*(int*)p[4]`（先取字节值再当指针）vs `*(int*)(p+4)`（指针偏移） | 读随机内存地址 |
| **存档数据遗漏** | 仅序列化 MMU 寄存器，遗漏 PPU 内部状态（loopy_y/shift/bChrLatch 等） | 存档恢复后画面异常 |

**审查建议**：对每个 for 循环，确认循环变量在循环体中被正确使用；对每个 `== 0`/`!= 0` 条件，确认符号方向与硬件规范一致。

### ManualTimeProvider + PeriodicTimer 异步调度限制

`PeriodicTimer` 内部使用 `ManualResetValueTaskSource` 且 `RunContinuationsAsynchronously = true`。`ManualTimeProvider.Advance()` 同步触发回调后，`await timer.WaitForNextTickAsync()` 的 continuation 排入 ThreadPool 而非内联执行。**测试中 `Advance()` 返回后不能立即断言副作用**——需用 `CountingSignal.WaitUntilAsync()` 等待异步 continuation 完成。

目前 `AudioLoopService` 的 happy path（定时器触发→采集→推送）因此无法确定性测试，改为反射直接调用 `CollectAndPushAsync` 覆盖异常路径。

### 枚举序列化链：MessagePack → JS → STJ

联机数据流经过三次序列化：C# → MessagePack(整数) → JS msgpack(数字) → JSInterop JSON → STJ 反序列化。枚举类型需要：
- **C# 端**: 添加 `[JsonConverter(typeof(JsonStringEnumConverter))]`（`RoomState`、`PlayerRole` 已添加）
- **JS 端**: `multiplayerClient.js` 的 `normalizeEnumValues()` 将 MessagePack 整数转为 PascalCase 字符串（匹配 C# 枚举名）
- 缺少任一侧都会导致反序列化失败

### Rle16Encoder 格式说明

`Rle16Encoder` 实现调色板索引的 RLE16 压缩编码。格式：1 字节标签（`0x00`=RAW 回退，`0x01`=RLE16），后接数据体。运行体 2 字节（高 6 位颜色索引 + 低 10 位运行长度 1-1024）。RAW 回退阈值 57345 字节（与 256×224 索引像素数组等大），保证最坏情况不超过此大小。

### 编码循环异常处理

`RoomService.RunEncodeLoopAsync` 的 try-catch 必须在 `await foreach` 循环**内部**，包裹单次迭代。若包裹整个循环，任一帧异常会导致编码循环永久终止，所有玩家停止收到音视频。

### 联机帧管线启动顺序

`StartGameAsync`/`ChangeGameAsync` 必须先广播 `GameStarted` 再调用 `StartFramePipelines`。反序会导致客户端 Canvas 尚未创建时帧已到达，帧被 `pendingFrame` 缓冲但首帧可能丢失。

### 枚举值不可插入中间

`RoomState` 新增 `Starting` 时插入在 `Waiting` 和 `Playing` 之间，导致 `Playing`/`Paused`/`Closing` 的值（1→2, 2→3, 3→4）全部偏移。MessagePack 使用整数，旧客户端可能将 `Playing`(2) 误读为旧 `Paused`(2)。

### 联机模式 NESRunner 必须传 ILogger（现为强制要求）

`NESRunner` 构造函数要求非 null 的 `ILogger<NESRunner>`（已从 `ILogger<NESRunner>?` 改为强制参数）。单机 `NESHostService` 和联机 `NESInstanceManager` 均通过 DI 注入真实 Logger。`Tick()` 中 APU/PPU 异常通过 Logger 记录，不再静默丢弃。

### 非 async Task 方法不能用 `return default`

非 async 的 `Task<T>` 返回方法中，`return default` 返回 `null`（而非 `Task.FromResult<T>(null)`）。调用方 `await` null 会触发 `NullReferenceException`。正确写法：
```csharp
// 错误：return default; → 返回 null Task
// 正确：return Task.FromResult<byte[]?>(null);
```

### JS→Blazor 字节数组传递必须用 Uint8Array

Blazor JS 互操作无法将普通 JS 数组反序列化为 C# `byte[]`，会抛出 `JSON serialization is attempting to deserialize an unexpected byte array`。JS 端必须返回 `new Uint8Array(buffer)`，不能返回 `Array.from(typedArray)`。

### ConcurrentDictionary.TryRemove 必须传 out 参数

`ConcurrentDictionary.TryRemove(key)` 不存在（与 `Dictionary.Remove(key)` 不同）。必须写 `TryRemove(key, out _)`。忘记 `out _` → CS7036 编译错误。

### AtomicFileWriter 信号量永不清理

`AtomicFileWriter._locks`（`ConcurrentDictionary<string, SemaphoreSlim>`）静态字典条目永不删除。删除用户/房间配置后对应锁仍驻留。长期运行建议添加 LRU 清理。

### 联机延迟测量：JS 端 Ping vs ReportLatency

`multiplayerClient.js` 延迟测量用 `connection.invoke('Ping', Date.now())`（避免发送虚假延迟值），再用 `connection.send('ReportLatency', rtt)` 发送实际 RTT。**不要用 `ReportLatency` 做 ping 测量**——会导致 UI 闪现虚假 1ms 延迟。

### 音频音量：GainNode 控制 vs PCM 缩放

音量由 Web Audio API `GainNode`（`emulatorAudio.js`）统一控制，单机/联机共用同一 AudioContext。`AudioVolumeUtility.ScaleVolume` 保留但不再调用。`EmulatorPageBase.OnVolumeChanged` 直接调用 `JS.InvokeVoidAsync("setAudioVolume", _volume)` 推送到 JS。

### 联机面板布局

联机模式下 `LeftPanel` = 房间信息卡 + PlayerList；`RightPanel` = ROM 列表标签 + 存档标签（房主）。两者宽度统一 240px。非房主 `pl-slot-actions` 不渲染空 div。

### SaveStatePanel 页脚

已移除 `save-footer-indicator`（"槽位 X"）和 `save-footer-spacer`。按钮简化为 `💾存档` `📂读档` `🗑删除`（带 tooltip）。读档按钮改为金色（`--nes-gold`）。


### DisposeNesOnly 必须先 RemoveUsage 再清空 CurrentRomId

`NESRunner.DisposeNesOnly()`（ROM 切换时调用）在清空 `CurrentRomId` 之前**必须**调用 `_romStorage?.RemoveUsage(CurrentRomId)`。否则后续 `Dispose()` 中 `CurrentRomId == null` 的守卫会跳过 `RemoveUsage`，导致 usageCount 永久泄漏——每次切换 ROM 泄漏一次，累积后大量 ROM 无法被删除。

### RemoveUsage 必须用 CAS 循环保证原子性

`_usageCounts[romId] = count - 1` 是**非原子**的 read-modify-write。两个并发 `RemoveUsage` 可能同时读到 `count=3`，都写入 `2`，丢失一次递减。正确做法：使用 `ConcurrentDictionary.TryUpdate(romId, count - 1, count)` 的 CAS 循环，失败则重试。

### SaveMetadata 必须原子写入

`RomStorageService.SaveMetadata()` 直接 `File.WriteAllText` 覆写 `roms_metadata.json` 不是原子操作。进程崩溃/断电时文件可能处于截断状态，导致重启后**整个 ROM 元数据丢失**。正确做法：写入临时文件 `_metadataPath + ".tmp"`，再 `File.Move(temp, target, overwrite: true)`（同卷原子替换）。

### Blazor Server 中 LogContext.PushProperty 不跨渲染周期流通

`Serilog.Context.LogContext.PushProperty` 依赖 `AsyncLocal`。Blazor Server 中 DI 构造和 UI 事件处理运行在不同 `ExecutionContext`，`AsyncLocal` 值不会从构造函数流向 LoadRomAsync 等用户交互方法。**正确做法**：使用 `((Serilog.ILogger)_logger).ForContext("LogCategory", "Single").ForContext("InstanceTag", tag)` 在日志事件级别附加属性，不依赖 `AsyncLocal`。

```csharp
// ❌ 错误：构造函数 scope 不会流向 UI 事件方法
_logScope = NesLogContext.Begin(NesLogCategory.Single, _instanceTag);

// ✅ 正确：ForContext 附加属性到日志事件本身
_log = ((Serilog.ILogger)_logger).ForContext("LogCategory", "Single").ForContext("InstanceTag", _instanceTag);
_log.Information("...");  // 使用 _log 而非 _logger
```

同样原因，`Microsoft.Extensions.Logging.ILogger.BeginScope()` 在 Blazor Server 中也不可靠。RoomService 的 `NesLogContext.Begin` 在 EnqueueAsync 回调内部也因 Channel 线程切换而失效——应使用 `RoomLog()` 辅助方法内联 `ForContext`。

### SqliteConnectionStringBuilder 不接受裸文件路径

`new SqliteConnectionStringBuilder("D:\\path\\to\\db")` 抛出 `ArgumentException`。必须使用 `$"Data Source={path}"` 格式。`SqliteLogSink` 和 `RomDatabase` 构造函数均接受文件路径，内部构建连接字符串。

### 服务跨导航存活（Scoped 生命周期）

NESHostService、FrameTimerService、AudioLoopService、AutoSaveService 均为 Scoped（每 Blazor Circuit 独立），天然跨页面导航存活。`EmulatorPageBase.DisposeAsync` 中应只调用 `NesHost.Pause()`，**不应调用后台服务的 `StopAsync()`**——否则切回时服务已死、无声音无帧。`OnAfterRenderAsync(firstRender)` 中检测 `_isRomLoaded` 时调用 `EnsureSinglePlayerPipeline()` 恢复事件订阅。

### data/roms/ 文件为只读，删除前需恢复

导入的 ROM 文件 `data/roms/{romId}.nes` 会设 `FileAttributes.ReadOnly`。删除时必须先 `File.SetAttributes(path, FileAttributes.Normal)` 再 `File.Delete(path)`，否则抛出 `UnauthorizedAccessException`。

### DISKSYS.ROM 大小写（Linux）

`SupporterImpl.OpenFile_DISKSYS()` 使用 `Directory.EnumerateFiles(biosDir, "DISKSYS.ROM", MatchCasing.CaseInsensitive)` 查找 FDS BIOS 文件。Linux 文件系统区分大小写——用户放置 `disksys.rom`（小写）也能被找到。

### SRAM 存档路径：LoadSRAMFromFile

`NES.cs` 的 `LoadSRAM()` 必须使用 `Supporter.S.LoadSRAMFromFile(romName)`（通过 `NesUserContext` + `SaveStateService`），而不是旧式 `OpenFile("save", romName)`。后者是 CWD 相对路径，且没有用户上下文，导致电池存档写成功但读失败。

### CSP `'unsafe-eval'` — Blazor Server 必需

CSP `script-src` 必须包含 `'unsafe-eval'`。Blazor Server 的 JS 互操作内部使用 `eval()` 来调用浏览器全局函数——即使是 `InvokeVoidAsync("setCookie", ...)` 也会触发。缺失时所有 JS 互操作失败，电路崩溃。

### Cookie 通过命名 JS 函数设置

不得使用 `InvokeVoidAsync("eval", "document.cookie=...")` 设置 Cookie。改用 `emulatorInput.js` 中的 `window.setCookie(name, value, maxAge)` 和 `window.clearCookie(name)`。这避免了 CSP `'unsafe-eval'` 依赖（虽然 CSP 仍需该指令用于 Blazor 框架），且消除了 XSS 注入面。

### JSON 配置文件不支持注释

ASP.NET Core 的 `JsonConfigurationProvider` 使用 `JsonDocument.Parse`，**不支持 `//` 或 `/* */` 注释**。`appsettings.json` 和 `appsettings.Production.json` 必须是纯 JSON。

### PPU $2001 左列裁剪位含义（非取反）

`PPU.cs` 中 `PPU_BGCLIP_BIT`（bit 1）和 `PPU_SPCLIP_BIT`（bit 2）的裁剪条件检查必须是 `!= 0`，**不能**是 `== 0`。在 NES 硬件上 bit=1 表示**启用裁剪**（隐藏左 8 列），bit=0 表示不裁剪。如果条件写反（`== 0`），裁剪行为完全颠倒。

### SetCRAM_8K_Bank 的循环变量

`MMU.cs:210` 的 `SetCRAM_8K_Bank` 中**必须**使用 `bank * 8 + i`（循环变量），而非 `bank * 8 + 1`（字面量）。所有 8 个 1KB PPU 图案表 bank 指向同一 CRAM 位置将导致所有 CHR-RAM Mapper（Mapper 2/7/11 等）画面严重损坏。类似地，`SetVROM_8K_Bank` 中已正确使用 `+ i`，可作为参考对照。

### ISB 指令周期数与 DCP 一致

`CPU.cs` 中 ISB（=INC+SBC）与 DCP（=DEC+CMP）同属 RMW 指令类，各地址模式的 `ADD_CYCLE` 值必须一致。如果 ISB 全部用 `ADD_CYCLE(5)`（仅 ZP 正确），会导致 6/7 个地址模式差 1-3 个 CPU 周期。

### EEPROM 存档 Load 指针运算

`EEPROM.cs` 的 `X24C01.Load()` 和 `X24C02.Load()` 中从 `byte*` 读取 `int` 必须使用 `*((int*)&p[offset])` 或 `*(int*)(p + offset)`，**不能**使用 `*(int*)p[offset]`。后者先将 `p[offset]` 的字节值转为指针再解引用（野指针）。X24C02 还需要恢复 `now_state` 字段（存档时保存了但加载时被注释掉）。

### APU 帧计数器 PAL 支持

`APU_INTERNAL.cs` 的帧计数器步进值硬编码为 NTSC 的 `14915`（半周期）。PAL 模式应使用 `16626`（= `FrameIrqCycles_PAL / 2` = `33252 / 2`）。通过 `nes.GetVideoMode()` 动态选择。

### NTSC 奇帧预渲染线 dot 跳过

NTSC PPU 在奇数帧的预渲染扫描线（scanline 0 / 261）只有 340 dots（非 341）。应在 `NES.EmulateFrame()` 的 scanline 0 周期分配中，当奇帧 + NTSC 时减去 1 个 PPU dot（= 4 basic cycles）。用 `IsOddFrame`（基于 `_frameParity` 计数器，在 `NES.Reset()` 中清零）判断帧奇偶——不要用 `FrameCount`（不会在 Reset 时重置）。

### PPU 内部状态存档

`State/REGSTAT.cs` 的 `PPUSTAT` 结构体需保存 PPU 内部运行时状态（`loopy_y`/`loopy_shift`/`bExtLatch`/`bChrLatch`/`bExtNameTable`/`bExtMono`/`bVSMode`/`nVSColorMap`/`VSSecurityData`），否则 MMC2/4/5 游戏和 VS-Unisystem 游戏存档恢复后画面异常。这些字段在 PPU.cs 中为 `internal` 以允许 NES.cs 存档代码访问。
