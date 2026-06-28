# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES（红白机/FC）模拟器，C# 实现。采用**三层架构**：

```
VirtualNes.Core  ←  YXS-NES-Blazor.Server  ←  YXS-NES-Blazor.Web
   (模拟器核心)         (业务逻辑层)              (Blazor UI 层)
```

- **VirtualNes.Core** — 模拟器核心库，从 VirtuaNES (C++) 移植而来，不依赖任何上层项目
- **YXS-NES-Blazor.Server** — 业务逻辑中间层，封装 NES 实例管理、SignalR 通信、ROM 存储等服务
- **YXS-NES-Blazor.Web** — Blazor Server 前端，纯 UI 层，通过 DI 注入调用 Server 层服务

依赖方向严格单向：Web → Server → Core。Web 项目只引用 Server，不直接引用 Core（通过传递引用间接使用 Core 类型）。

详细架构设计见 `Doc/架构设计.md`，Server 层类/方法级设计见 `Doc/Server层设计指南.md`，功能列表见 `Doc/NES功能列表.md`。

## 当前开发状态（重要）

项目当前处于**阶段一前期**：Server 层接口和 Models 已定义，Web 层 UI 已全部设计完成，但 Server 层**尚无真实实现**。

### 各层实际状态

| 层 | 状态 | 说明 |
|---|---|---|
| **VirtualNes.Core** | ✅ 完整 | 142+ 个 `.cs` 文件，CPU/PPU/APU/Mapper 全部就绪 |
| **Server — Interfaces** | ✅ 已定义 | 7 个服务接口 + 所有 Models/DTO |
| **Server — Impl/** | ❌ 空目录 | SupporterImpl、DebugerImpl、WebSoundDataBuffer 均未实现 |
| **Server — Services/** | ❌ 仅接口 | 无任何 `*Service.cs` 实现文件 |
| **Server — Hubs/** | ❌ 空目录 | EmulatorHub、MultiplayerHub 均未实现 |
| **Server — Background/** | ❌ 空目录 | FrameTimerService、AudioLoopService 等均未实现 |
| **Server — Extensions/** | ⚠️ 仅骨架 | `AddNesEmulatorServices()` 内全部为 TODO 注释 |
| **Web — Pages** | ✅ 已设计 | 13 个页面（Home/Emulator/Lobby/Room/Library/Settings/About 等） |
| **Web — Controls** | ✅ 已设计 | 16 个控件（NESCanvas/VirtualGamepad/各设置面板等） |
| **Web — JS** | ✅ 已实现 | 4 个 JS 文件（Canvas 渲染/音频/输入/全屏） |

### Stub 服务模式

由于 Server 层尚未实现，Web 项目通过 `StubServices.cs` 提供临时存根实现，使 UI 可以正常渲染和交互（但模拟器核心功能不可用）。关键文件：

- **`YXS-NES-Blazor.Web/StubServices.cs`** — 包含 8 个 Stub 类（`StubNESHostService`、`StubRomStorageService` 等），所有方法体为空或返回默认值
- **`YXS-NES-Blazor.Web/Program.cs`** 第 11 行调用 `AddStubNesServices()` 注册这些存根

**过渡到真实实现的步骤：**
1. 实现 `Impl/` 下的三个桥接类（DebugerImpl → SupporterImpl → WebSoundDataBuffer）
2. 逐个实现 `Services/` 下的服务类（ConfigurationService → RomStorageService → NESHostService → ...）
3. 取消 `ServiceCollectionExtensions.AddNesEmulatorServices()` 中的 TODO 注释
4. 删除 `Program.cs` 中的 `AddStubNesServices()` 调用
5. 删除 `StubServices.cs` 文件

## 构建与运行

```bash
# 构建整个解决方案
dotnet build

# 运行 Web 应用 (默认 http://localhost:5279)
dotnet run --project YXS-NES-Blazor.Web

# 仅构建核心库
dotnet build VirtualNes.Core/VirtualNes.Core.csproj

# 仅构建 Server 层
dotnet build YXS-NES-Blazor.Server/YXS-NES-Blazor.Server.csproj
```

项目使用 `.slnx` 解决方案格式，包含三个项目：

```xml
<Solution>
  <Project Path="VirtualNes.Core/VirtualNes.Core.csproj" />
  <Project Path="YXS-NES-Blazor.Server/YXS-NES-Blazor.Server.csproj" />
  <Project Path="YXS-NES-Blazor.Web/YXS-NES-Blazor.Web.csproj" />
</Solution>
```

无测试项目。

## 技术栈

| | VirtualNes.Core | YXS-NES-Blazor.Server | YXS-NES-Blazor.Web |
|---|---|---|---|
| 目标框架 | `netstandard2.0` | `net10.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新（隐式 using） | 最新（隐式 using） |
| 特殊标记 | `AllowUnsafeBlocks` | — | `InteractiveServer` 渲染模式 |
| 外部依赖 | `System.Memory` 4.6.0 | `Microsoft.AspNetCore.App`（框架引用） | Bootstrap（静态文件） |

Server 层引用 Core 项目，引用 `Microsoft.AspNetCore.App` 框架（含 SignalR、DI、Logging、IHostedService 等）。Web 层引用 Server 项目。

**NuGet 依赖最小化原则：** `Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、IHostedService 等所有需要的类型。仅在需要 JPEG 编码时考虑 SkiaSharp。

## 架构

### 模拟器核心架构（VirtualNes.Core）

`NES` 类是模拟器总入口，构造函数接收 ROM 文件路径，组装各子系统：

```
NES (总控)
├── CPU     — 6502 指令集模拟（R6502 寄存器上下文）
├── PPU     — 图像处理单元，输出 272×240 帧缓冲
├── APU     — 音频处理单元
│   ├── APU_INTERNAL  — 内部5声道（矩形波×2、三角波、噪声、DPCM）
│   └── ApuEX/        — 扩展音频芯片（VRC6/7、MMC5、FDS、N106、FME7）
├── PAD     — 输入控制
│   └── PadEX/        — 扩展外设（光枪、键盘、手柄变体等）
├── ROM     — ROM 文件加载（支持 .nes、.fds、.nsf 格式）
├── Mapper  — 存储体映射器（Bank Switching，183+ 种 Mapper）
├── MMU     — 全局内存管理（静态类，所有 RAM/VRAM/寄存器缓冲区）
└── NesConfig — 制式配置（NTSC 60Hz / PAL 50Hz 时序参数）
```

**关键数据流：**
- `NES.EmulateFrame()` 按扫描线模拟一帧，交替推进 CPU 和 PPU
- CPU 通过 `NES.Read()`/`NES.Write()` 访问内存，内部路由到 MMU/Mapper/PPU/APU
- PPU 输出写入帧缓冲 `ppu.GetScreenPtr()` → 272×240 像素（调色板索引，需查表转为 RGBA）
- APU 音频数据写入 `ISoundDataBuffer` 接口回调
- 输入通过 `PAD.Sync(ControllerState)` 每帧注入
- 存档通过 `NES.GetState()`/`LoadState()` 实现完整状态序列化

**Core 暴露的关键接口（Server 层需实现）：**

| 接口 | 文件 | 方法数 | 用途 |
|------|------|--------|------|
| `ISupporterImpl` | `Supporter/Supporter.cs` | 12 | 文件 I/O、配置访问、输入获取 |
| `IDebugerImpl` | `Debuger.cs` | 2 | `Log(string)`, `LogError(string)` |
| `ISoundDataBuffer` | `CoreLibs/ISoundDataBuffer.cs` | 1 | `WriteByte(byte)` — 音频采样输出 |

**渲染模式**（`EnumRenderMethod`）：`PRE_RENDER`、`POST_RENDER`、`POST_ALL_RENDER`、`TILE_RENDER`，影响 CPU/PPU 同步时序。

### Server 层架构（YXS-NES-Blazor.Server）

Server 层是业务逻辑中间层，当前处于**骨架阶段**——接口和 Models 已定义，服务实现待完成。

```
YXS-NES-Blazor.Server/
├── Impl/                    — 核心接口实现（SupporterImpl, DebugerImpl, WebSoundDataBuffer）【当前为空】
├── Services/
│   ├── NES/                 — INESHostService：封装 NES 实例，管理生命周期
│   ├── Room/                — IRoomService：房间 CRUD + 联机管理
│   ├── RomStorage/          — IRomStorageService：ROM 上传/存储/列表/解析
│   ├── Configuration/       — IConfigurationService：EmulatorConfig 持久化
│   ├── SaveState/           — ISaveStateService：存档槽位管理
│   ├── Audio/               — IAudioService：音频缓冲管理
│   ├── Cheat/               — ICheatService：金手指管理
│   └── Background/          — FrameTimerService, AudioLoopService（IHostedService）【当前为空】
├── Hubs/                    — SignalR Hub（EmulatorHub 单机, MultiplayerHub 联机）【当前为空】
├── Models/                  — DTO（Room, Game, Storage, Config）✅ 已定义
├── Extensions/              — DI 注册扩展（AddNesEmulatorServices, AddNesSignalR）
└── Utilities/               — 工具类（FrameBufferEncoder, NESPalette, KeyMappingConverter 等）
```

**实施顺序（来自 `Doc/架构设计.md` 第八章）：**
1. 先实现 `Impl/` → DebugerImpl（打通日志）
2. ConfigurationService → RomStorageService
3. SupporterImpl（依赖 Config 和 ROM 存储）
4. WebSoundDataBuffer + AudioService
5. NESHostService（依赖 Supporter、SoundBuffer）
6. FrameTimerService + AudioLoopService
7. SaveStateService、Extensions、Hubs
8. 最后联机功能（RoomService + MultiplayerHub）

### Web 前端架构（YXS-NES-Blazor.Web）

Blazor Web App（.NET 10），Interactive Server 渲染模式。所有组件使用**内联 `@code` 块**（无 `.razor.cs` 代码隐藏文件）。

**路由表：**

| 路由 | 页面 | 说明 |
|------|------|------|
| `/` | `Home.razor` | 首页：ROM 加载入口 + 加入房间入口 |
| `/emulator` | `Emulator.razor` | 单机模拟器主页面 |
| `/lobby` | `Lobby.razor` | 联机房间大厅 |
| `/room/{roomId}` | `Room.razor` | 联机房间内页面 |
| `/library` | `RomLibrary.razor` | ROM 游戏库 |
| `/settings` | `Settings.razor` | 系统设置 |
| `/about` | `About.razor` | 关于页面 |
| `/not-found` | `NotFound.razor` | 404 页面 |

**Controls 组件：**
- `NESCanvas.razor` — Canvas 画面渲染（通过 JS interop 调用 `emulatorCanvas.js`）
- `VirtualGamepad.razor` — 触屏虚拟手柄（使用 `@onpointerdown/up` 处理触屏）
- `ControlBar.razor` — 底部控制栏（播放控制/速度/缩放/全屏/截图等按钮）
- `FpsOverlay.razor` — FPS 叠加显示
- `VideoConfigPanel.razor` / `AudioConfigPanel.razor` / `InputConfigPanel.razor` / `EmulatorConfigPanel.razor` — 设置面板
- `SaveStatePanel.razor` / `CheatCodePanel.razor` — 存档/金手指面板
- `RomUploader.razor` / `RomInfoCard.razor` — ROM 上传/信息展示
- `ShortcutConfigPanel.razor` / `ShortcutReferenceModal.razor` — 快捷键配置
- `ChatPanel.razor` / `PlayerList.razor` — 联机聊天/玩家列表
- `ErrorToast.razor` — 错误通知

**JavaScript 互操作（`wwwroot/js/`）：**

| 文件 | 职责 |
|------|------|
| `emulatorCanvas.js` | 将 RGBA 像素数据渲染到 `<canvas>`（`renderNesFrame`） |
| `emulatorAudio.js` | Web Audio API，ScriptProcessorNode 播放 PCM 采样（`initAudio`, `pushAudioData`） |
| `emulatorInput.js` | 键盘/手柄事件捕获，维护 `currentFlags` 位掩码（`initNesInput`, `startGamepadPolling`） |
| `fullscreen.js` | 全屏 API 封装 |

SignalR 连接由 Blazor Server 内置的交互式连接机制处理，无需自定义 `signalrClient.js`。

## 重要约定

### 核心库中的服务定位器

核心库使用 `Supporter.S` 静态单例访问外部服务（文件 I/O、配置）。必须在应用启动时初始化：

```csharp
// Program.cs 中（通过 CoreIntegrationExtensions.InitializeNesCore）
Supporter.Setup(supporterImpl);  // supporterImpl 实现 ISupporter
Debuger.Setup(debugerImpl);      // debugerImpl 实现 IDebugerImpl
```

**初始化顺序很重要：** 先 Setup Debuger（日志可用），再加载配置，最后 Setup Supporter（依赖配置已加载）。

### 调试输出

核心库通过 `Debuger.Setup(IDebugerImpl)` 接入日志。Server 层的 `DebugerImpl` 将日志桥接到 `ILogger<DebugerImpl>`。NES 核心在构造和运行时频繁输出日志（约 10-20 条/次加载），使用结构化日志模板避免字符串插值开销。

### 音频输出

核心库通过 `ISoundDataBuffer` 接口输出音频采样。Server 层的 `WebSoundDataBuffer` 使用 `System.Threading.Channels.Channel<byte>` 作为高吞吐无锁缓冲区（`SingleWriter=true, SingleReader=true`）。APU 调用 `WriteByte` 非常频繁（48000Hz × 8bit = 每秒 48000 次）。

### 内存管理

- `MMU` 是静态类，所有内存缓冲区以 `byte[]` 静态字段存在
- `ArrayRef<byte>` 用于零拷贝的 Span 式切片引用
- 核心库启用了 `unsafe` 代码（PPU 中使用指针操作帧缓冲）

### 线程安全

NES 核心完全非线程安全，Server 层保证：
- `EmulateFrame()` 调用严格串行化（单一 `FrameTimerService` 定时器线程）
- NES 实例操作通过 `lock(_nesLock)` 保护
- `WebSoundDataBuffer` 使用 SPSC Channel 无锁读写
- 房间/输入等并发数据结构使用 `ConcurrentDictionary`

**死锁预防关键规则：**
- Timer 回调中不要 `await` Hub 方法（使用 fire-and-forget）
- Hub 方法中调用 NES 操作时，用 `Task.Run` 避免阻塞 SignalR 消息循环
- 帧循环永远不在锁内等待外部输入

### PPU 像素格式

`ppu.GetScreenPtr()` 返回的是 6 位调色板索引（0-63），不是 RGBA。Server 层需通过 64 色调色板表转换为 RGBA 再传给前端。转换流程和调色板数据参考 `Doc/Server层设计指南.md` 第 3.1.5 节。

### 服务生命周期

所有服务注册为 **Singleton**——Blazor Server 每个 Circuit 共享同一服务端，NES 实例全局唯一（单机模式）或按房间持有（联机模式）。

### 配置热生效

音量、跳帧、静音等配置变更应即时反映到运行中的 NES 实例。`SupporterImpl.Config` 返回 `IConfigurationService.GetConfig()` 的同一引用，Core 层修改配置字段后立即生效。音量等实时变更项需额外调用 `apu.SoundSetup()`。
