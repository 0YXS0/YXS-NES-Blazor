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
> **许可证**: GPL v3（VirtuaNES C++ 移植项目）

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
│   ├── Models/               # Game/Room/Storage/User DTO
│   ├── Impl/                 # DebugerImpl, SupporterImpl, WebSoundDataBuffer
│   ├── Extensions/           # DI 注册 + Core 初始化
│   ├── Security/             # CookieSigner, UserPinHasher
│   ├── Logging/              # LogCleanupHostedService, ShortSourceContextEnricher
│   └── Utilities/            # AtomicFileWriter, FrameBufferEncoder, NESPalette 等
├── YXS-NES-Blazor.Web/       # Blazor Server UI (net10.0)
│   ├── Components/
│   │   ├── Pages/            # 10 页面 (Home, Emulator, RomLibrary, Lobby, Room...)
│   │   ├── Controls/         # 24 控件 (NESCanvas, VirtualGamepad, SaveStatePanel...)
│   │   └── Layout/           # MainLayout, NavMenu, ReconnectModal
│   ├── wwwroot/              # 静态资源 (CSS, JS, fonts, Bootstrap)
│   └── Program.cs            # 启动入口
├── Doc/                      # 13 份设计文档
└── NesFile/                  # 测试用 ROM
```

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

`.slnx` 格式（需 VS 2022 17.9+ / .NET 10.0 SDK / dotnet CLI 9.0+）。无测试项目。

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
| Emulator | `/emulator` `/emulator/{romId}` `?room={roomId}` | **统一**模拟器页面：单机（本地 NESHostService）+ 联机（RoomService 帧循环），三栏布局（左侧 ROM/房间 | 中间 Canvas | 右侧存档管理/玩家列表），底部 ControlBar |
| RomLibrary | `/library` | ROM 库管理（上传/收藏/历史） |
| Lobby | `/lobby` | 联机大厅（房间列表/创建/加入，点击跳转 `/emulator?room=xxx`） |
| Room | `/room/{roomId}` | **兼容重定向** → `/emulator?room={roomId}` |
| Settings | `/settings` | 输入/视频/音频/模拟器/控制器/用户设置 |
| About | `/about` | 关于页面 |

**核心控件 (Controls/):**

| 控件 | 功能 |
|------|------|
| `NESCanvas` | 渲染 NES 帧画面（Canvas 2D，JS 互操作） |
| `VirtualGamepad` | 虚拟手柄触控/点击输入 |
| `SaveStatePanel` / `SaveThumbnail` | 存档卡片网格列表（10 项 CRT 缩略图 + 底部固定操作栏：存档/读档/删除）|
| `ControlBar` | 模拟器控制栏（播放/暂停/复位/倍速等，联机非房主隐藏敏感按钮）|
| `LeftPanel` [新] | 左侧面板：单机=ROM列表，联机=房间信息+ROM列表 |
| `RightPanel` [新] | 右侧面板：单机=存档管理，联机=玩家列表+聊天（标签切换） |
| `RomList` [新] | ROM 列表组件（全部/收藏/最近标签 + 搜索过滤） |
| `RomUploader` | ROM 文件拖拽上传 |
| `InputConfigPanel` / `VideoConfigPanel` / `AudioConfigPanel` | 控制器按键映射（读写 `CfgWebKeyMap`，变更实时持久化）/ 视频/音频配置面板 |
| `UserSelector` / `UserSettingsPanel` / `NavUserButton` | 用户切换 / PIN 管理 / 导航栏用户按钮 |
| `PlayerList` / `ChatPanel` | 联机房间玩家列表与聊天 |
| `FpsOverlay` / `ErrorToast` | FPS 实时叠加层 / 错误 Toast 提示 |
| `RomInfoCard` | ROM 信息卡片展示 |

**布局 (Layout/):** `MainLayout`（含 `NavMenu` 导航栏、`nes_user` Cookie 自动登录）、`ReconnectModal`（SignalR 断线重连提示）

**ControlBar 权限控制**：`IsHost`（默认 true）控制播放/复位/变速按钮可见性；`ShowRomInfo`（默认 true）控制 ROM 信息条显隐。联机非房主仅保留缩放/比例/全屏/截图。

### 静态资源 (wwwroot/)

| 路径 | 用途 |
|------|------|
| `js/emulatorCanvas.js` | Canvas 像素渲染 JS 互操作 |
| `js/emulatorAudio.js` | Web Audio API 音频流 JS 互操作 |
| `js/emulatorInput.js` | 键盘/手柄输入 + 键位映射动态加载 JS 互操作（setKeyMap, currentKeyMap, Numpad 兼容, Tab 焦点禁用, Button blur） |
| `js/fullscreen.js` | 全屏 API |
| `css/app.css` | NES 复古主题（CRT 暗色背景、NES 红/金配色） |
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
| **Singleton** | DebugerImpl, SupporterImpl, ConfigurationService, RomStorageService, SaveStateService, NESInstanceManager, RoomService（7 项） | 静态 Core 依赖或全局共享 |
| **Scoped** | NESHostService, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService, UserService, CircuitConnectionState（7+1 项） | 每个浏览器标签页独立 NES 实例和配置 |

- **WebSoundDataBuffer**: 已从 DI 移除——由 NESRunner 内部创建，通过 `INESHostService.SoundBuffer` 暴露。
- **AudioService**: 通过工厂方法注册，从 `INESHostService.SoundBuffer` 获取音频缓冲引用。
- **ConfigurationService**: 仍为 Singleton（改为 Scoped 需 SupporterImpl 架构重构：Singleton 不能依赖 Scoped）。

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

### Emulator 统一页面（单机+联机共用）

`Emulator.razor` 同时支持单机（`/emulator`）和联机（`/emulator?room=xxx`）模式，由 `EmulatorMode` 枚举驱动。`Room.razor` 退化为重定向。

- **上下两层布局**：`emulator-shell` → `emulator-upper`（LeftPanel + Canvas + RightPanel）+ `emulator-lower`（ControlBar）
- **左侧面板**（LeftPanel）：单机=RomList（可切 ROM），联机=房间信息卡片+RomList（非房主只读）
- **右侧面板**（RightPanel）：单机=SaveStatePanel（卡片网格 10 槽位，CRT 缩略图 + 底部固定存档/读档/删除按钮），联机=PlayerList+ChatPanel（标签切换）
- **移动端面板**: ≤768px 时左右面板默认滑出屏幕（`transform: translateX(-100%/100%)`），通过 ControlBar 的 📋/💾 按钮切换显隐。`panel-open` CSS 类滑入，展开时显示半透明遮罩（`.panel-backdrop`），点击遮罩关闭
- **移动端检测**: UA 优先 + 触屏能力 + UA 客户端双重验证（`maxTouchPoints > 0` 或 UA 匹配移动端关键字），不依赖窗口宽度
- **模式检测**：`?room=` 参数 → Multiplayer；`NesHost.IsRomLoaded` → Single
- **输入路由**：单机→`NesHost.SetControllerState`，联机→`RoomService.ProcessPlayerInput`
- **帧来源**：单机→`NesHost.OnFrameReady`（本地 NESRunner），联机→`RoomService.OnFrameReady`→`NESInstanceManager.GetRunner().GetFramePixels()`
- **切页暂停/恢复**：`Dispose`→`NesHost.Pause()`；`OnInit`→恢复 `_romId`/`_isPaused`；`OnAfterRender`→暂停时推送最后一帧防黑屏
- **联机切页保留**：`DisposeAsync` 通过 URI 比对区分"页面内导航"（仅取消事件订阅，保留房间连接）与"Circuit 断开"（调用 `MarkDisconnected` 标记离线，保留重连宽限期）
- **联机连接 ID**：`CircuitConnectionState`（Scoped）提供跨组件实例稳定的 ID，同一 Circuit 内导航返回时 ID 不变
- **刷新恢复**：断线标记（`IsConnected=false`）→ `JoinRoomAsync` 断线恢复块恢复原槽位/角色 → 30s 宽限期后 `PerformCleanup` 清理幽灵条目
- `SaveThumbnail` 缩略图：Uint8Array 方式传递（C# 端 `Convert.FromBase64String`，JS `imgData.data.set()`），`SaveStatePanel` 卡片网格每项加 `@key`
### 联机架构（Phase 4，8/9 完成）

- **INESInstanceManager / NESInstanceManager** (Singleton) — `ConcurrentDictionary<string, NESRunner>` 管理房间级 NESRunner。`CreateAsync` 防御重复 roomId + 失败时 Dispose runner
- **GameRoom** — 内部类：`ConcurrentDictionary<string, PlayerSlot> Players`、`PlayerInputState[4]`、`ManualResetEventSlim PauseEvent`、`HostUserName`。无独立 NesLock/AudioCollector
- **IRoomService / RoomService** (Singleton) — 房间 CRUD + `RunFrameLoop`。关键机制：
  - `_connToRoom`：connectionId → roomId 映射
  - `_roomLocks`：每个房间一个 `SemaphoreSlim`，保护 Join/Leave/Kick 对 Players 的并发修改
  - **断线恢复**：`MarkDisconnected`（标记 IsConnected=false，保留重连宽限期）→ `JoinRoomAsync` 断线恢复块（先于去重执行）→ 恢复原槽位和角色
  - **房主回连**：Case 1（旧条目仍在 Players） + Case 2（旧条目已清但无人是房主→自动提升）
  - **后台清理**：`PerformCleanup` (5min) 清理 DisconnectedAt > 30s 的幽灵条目、孤立的 `_connToRoom` 映射、Closing 超时/空闲/房主断线超时的房间
  - `LeaveRoomAsync` 空房间立即 DestroyRoom、`HasPlayers` 基于 `IsConnected` 过滤
- **IMultiplayerClient** — 联机客户端回调（13 方法）
- **MultiplayerHub** (`/hubs/multiplayer`) — 15 Hub 方法 + OnDisconnectedAsync。注：Blazor 页面直接调 RoomService 不走 Hub，`Context.ConnectionId` 与 `CircuitConnectionState.ConnectionId` 是不同的 ID 体系
- **EmulatorHub** (`/hubs/emulator`) — 单机 Hub，注入 NESHostService + IUserService + ISaveStateService
- **FrameBufferEncoder** — 纯 C# JPEG 编码器（无外部依赖），联机帧广播用
- 联机存档：`data/rooms/{roomId}/state/{romId}/`，DestroyRoom 时 MigrateRoomSavesToUser

### 用户系统（已实现）

- **UserService** (Scoped) — `CurrentUserName`(默认"Default")、`InitializeFromCookie(cookieValue, deviceId)`(HMAC + 设备关联)、`SwitchTo/Create/ChangePin/Delete/GetAllUsers`、`OnUserChanged` 事件
- **CookieSigner** — HMACSHA256 签名/验证（固定密钥 `"YXS-NES-Blazor-CookieSigner-2026"`，Cookie 跨重启有效）
- **UserPinHasher** — `SHA256(password+":"+userName)`，5 次失败锁定 5 分钟
- **NesUserContext** — `AsyncLocal<string?>` 隐式传递 userName 给 Singleton 服务（NESRunner Tick/Dispose 设置，SupporterImpl 读取）
- **设备隔离**: UserInfo 含 `DeviceIds` 字段（`List<string>`），`nes_device` Cookie 持久化设备 GUID。`GetAllUsers()` 仅返回当前设备登录过的用户 + Default。`SwitchTo`/`Create` 成功时自动注册设备关联。Default 用户不记录设备信息，全局共享
- **创建/登录分离**: UserSelector 列表视图底部双按钮——"登录已有用户"（左）、"注册新用户"（右）。注册时名称已存在仅提示"用户已存在"，不透露密码保护状态。登录时需输入名称+密码
- **配置跟随**: `IConfigurationService.LoadUserConfig(userName)` — 读取 `data/users/{userName}/config.json`，**字段级原地复制**到 `_config`（不替换引用，Core 层自动感知）
- **ROM 收藏/历史**: `IRomStorageService` 新增 `GetFavorites/AddFavorite/RemoveFavorite/IsFavorite` + `GetPlayHistory/AddPlayHistory`（`data/users/{userName}/rom_favorites.json`、`rom_history.json`）
- **Cookie 自动登录**: `MainLayout.razor` 注入 `UserService` + `IHttpContextAccessor`，`OnInitialized` 中读取 `nes_user` + `nes_device` Cookie → `InitializeFromCookie(cookieValue, deviceId)`。设备 Cookie 首次渲染写入浏览器
- **用户切换配置热加载**: `Emulator.razor` / `NavUserButton` 订阅 `UserService.OnUserChanged` → `ConfigService.LoadUserConfig(userName)`
- **UserInfo** 模型 — `Models/User/UserInfo.cs`（含 `DeviceIds`）；**PlayHistoryEntry** — `Models/Storage/PlayHistoryEntry.cs`；**EmulatorMode** — `Web/Models/EmulatorMode.cs`（None/Single/Multiplayer）
- **UI 文案**: 用户界面统一使用"密码"替代"PIN码"，内部代码命名不变

### 存档系统（v2.0 已实现）

- **用户隔离**: `data/state/{userName}/{romId}/slot_n.vns`、`data/save/{userName}/{romName}.sav`
- **联机房间**: `data/rooms/{roomId}/state/{romId}/`，关闭时迁移到房主
- **旧格式迁移**: `data/state/{romId}_slot{n}.vns` → `data/state/Default/{romId}/`，启动时一次性执行（`.migrated_v2` 标记）
- **原子写入**: `Utilities/AtomicFileWriter.cs` 应用于所有存档操作（写 .tmp + File.Move）
- `ISaveStateService` 所有方法含 `userName` 参数。SaveStateService 为 Singleton——调用方传 userName，不注入 Scoped 依赖
- **SaveStatePanel**: 卡片网格 10 槽位（CRT 缩略图 + 底部固定操作栏），缩略图由 `GenerateThumbnail`（128×112 RGBA→base64）→`SaveThumbnail`（Uint8Array 方式渲染）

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
* `WebSoundDataBuffer` 使用有界 `Channel<byte>`（4096, DropOldest, SPSC），**每 NESRunner 独立创建**
* `InputPollingService` 使用 `ConcurrentDictionary` 按 ConnectionId 隔离
* **Singleton 不能注入 Scoped 依赖**。SaveStateService 通过调用方传 `userName`；SupporterImpl 通过 `NesUserContext.Current` (AsyncLocal) 获取 userName
* 联机 `PlayerInputState.ButtonFlags` 为 `volatile uint`（x64 原子读写）
* `RoomService._connToRoom` 为 `ConcurrentDictionary<string, string>`（O(1) 连接→房间查找）
* `GameRoom.Players` 为 `ConcurrentDictionary<string, PlayerSlot>` — Join/Leave/Kick 并发安全
* `RoomService._roomLocks`（`ConcurrentDictionary<string, SemaphoreSlim>`）— 每个房间一把锁，JoinRoomAsync/LeaveRoomAsync/KickPlayerAsync/PerformCleanup 在操作 Players 前获取

### 多实例隔离 ⚠️

多设备同时单机游戏时需注意 Core 层静态状态：
- **APU**: `APU.cs` 的 HPF 状态变量 `tmp` 已改为**实例字段**（修复前为 `static`，多实例共享导致音频互相污染产生沙沙声）
- **`_createLock`**: NESRunner 静态 `SemaphoreSlim(1,1)` 序列化 NES 构造，保护 `GameOption`/`CurrentRomId` 全局状态
- 音频/帧管线（WebSoundDataBuffer → AudioLoopService → EmulatorHub）全部 Scoped，每电路独立
- 客户端 AudioContext 每浏览器标签页独立，无跨标签通信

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
### 按键映射系统（Web 运行时）

`CfgWebKeyMap`（Core 层新增）替代了废弃的 `CfgShortCut`，存储 NES 按钮名 → 浏览器 `KeyboardEvent.code` 字符串映射。

- **配置层**: `CfgWebKeyMap.Player1` — `Dictionary<string,string>`，默认 WASD 方向 + K/J AB + Enter START + Shift SELECT
- **UI 层**: `InputConfigPanel.razor` — `@onchange` 绑定下拉框修改键位，立即通过 `Config.UpdateConfig()` 持久化到 `emulator.json` → `webKeyMap` 字段
- **JS 桥接**: `Emulator.razor` 初始化时调用 `PushKeyMapToJs()` → 序列化 Player1 → `window.setKeyMap(json)` → JS 反转为 `KeyboardEvent.code → NES按钮` 并存入 `currentKeyMap`
- **运行时**: `emulatorInput.js` keydown handler 查询 `currentKeyMap[key]`（代替已删除的硬编码 `defaultKeyMap`），未匹配时回退到 `defaultKeyMap`
- **Numpad 兼容**: `setKeyMap()` 自动补充 `NumpadEnter→START`、`Numpad8/2/4/6→方向键`
- **焦点保护**: keydown 时若 `activeElement` 为 BUTTON 则先 `blur()` 再处理输入，防止 Enter/Space 触发按钮点击
- **Tab 禁用**: `Tab` 加入 `preventDefault` 列表，阻止浏览器焦点流转
- **用户切换**: `ConfigurationService.CopyConfigFields` 包含 `webKeyMap` 字段复制

### UI 设计系统（NES 复古像素风）

所有弹窗和面板遵循 NES CRT 显示器隐喻：
- **CSS 变量**: `app.css` 的 `:root` 定义了 `--nes-darkest`、`--nes-dark`、`--nes-panel`、`--nes-red`、`--nes-gold`、`--nes-cream`、`--nes-font-display` 等令牌
- **弹窗外壳**: `.modal-custom` 3px 粗面板框 + 红色辉光 + CRT 内阴影。标题 `.modal-custom-header` 使用 `Press Start 2P` 像素字体 + 底部 2px 红色卡带条纹
- **表单屏幕**: `.user-form-screen` — 4px 像素粗框 + CRT 内发光 + 扫描线伪元素，包裹注册/登录表单区。大号名字输入框 `.user-form-input-name` 1.2rem 等宽字体
- **按钮**: `.nes-btn-user-primary` 3D 按压效果（`box-shadow` 底部阴影 → `:active` 时 `translateY` 下沉）。`.user-create-btn` 实心面板底色
- **重连弹窗**: `ReconnectModal` 使用像素字体标题 + 像素方块闪烁动画 + NES 红色按钮 + CRT 扫描线
- **设置页 CRT**: `.settings-crt` 使用 `overflow-y: auto`（非 `overflow: hidden`），确保长内容可滚动

### 移动端适配要点

- **NavMenu**: 汉堡菜单使用 Blazor 原生 `@onclick` 切换（非 Bootstrap JS `data-bs-toggle`），展开时显示遮罩层点击关闭
- **Settings 标签**: ≤768px 时水平排列，`flex: 1 1 0` 等宽均分，无横向滚动
- **设置内容区**: 移动端 `.settings-content` 设 `max-height: none; overflow-y: visible`，页面自然滚动
- **ROM 库网格**: 所有断点使用 `repeat(auto-fill, minmax(Xpx, 1fr))`（非固定列数），卡片宽度自适应屏幕
- **启动地址**: `launchSettings.json` 使用 `http://0.0.0.0:5279`，局域网内设备可通过本机 IP 访问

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

**Dispose 模式：** `Emulator.razor` 必须 `IAsyncDisposable` + `async ValueTask DisposeAsync()`，每个后台服务 StopAsync 独立 try-catch。NESRunner 为同步 `IDisposable`（SemaphoreSlim.Wait 3s 超时保护，finally 始终释放 `_nesLock` 防泄漏）。

**初始化顺序：** `CoreIntegrationExtensions.InitializeNesCore()`：① `Debuger.Setup` → ② `LoadConfig` → ③ `Supporter.Setup` → ④ 创建 data 子目录（roms/save/state/config/bios/users/logs）→ ⑤ 存档迁移 `MigrateFromFlatFormat()`

**PPU 像素格式：** `GetScreenPtr()` 返回 `uint*`（调色板索引 0-63），`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表转 RGBA。

**存档路径常量：** `SaveStateService` 内部 `GetStateRomDir(userName, romId)` → `data/state/{userName}/{romId}/`；`GetUserSaveDir(userName)` → `data/save/{userName}/`。

**帧预算补偿：** 单机 FrameTimerService（int 债务）和联机 RunFrameLoop（double 债务）均实现，上限 10 帧。

**Cookie 认证：** `Program.cs` 注册 `AddHttpContextAccessor()`。`MainLayout.razor` 在 `OnInitialized` 中读取 `nes_user` Cookie → `UserService.InitializeFromCookie()`。Cookie 值格式 `{userName}:{HMACSHA256}`。服务重启后密钥变化自动回退 Default。

## 项目阶段状态

| 维度 | 状态 |
|------|------|
| 单机/联机统一界面 | ✅ 已完成：`Emulator.razor` 支持双模式，`Room.razor` 退化为重定向 |
| Phase 5 剩余任务 | Rewind/retro、速度模式(50%/200%)、PAL/NTSC 切换、4P 适配器、FDS/NSF 支持、录像回放、观战模式、房主迁移（4/11 完成） |
| 测试项目 | `Doc/测试策略.md` 设计了 xUnit+Moq 框架，但未实现（无测试项目） |
| CI/CD | `.github/workflows/` 目录存在但为空 |
| 代码风格 | 无 `.editorconfig`（不强制编码风格规范） |
