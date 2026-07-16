# AGENTS.md

This file provides guidance to Codex (Codex.ai/code) when working with code in this repository.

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
│   │   ├── Pages/            # 9 个路由页 + Emulator 桌面/移动布局 + 共享基类
│   │   ├── Controls/         # 23 控件（含 MobileDrawer、ControlBarMobile）
│   │   └── Layout/           # MainLayout, NavMenu, ReconnectModal
│   ├── wwwroot/              # 静态资源（桌面/移动 CSS、输入/画面/音频 JS、字体、Bootstrap）
│   └── Program.cs            # 启动入口
├── YXS-NES-Blazor.Tests/    # xUnit 安全与联机并发测试 (net10.0)
├── Doc/                      # 10 份领域化设计文档
└── NesFile/                  # 测试用 ROM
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
dotnet build YXS-NES-Blazor.slnx                  # 构建整个解决方案
dotnet watch --project YXS-NES-Blazor.Web          # 开发热重载
dotnet run --project YXS-NES-Blazor.Web            # http://localhost:5279
```

项目需要 .NET 10.0 SDK；解决方案使用 `.slnx` 格式。`YXS-NES-Blazor.Tests` 当前含 11 项测试。

## 技术栈

| | VirtualNes.Core | Server | Web |
|-|-|-|-|
| 目标框架 | `netstandard2.0` | `net10.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新 | 最新 |
| 特殊标记 | `AllowUnsafeBlocks` | `AllowUnsafeBlocks` | `InteractiveServer` |
| 关键依赖 | `System.Memory` 4.6.0 | `Microsoft.AspNetCore.App`, `Microsoft.AspNetCore.SignalR.Protocols.MessagePack`, `Serilog` | 浏览器端 `@microsoft/signalr` + MessagePack 10.0.0 静态分发文件、`Serilog.AspNetCore`、文件/异步/Map Sink、Bootstrap |

`Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、`System.Threading.Channels`。

## Web UI 结构

**页面 (Pages/):**

| 页面 | 路由 | 功能 |
|------|------|------|
| Home | `/` | 首页/模拟器入口 |
| Emulator | `/emulator?rom={romId}` `/emulator?room={roomId}` | **统一**模拟器路由壳：业务逻辑在 `EmulatorPageBase`，根据设备分发桌面/移动布局；单机使用本地 NESHostService，联机只通过 `MultiplayerClientService`/Hub |
| RomLibrary | `/library` | ROM 库管理（上传/收藏/历史） |
| Lobby | `/lobby` | 联机大厅（房间列表/创建/加入，点击跳转 `/emulator?room=xxx`） |
| Room | `/room/{roomId}` | **兼容重定向** → `/emulator?room={roomId}` |
| Settings | `/settings` | 图像/声音/模拟器/控制器/用户设置 |
| About | `/about` | 关于页面 |
| Error / NotFound | `/Error` `/not-found` | 异常处理页 / 状态码重执行目标页 |

**核心控件 (Controls/):**

| 控件 | 功能 |
|------|------|
| `NESCanvas` | 渲染 NES 帧画面（Canvas 2D，JS 互操作） |
| `VirtualGamepad` | 虚拟手柄触控/点击输入 |
| `SaveStatePanel` / `SaveThumbnail` | 存档卡片网格列表（10 项 CRT 缩略图 + 底部固定操作栏：存档/读档/删除）|
| `ControlBar` | 模拟器控制栏（播放/暂停/复位/倍速等，联机非房主隐藏敏感按钮）|
| `ControlBarMobile` / `MobileDrawer` | 移动端精简控制栏 / 左右滑入抽屉容器 |
| `LeftPanel` | 左侧面板：单机=ROM列表，联机=房间信息+ROM列表 |
| `RightPanel` | 右侧面板：单机=存档管理，联机=玩家列表+聊天（标签切换） |
| `RomList` | ROM 列表组件（全部/收藏/最近标签 + 搜索过滤） |
| `RomUploader` | ROM 文件拖拽上传 |
| `InputConfigPanel` / `VideoConfigPanel` / `AudioConfigPanel` | 控制器按键映射（读写 `CfgWebKeyMap`，变更实时持久化）/ 视频/音频配置面板 |
| `UserSelector` / `UserSettingsPanel` / `NavUserButton` | 用户切换 / PIN 管理 / 导航栏用户按钮 |
| `PlayerList` / `ChatPanel` | 联机房间玩家列表与聊天 |
| `FpsOverlay` / `ErrorToast` | FPS 实时叠加层 / 错误 Toast 提示 |
| `RomInfoCard` | ROM 信息卡片展示 |

**页面拆分：** `Emulator.razor` 只保留路由和静态 JS 回调入口；`EmulatorPageBase.cs` 持有注入、状态、生命周期和业务逻辑；`EmulatorDesktopLayout.razor` / `EmulatorMobileLayout.razor` 分别渲染桌面三栏布局和移动端横/竖屏布局。

**布局 (Layout/):** `MainLayout`（含 `NavMenu`、Cookie 自动登录及 `PersistentComponentState` 的 SSR→Circuit 状态传递）、`ReconnectModal`（Blazor Circuit 断线重连提示）

**ControlBar 权限控制**：`IsHost`（默认 true）控制播放/复位/变速按钮可见性；`ShowRomInfo`（默认 true）控制 ROM 信息条显隐。联机非房主仅保留缩放/比例/全屏/截图。

移动端 `ControlBarMobile` 的权限略有不同：播放/暂停和全屏仅房主可见，ROM/右侧抽屉与截图按钮仍可用。

### 静态资源 (wwwroot/)

| 路径 | 用途 |
|------|------|
| `js/emulatorCanvas.js` | Canvas 像素渲染 JS 互操作 |
| `js/emulatorAudio.js` | Web Audio API 音频流 JS 互操作 |
| `js/nes-audio-processor.js` | AudioWorklet 8-bit PCM 环形缓冲播放；不支持时回退 ScriptProcessor |
| `js/emulatorInput.js` | 键盘/手柄输入 + 键位映射动态加载 JS 互操作（setKeyMap, currentKeyMap, Numpad 兼容, Tab 焦点禁用, Button blur） |
| `js/fullscreen.js` | 全屏 API |
| `js/mobileOrientation.js` | 移动设备检测、横竖屏检测及方向变化回调 |
| `js/signalr.min.js` / `js/signalr-protocol-msgpack.min.js` | 微软官方浏览器 SignalR 与 MessagePack 客户端 |
| `js/multiplayerClient.js` | 浏览器联机连接、重连令牌、Hub 命令及 JPEG/PCM 直接消费 |
| `css/app.css` | NES 复古主题（CRT 暗色背景、NES 红/金配色） |
| `css/app.mobile.css` | 移动端竖屏/横屏、虚拟手柄、抽屉与安全区适配 |
| `fonts/press-start-2p.woff2` | 自托管像素字体（无 Google Fonts CDN 依赖） |
| `lib/bootstrap/dist/` | Bootstrap 静态分发文件；`App.razor` 当前只加载 CSS，不加载 JS bundle |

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
| **Singleton** | DebugerImpl, SupporterImpl, ConfigurationService, RomStorageService, SaveStateService, NESInstanceManager, RoomService、票据/Cookie 安全服务 | 静态 Core 依赖或全局共享；RoomService 同时作为 HostedService |
| **Scoped** | NESHostService, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService, UserService, MultiplayerClientService | 每个浏览器标签页独立单机实例、用户状态和浏览器联机会话桥接 |

- **WebSoundDataBuffer**: 已从 DI 移除——由 NESRunner 内部创建，通过 `INESHostService.SoundBuffer` 暴露。
- **AudioService**: 通过工厂方法注册，从 `INESHostService.SoundBuffer` 获取音频缓冲引用。
- **ConfigurationService**: 仍为 Singleton（改为 Scoped 需 SupporterImpl 架构重构：Singleton 不能依赖 Scoped）。

**FrameTimerService / AudioLoopService / AutoSaveService** 由 `EmulatorPageBase` 管理生命周期（`OnAfterRenderAsync(firstRender)` 调用 `Start()`，`DisposeAsync()` 调用 `StopAsync()`）。三者均有 `_started` 防重复调用和 `_disposed` 守卫；只在单机模式启动，联机模式由 `RoomService.RunFrameLoop` 驱动。

## 架构要点

### NESRunner 统一引擎（已实现）

`Server/Services/NES/NESRunner.cs` — 不绑定 DI 生命周期，被单机 NESHostService 和联机 GameRoom 共用。封装：
- **生命周期**: `CreateAsync(romBytes, fourPlayer, romInfo, romId)`（`_createLock` 内原子设置 CurrentRomId + NES 构造）、`Dispose()`（SemaphoreSlim.Wait 3s 超时）、`CreateNsfAsync(romBytes)`、`SwitchDisk(side)`（反射调 Mapper）
- **帧循环**: `Tick(ControllerState)` — 锁内 pad.Sync → EmulateFrame → apu.Process → **ConvertFrameBuffer** → FrameCount++
- **状态**: `GetState()`/`LoadState()`/`Reset()`/`SoftReset()`（均在 `_nesLock` 下）
- **控制**: `SetRenderMethod`/`SetVideoMode`(反射)/`SetChannelMute`/`GetChannelMute`(反射)
- **输出**: `OnFrameReady` 事件（锁外深拷贝触发）、`SoundBuffer` 属性、`GetFramePixels()`
- **NesUserContext**: `_userName` 字段 + `SetUserName()` — Tick/Dispose/DisposeNesOnly 中设置 `NesUserContext.Current.Value`，finally 清理。确保 `_nes.Dispose()` 内的 SRAM 保存回调能获取正确 userName
- 内部使用 `SemaphoreSlim _nesLock(1,1)` + 静态 `_createLock(1,1)`

NESHostService 为 NESRunner 的 Scoped 薄包装——注入 `UserService`，构造/加载/用户切换时同步 `_runner.SetUserName()`，负责输入聚合、运行状态和速度状态。

> **CurrentRomId 边界：** `INESHostService.CurrentRomId` 当前实际返回 Singleton `SupporterImpl.CurrentRomId`，它不是每 Circuit 独立字段。静态 `_createLock` 只保证 NES 构造期间 `CurrentRomId` 与 `bFourPlayer` 不交叉；后续开发不要把该属性当作完全隔离的 Scoped 状态。UI 已持有页面级 `_romId`，新增后台逻辑应优先显式传递 ROM ID 或把 ROM ID 下沉到 `NESRunner`。

### Emulator 统一页面（单机+联机共用）

`Emulator.razor` 同时支持单机（`/emulator?rom=xxx`）和联机（`/emulator?room=xxx`）模式，由 `EmulatorMode` 枚举驱动。`Room.razor` 退化为兼容重定向。`EmulatorPageBase` 集中实现所有共享行为，路由组件根据 `_isMobile` 选择 `EmulatorDesktopLayout` 或 `EmulatorMobileLayout`。

- **桌面布局**：`emulator-shell desktop` → `emulator-upper`（LeftPanel + Canvas + RightPanel）+ `emulator-lower`（ControlBar）
- **移动竖屏**：状态栏 → Canvas（内含虚拟手柄）→ ControlBarMobile；左右内容通过 `MobileDrawer` 打开
- **移动横屏**：左侧 D-Pad + 中间 Canvas + 右侧 A/B，底部浮动 Select/Start 和精简控制栏
- **左侧面板**（LeftPanel）：单机=RomList（可切 ROM），联机=房间信息卡片+RomList（非房主只读）
- **右侧面板**（RightPanel）：单机=SaveStatePanel（卡片网格 10 槽位，CRT 缩略图 + 底部固定存档/读档/删除按钮），联机=PlayerList+ChatPanel（标签切换）
- **移动端抽屉**：`MobileDrawer` 以 `drawer-open` 切换左右滑入，展开时渲染 `.drawer-backdrop`；方向变化会关闭全部抽屉
- **移动端检测**：SSR 先用请求 UA 预估；交互阶段再以 `maxTouchPoints > 0` 或移动 UA 补充判定，不依赖窗口宽度。横竖屏由 `innerWidth/innerHeight` + `screen.orientation`/`resize` 监听决定
- **模式检测**：`?room=` 参数或 `MultiplayerClientService.CurrentRoom` → Multiplayer；已有 `NesHost.IsRomLoaded` → Single
- **输入路由**：单机→`NesHost.SetControllerState`，联机→`MultiplayerClientService.SendInputAsync`→Hub
- **帧来源**：单机→`NesHost.OnFrameReady`（RGBA），联机→Hub `ReceiveFrame`（JPEG+PCM MessagePack）→`renderNesJpeg`
- **音频来源**：单机由 AudioLoopService 消费 Runner 的 WebSoundDataBuffer；联机帧事件携带 PCM 块，由 `multiplayerClient.js` 直接调用 `pushAudioData`
- **输入推送**：键盘、Gamepad API、虚拟手柄共享 JS `currentFlags`；虚拟手柄使用 document 级事件委托，不为每次触摸执行 Blazor 往返，最终由 requestAnimationFrame 循环调用 `OnInputChange`
- **切页暂停/恢复**：`DisposeAsync`→`NesHost.Pause()`；`OnInitialized`→恢复 `_romId`/`_isPaused`；`OnAfterRenderAsync`→暂停时推送最后一帧防黑屏
- **联机切页保留**：页面销毁只取消 UI 事件订阅；Scoped 联机桥接和浏览器 SignalR 连接在当前 Circuit 内保留，Circuit 销毁后由 Hub 断线流程进入重连宽限期
- **联机会话**：权限绑定 UserId + ParticipantId；SignalR ConnectionId 只做当前传输绑定
- **刷新恢复**：256-bit 重连令牌保存在 `sessionStorage`，自动重连后换绑 ConnectionId；30 秒宽限期后清理/迁移房主
- **Circuit 重连输入恢复**：`Emulator` 通过静态 `AsyncLocal<WeakReference<Emulator>>` 暴露 `GetFreshInputRef()` / `Ping()`，供 JS 更新失效的 .NET 对象引用
- `SaveThumbnail` 缩略图：Uint8Array 方式传递（C# 端 `Convert.FromBase64String`，JS `imgData.data.set()`），`SaveStatePanel` 卡片网格每项加 `@key`

### 联机架构（方案 A 已实施，待 E2E/压测）

- **INESInstanceManager / NESInstanceManager** (Singleton) — `ConcurrentDictionary<string, NESRunner>` 管理房间级 NESRunner。`CreateAsync` 防御重复 roomId + 失败时 Dispose runner
- **GameRoom Actor** — 容量 512 的单消费者命令 Channel 串行化全部房间状态；公开快照与内部 RoomParticipant/密码/令牌分离
- **IRoomService / RoomService** (Singleton + HostedService) — 可信 Actor 命令入口、房间注册表、状态机、帧管线和有序关闭。关键机制：
  - `_connectionToRoom` / `_userToRoom`：传输连接和稳定用户到房间的映射；每个 UserId 只允许一个活动房间
  - **房间 Actor**：Join/Leave/Kick/Start/Change/Pause/Resume/Reset/Input/Cleanup 串行执行
  - **断线恢复**：UserId + ParticipantId + 256-bit 令牌 + IsConnected=false + 30s 宽限期联合校验，恢复后轮换令牌
  - **房主迁移**：主动离开立即迁移；异常断线等待宽限期，之后提升最早在线 Guest
  - **后台清理**：每 5 秒清理过期断线成员和空闲房间；应用停止时等待全部房间释放
- **IMultiplayerClient** — 房间快照、成员、帧、聊天、控制和错误回调
- **MultiplayerHub** (`/hubs/multiplayer`) — 唯一联机入口；Claims 身份、授权策略、方法限速、MessagePack；Web 不再直调 RoomService
- **MultiplayerClientService** — Web Scoped JS 互操作控制面；实际 HubConnection 位于浏览器，管理会话令牌、自动重连、实时大厅和页面事件
- **EmulatorHub** (`/hubs/emulator`) — 单机 Hub，注入 NESHostService + IUserService + ISaveStateService
- **FrameBufferEncoder** — 纯 C# JPEG 编码器（无外部依赖），联机帧广播用
- **媒体分组** — 玩家 Group 接收 60 FPS JPEG+PCM；观众 Group 接收 30 FPS JPEG 且无音频
- 联机存档：`data/rooms/{roomId}/state/{romId}/`，DestroyRoom 时 MigrateRoomSavesToUser
- **观战基础**：游戏进行中加入会创建 `PlayerRole.Spectator`（SlotIndex=4），输入被忽略；完整观战体验仍未完成/验收
- **聊天**：`EmulatorPageBase.SendChat()` 经 Hub 进入 RoomService，并向房间 Group 广播 `ChatMessageReceived`

### 用户系统（已实现）

- **UserService** (Scoped) — `CurrentUserName`(默认"Default")、`CurrentUserId`、`InitializeFromCookie(cookieValue, deviceId)`（Data Protection + 设备关联）、`SwitchTo/Create/ChangePin/Delete/GetAllUsers`、`OnUserChanged` 事件
- **CookieSigner** — ASP.NET Core Data Protection 保护；密钥持久化在 `data/keys/`，源码不含固定 HMAC 密钥
- **UserPinHasher** — `SHA256(password+":"+userName)`，5 次失败锁定 5 分钟
- **NesUserContext** — `AsyncLocal<string?>` 隐式传递 userName 给 Singleton 服务（NESRunner Tick/Dispose 设置，SupporterImpl 读取）
- **设备隔离**: UserInfo 含 `DeviceIds` 字段（`List<string>`），`nes_device` Cookie 持久化设备 GUID。`GetAllUsers()` 仅返回当前设备登录过的用户 + Default。`SwitchTo`/`Create` 成功时自动注册设备关联。Default 用户不记录设备信息，全局共享
- **创建/登录分离**: UserSelector 列表视图底部双按钮——"登录已有用户"（左）、"注册新用户"（右）。注册时名称已存在仅提示"用户已存在"，不透露密码保护状态。登录时需输入名称+密码
- **配置加载**: `IConfigurationService.LoadUserConfig(userName)` — 读取 `data/users/{userName}/config.json`，**字段级原地复制**到 `_config`（不替换引用，Core 层自动感知）
- **ROM 收藏/历史**: `IRomStorageService` 新增 `GetFavorites/AddFavorite/RemoveFavorite/IsFavorite` + `GetPlayHistory/AddPlayHistory`（`data/users/{userName}/rom_favorites.json`、`rom_history.json`）
- **Cookie 自动登录**: `MainLayout.razor` 注入 `UserService` + `IHttpContextAccessor`，SSR 阶段读取 `nes_user` + `nes_device`，用 `PersistentComponentState` 传到 Circuit，再调用 `InitializeFromCookie(cookieValue, deviceId)`。设备 Cookie 首次交互渲染写入浏览器；无效用户 Cookie 会被清除
- **用户切换配置热加载**: `Emulator.razor` / `NavUserButton` 订阅 `UserService.OnUserChanged` → `ConfigService.LoadUserConfig(userName)`
- **UserInfo** 模型 — `Models/User/UserInfo.cs`（含 `DeviceIds`）；**PlayHistoryEntry** — `Models/Storage/PlayHistoryEntry.cs`；**EmulatorMode** — `Web/Models/EmulatorMode.cs`（None/Single/Multiplayer）
- **UI 文案**: 用户界面统一使用"密码"替代"PIN码"，内部代码命名不变

> **配置隔离边界：** `ConfigurationService` 是 Singleton，运行时 `_config` 在所有 Circuit 间共享。`LoadUserConfig` 能加载/首次创建用户文件，但当前 `UpdateConfig()` / `SaveConfig()` 写的是 `data/config/emulator.json`，不会把后续修改回写用户的 `config.json`。因此“配置跟随用户”尚未形成完整的双向持久化，新增设置功能时必须先明确全局配置与用户配置的写入目标。

### 存档系统（v2.0 已实现）

- **用户隔离**: `data/state/{userName}/{romId}/slot_n.vns`、`data/save/{userName}/{romName}.sav`
- **联机房间**: `data/rooms/{roomId}/state/{romId}/`，关闭时迁移到房主
- **旧格式迁移**: `data/state/{romId}_slot{n}.vns` → `data/state/Default/{romId}/`，启动时一次性执行（`.migrated_v2` 标记）
- **原子写入**: `Utilities/AtomicFileWriter.cs` 应用于所有存档操作（写 .tmp + File.Move）
- `ISaveStateService` 所有方法含 `userName` 参数。SaveStateService 为 Singleton——调用方传 userName，不注入 Scoped 依赖
- **SaveStatePanel**: 卡片网格 10 槽位（CRT 缩略图 + 底部固定操作栏），缩略图由 `GenerateThumbnail`（128×112 RGBA→base64）→`SaveThumbnail`（Uint8Array 方式渲染）
- **FDS 差异存档**：`SaveDISK(userName, romName, data)` 写入 `data/save/{userName}/{romName}.dsk`
- **房间迁移目标**：`MigrateRoomSavesToUser` 将房间 `state.vns` 覆盖复制到房主 `slot_9.vns`，随后删除整个房间存档目录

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
* `SupporterImpl.CurrentRomId` 是 Singleton 可变状态；NESRunner 静态 `_createLock` + finally 释放只保护 NES 构造阶段。`INESHostService.CurrentRomId` 当前仍转发这个字段
* 页面手动存/读档使用页面级 `_romId`；EmulatorHub/AutoSaveService 仍从 `_nesHost.CurrentRomId` + `_userService.CurrentUserName` 获取上下文，扩展多实例逻辑时需特别审查
* `WebSoundDataBuffer` 使用有界 `Channel<byte>`（4096, DropOldest, SPSC），**每 NESRunner 独立创建**
* `InputPollingService` 使用 `ConcurrentDictionary` 按 ConnectionId 隔离
* **Singleton 不能注入 Scoped 依赖**。SaveStateService 通过调用方传 `userName`；SupporterImpl 通过 `NesUserContext.Current` (AsyncLocal) 获取 userName
* 联机 `PlayerInputState` 通过 `Volatile`/`Interlocked` 访问，断线/离开/踢出即时清零
* RoomService 维护连接/用户→房间映射；房间内部所有写命令进入 GameRoom Actor 单消费者队列
* 模拟、JPEG 编码/SignalR 发送通过容量 1 Channel 解耦，队列满时覆盖旧帧

### 多实例隔离 ⚠️

多设备同时单机游戏时需注意 Core 层静态状态：
- **APU**: `APU.cs` 的 HPF 状态变量 `tmp` 已改为**实例字段**（修复前为 `static`，多实例共享导致音频互相污染产生沙沙声）
- **`_createLock`**: NESRunner 静态 `SemaphoreSlim(1,1)` 序列化 NES 构造，保护 `CurrentRomId` 桥接状态；四人模式已下沉到 PAD 实例
- 单机音频/帧管线（WebSoundDataBuffer → AudioLoopService → EmulatorPageBase）按 Circuit 独立；联机使用房间 Runner + 有界帧 Channel + Hub 广播
- 客户端 AudioContext 每浏览器标签页独立；优先使用 AudioWorklet 的 8192 字节环形缓冲，不支持时回退 ScriptProcessor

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
- **JS 桥接**: `EmulatorPageBase` 首次渲染时调用 `PushKeyMapToJs()` → 序列化 Player1 → `window.setKeyMap(json)` → JS 反转为 `KeyboardEvent.code → NES按钮` 并存入 `currentKeyMap`
- **运行时**: `emulatorInput.js` 的 keydown 查询 `currentKeyMap[key]`；只有映射 JSON 解析失败时整体回退 `defaultKeyMap`
- **Numpad 兼容**: `setKeyMap()` 自动补充 `NumpadEnter→START`、`Numpad8/2/4/6→方向键`
- **焦点保护**: keydown 时若 `activeElement` 为 BUTTON 则先 `blur()` 再处理输入，防止 Enter/Space 触发按钮点击
- **Tab 禁用**: `Tab` 加入 `preventDefault` 列表，阻止浏览器焦点流转
- **用户切换**: `ConfigurationService.CopyConfigFields` 包含 `webKeyMap` 字段复制

> **输入边界：** keydown/keyup 均查询 `currentKeyMap`；联机变化时立即发送，并以 20Hz 完整状态心跳避免丢失释放事件。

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
- **Emulator 布局**: 不再依靠单一三栏 DOM + CSS 位移适配手机；桌面、移动竖屏、移动横屏已有独立 Razor 布局
- **虚拟手柄**: 竖屏为完整 D-Pad/AB/Select/Start；横屏拆成左右两部分，使用 `data-nes-button` + JS 事件委托，并在用户手势内同步尝试恢复 AudioContext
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
⑨ UseRateLimiter/Authentication/Authorization + HTTPS/HSTS
⑩ MapHub("/hubs/emulator") + 带授权/限速的 MapHub("/hubs/multiplayer")
⑪ MapRazorComponents<App>().AddInteractiveServerRenderMode()
```

**Dispose 模式：** `EmulatorPageBase` 实现 `IAsyncDisposable`；单机依次停止 FrameTimer/AudioLoop/AutoSave，联机只取消 Hub 客户端事件。`MultiplayerClientService` 随 Circuit 释放后触发 Hub 断线，RoomService 统一进入重连宽限期。NESRunner 为同步 `IDisposable`（SemaphoreSlim.Wait 3s 超时保护）。

**初始化顺序：** `CoreIntegrationExtensions.InitializeNesCore()`：① `Debuger.Setup` → ② `LoadConfig` → ③ `Supporter.Setup` → ④ 创建 data 子目录（roms/save/state/config/bios/users）→ ⑤ 存档迁移 `MigrateFromFlatFormat()`。日志目录由 Serilog 文件 Sink 按需创建。

**PPU 像素格式：** `GetScreenPtr()` 返回 `uint*`（调色板索引 0-63），`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表转 RGBA。

**存档路径常量：** `SaveStateService` 内部 `GetStateRomDir(userName, romId)` → `data/state/{userName}/{romId}/`；`GetUserSaveDir(userName)` → `data/save/{userName}/`。

**帧预算补偿：** 单机 FrameTimerService（int 债务）和联机 RunFrameLoop（double 债务）均实现，上限 10 帧。

**Cookie 认证：** `Program.cs` 注册 `AddHttpContextAccessor()`。`MainLayout.razor` 在 SSR 阶段读取 Cookie，并通过 `PersistentComponentState` 传给交互 Circuit 后执行 `UserService.InitializeFromCookie()`。Cookie 值格式为 `{userName}:{DataProtection 载荷}`；密钥持久化在 `data/keys/`，可跨重启验证且不再硬编码。

## 项目阶段状态

| 维度 | 状态 |
|------|------|
| 单机/联机统一界面 | ✅ 已完成：`EmulatorPageBase` 统一业务逻辑，桌面/移动布局分离，`Room.razor` 退化为重定向 |
| Phase 4 | 8/9：服务、Hub、输入、广播、存档和断线恢复均已实现，剩余两浏览器端到端联调（4.8） |
| Phase 5 | 4/11：倍速、核心 PAL/NTSC API、4P 输入和房主迁移已有实现；剩余跳帧、FDS UI/流程、NSF UI/流程、倒带、完整观战、延迟补偿、录像回放 |
| 设置页接线 | 输入映射和主音量会调用 `UpdateConfig`；VideoConfigPanel 与 EmulatorConfigPanel 的多数控件目前只更新组件局部状态，尚未写配置/驱动运行中的 NES |
| 测试项目 | ✅ `YXS-NES-Blazor.Tests`：11 项路径、票据、DTO、Actor/令牌测试通过；Hub E2E/弱网/负载待补 |
| CI/CD | `.github/workflows/` 目录存在但为空 |
| 代码风格 | 无 `.editorconfig`（不强制编码风格规范） |
