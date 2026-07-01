# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES（红白机/FC）模拟器，C# 实现。采用**三层架构**：

```
VirtualNes.Core  ←  YXS-NES-Blazor.Server  ←  YXS-NES-Blazor.Web
   (模拟器核心)         (业务逻辑层)              (Blazor UI 层)
```

* **VirtualNes.Core** — 模拟器核心库，从 VirtuaNES (C++) 移植而来，不依赖任何上层项目
* **YXS-NES-Blazor.Server** — 业务逻辑中间层，封装 NES 实例管理、SignalR 通信、ROM 存储等服务
* **YXS-NES-Blazor.Web** — Blazor Server 前端，纯 UI 层，通过 DI 注入调用 Server 层服务

依赖方向严格单向：Web → Server → Core。Web 项目只引用 Server，不直接引用 Core（通过传递引用间接使用 Core 类型）。

> **命名空间注意事项：** 目录名使用连字符（`YXS-NES-Blazor.Server`），但 C# 命名空间使用下划线（`YXS_NES_Blazor.Server`）。

详细设计文档：

* `Doc/架构设计.md` — 三层架构设计与接口定义
* `Doc/Server层设计指南.md` — Server 层类/方法级设计契约
* `Doc/NES功能列表.md` — 106 项功能，分 5 个阶段
* `Doc/Web页面布局.md` — 所有页面的 ASCII 布局图、组件树、交互定义、设计风格（复古像素怀旧风）
* `Doc/Server实现流程任务列表.md` — 46 项任务，分 6 个阶段（阶段零~五），含完成状态

## 构建与运行

```bash
# 构建整个解决方案
dotnet build

# 开发模式运行（热重载）
dotnet watch --project YXS-NES-Blazor.Web

# 运行 Web 应用 (默认 http://localhost:5279)
dotnet run --project YXS-NES-Blazor.Web

# 仅构建指定项目
dotnet build VirtualNes.Core/VirtualNes.Core.csproj
dotnet build YXS-NES-Blazor.Server/YXS-NES-Blazor.Server.csproj
```

项目使用 `.slnx` 解决方案格式（.NET 新格式，需 VS 2022 17.9+ 或 `dotnet` CLI 9.0+）：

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
|-|-|-|-|
| 目标框架 | `netstandard2.0` | `net10.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新（隐式 using） | 最新（隐式 using） |
| 特殊标记 | `AllowUnsafeBlocks` | `AllowUnsafeBlocks` | `InteractiveServer` 渲染模式 |
| 外部依赖 | `System.Memory` 4.6.0 | `Microsoft.AspNetCore.App`（框架引用） | Bootstrap（静态文件） |

Server 层引用 Core 项目，通过 `Microsoft.AspNetCore.App` 框架引用使用 SignalR、DI、Logging、IHostedService 等。**NuGet 依赖最小化原则**（框架引用已包含所需全部类型，仅在需要 JPEG 编码时考虑 SkiaSharp）。

## 当前开发状态（重要）

项目处于**阶段三完成、阶段四待开始**：单机 MVP 已可用（ROM 加载 → 帧循环 → 画面渲染 → 音频播放 → 输入控制 → 存档读档），联机功能和高级功能尚未实现。

### 各层实际状态

| 层 | 状态 | 说明 |
|-|-|-|
| **VirtualNes.Core** | ✅ 完整 | 142+ 个 `.cs` 文件，CPU/PPU/APU/Mapper 全部就绪 |
| **Server — Impl/** | ✅ 已实现 | DebugerImpl、SupporterImpl、WebSoundDataBuffer |
| **Server — Services/** | ✅ 核心已实现 | ConfigurationService、RomStorageService、NESHostService、SaveStateService、AudioService、InputPollingService 已实现；CheatService、RoomService 仅接口 |
| **Server — Hubs/** | ✅ 单机已实现 | EmulatorHub + IEmulatorClient 已实现；MultiplayerHub 未实现 |
| **Server — Background/** | ✅ 已实现 | FrameTimerService、AudioLoopService、AutoSaveService |
| **Server — Extensions/** | ✅ 已实现 | ServiceCollectionExtensions、CoreIntegrationExtensions、FileLoggerExtensions |
| **Server — Utilities/** | ✅ 已实现 | NESPalette、RomParser、KeyMappingConverter、GamepadStateConverter、FrameBufferEncoder、AudioResampler |
| **Web — Pages (13个)** | ✅ 已设计 | Home/Emulator/Lobby/Room/Library/Settings/About 等 |
| **Web — Controls (17个)** | ✅ 已设计 | NESCanvas/VirtualGamepad/各设置面板等 |
| **Web — JS (4个)** | ✅ 已实现 | Canvas 渲染/音频/输入/全屏 |

### 已完成阶段

- **阶段零（基础设施）**：6 个 Utilities 全部完成
- **阶段一（核心接口 + 基础服务）**：3 个 Impl + ConfigurationService + RomStorageService + AudioService + InputPollingService + CoreIntegrationExtensions 全部完成
- **阶段二（NES 实例 + 帧循环）**：NESHostService + FrameTimerService + AudioLoopService + SaveStateService + AutoSaveService 全部完成
- **阶段三（Hub + Web 对接）**：EmulatorHub + ServiceCollectionExtensions + 删除 Stub 服务 + 单机 MVP 验证全部完成

### 待实施阶段

- **阶段四（联机功能）**：RoomService、NESInstanceManager、MultiplayerHub、联机帧循环、断线处理（8 项任务）
- **阶段五（高级功能）**：CheatService、倒带、NTSC/PAL 切换、FDS/NSF、4 人模式、观战、录像回放（13 项任务）

详细任务列表和依赖关系见 `Doc/Server实现流程任务列表.md`。

### 当前服务注册

`Program.cs` 中调用 `AddNesEmulatorServices()` 注册全部已实现服务，`InitializeNesCore()` 初始化核心静态定位器，`MapHub<EmulatorHub>("/hubs/emulator")` 映射 SignalR 路由。未实现的服务（ICheatService、IRoomService）以 TODO 注释预留。

## 架构

### 模拟器核心架构（VirtualNes.Core）

`NES` 类是总入口，构造函数接收 ROM 文件路径，组装各子系统：

```
NES (总控)
├── CPU     — 6502 指令集模拟（R6502 寄存器上下文）
├── PPU     — 图像处理单元，输出 272×240 帧缓冲
├── APU     — 音频处理单元
│   ├── APU_INTERNAL  — 内部5声道（矩形波×2、三角波、噪声、DPCM）
│   └── ApuEX/        — 扩展音频芯片（VRC6/7、MMC5、FDS、N106、FME7）
├── PAD     — 输入控制 + PadEX/ 扩展外设
├── ROM     — ROM 文件加载（支持 .nes、.fds、.nsf 格式）
├── Mapper  — 存储体映射器（183+ 种 Mapper）
├── MMU     — 全局内存管理（静态类，所有 RAM/VRAM/寄存器缓冲区）
└── NesConfig — 制式配置（NTSC 60Hz / PAL 50Hz 时序参数）
```

**关键数据流：**

* `NES.EmulateFrame()` 按扫描线模拟一帧，交替推进 CPU 和 PPU
* CPU 通过 `NES.Read()`/`NES.Write()` 访问内存，内部路由到 MMU/Mapper/PPU/APU
* PPU 输出写入帧缓冲 `ppu.GetScreenPtr()` → 272×240 像素（**调色板索引 0-63，不是 RGBA**，需查表转换）
* APU 音频数据写入 `ISoundDataBuffer` 接口回调
* 输入通过 `PAD.Sync(ControllerState)` 每帧注入
* 存档通过 `NES.GetState()`/`LoadState()` 实现完整状态序列化

**Core 暴露的关键接口（Server 层需实现）：**

| 接口 | 文件 | 方法数 | 用途 |
|-|-|-|-|
| `ISupporterImpl` | `Supporter/Supporter.cs` | 12 | 文件 I/O、配置访问、输入获取 |
| `IDebugerImpl` | `Debuger.cs` | 2 | `Log(string)`, `LogError(string)` |
| `ISoundDataBuffer` | `CoreLibs/ISoundDataBuffer.cs` | 1 | `WriteByte(byte)` — 音频采样输出 |

### Server 层架构

Server 层是业务逻辑中间层，当前单机功能已完整实现。目录结构：

```
YXS-NES-Blazor.Server/
├── Impl/          — SupporterImpl, DebugerImpl, WebSoundDataBuffer ✅
├── Services/NES/  — INESHostService + NESHostService（NES 实例封装）✅
├── Services/Configuration/ — ConfigurationService（配置热生效）✅
├── Services/RomStorage/    — RomStorageService（ROM 上传/缓存/元数据）✅
├── Services/SaveState/     — SaveStateService（10 槽位 + SRAM + FDS）✅
├── Services/Audio/         — AudioService（静音/音量控制）✅
├── Services/Background/    — FrameTimerService + AudioLoopService + AutoSaveService + InputPollingService ✅
├── Services/Room/          — IRoomService + RoomService（联机，待实施）
├── Services/Cheat/         — ICheatService（金手指，待实施）
├── Hubs/          — EmulatorHub + IEmulatorClient ✅；MultiplayerHub 待实施
├── Models/        — DTO（Room, Game, Storage, Config）✅
├── Extensions/    — ServiceCollectionExtensions、CoreIntegrationExtensions、FileLoggerExtensions ✅
└── Utilities/     — NESPalette、RomParser、KeyMappingConverter、GamepadStateConverter、FrameBufferEncoder、AudioResampler ✅
```

**实施顺序（来自 `Doc/架构设计.md` 第八章）：**

1. ~~Impl/ → DebugerImpl（打通日志）~~ ✅
2. ~~ConfigurationService → RomStorageService~~ ✅
3. ~~SupporterImpl（依赖 Config 和 ROM 存储）~~ ✅
4. ~~WebSoundDataBuffer + AudioService~~ ✅
5. ~~NESHostService（依赖 Supporter、SoundBuffer）~~ ✅
6. ~~FrameTimerService + AudioLoopService~~ ✅
7. ~~SaveStateService、Extensions、Hubs~~ ✅
8. 联机功能（RoomService + MultiplayerHub）← **当前阶段**
9. 高级功能（CheatService、倒带、录像回放等）

### Web 前端架构

Blazor Web App（.NET 10），Interactive Server 渲染模式。所有组件使用**内联 `@code` 块**（无 `.razor.cs` 代码隐藏文件）。

路由表、Controls 组件树、JS 互操作文件、设计风格（复古像素怀旧风，色值 `#e52521`/`#f7d44a`/`#f5f0e1`/`Press Start 2P` 字体）详见 `Doc/Web页面布局.md`。

SignalR 连接由 Blazor Server 内置的交互式连接机制处理，无需自定义 `signalrClient.js`。

### 文件日志

`FileLoggerExtensions` 将日志写入 `data/logs/` 目录，按日期轮转。在 `Program.cs` 中通过 `builder.Logging.AddFileLogger(builder.Environment)` 注册。

## 重要约定

### 核心库中的服务定位器

核心库使用 `Supporter.S` 静态单例访问外部服务，必须在应用启动时初始化。`CoreIntegrationExtensions.InitializeNesCore()` 封装了完整的初始化序列：

```csharp
// 初始化顺序很重要：先 Debuger（日志可用），再加载配置，最后 Supporter（依赖配置）
Debuger.Setup(debugerImpl);
configService.LoadConfig();
Supporter.Setup(supporterImpl);
```

### 线程安全

NES 核心完全非线程安全，Server 层保证：

* `EmulateFrame()` 调用严格串行化（单一 `FrameTimerService` 定时器线程）
* NES 实例操作通过 `lock(_nesLock)` 保护
* `WebSoundDataBuffer` 使用 `Channel<byte>` SPSC 无锁读写（SingleWriter=true, SingleReader=true）
* 房间/输入等并发数据结构使用 `ConcurrentDictionary`

**死锁预防关键规则：**

* Timer 回调中不要 `await` Hub 方法（使用 fire-and-forget）
* Hub 方法中调用 NES 操作时，用 `Task.Run` 避免阻塞 SignalR 消息循环
* 帧循环永远不在锁内等待外部输入

### PPU 像素格式

`ppu.GetScreenPtr()` 返回 6 位调色板索引（0-63），不是 RGBA。Server 层需通过 64 色调色板表转换为 RGBA。转换流程和调色板数据参考 `Doc/Server层设计指南.md` 第 3.1.5 节，64 色 RGB 值内置于 `Utilities/NESPalette.cs`。

### 服务生命周期

所有服务注册为 **Singleton**——Blazor Server 每个 Circuit 共享同一服务端，NES 实例全局唯一（单机模式）或按房间持有（联机模式）。

### 配置热生效

`SupporterImpl.Config` 返回 `IConfigurationService.GetConfig()` 的同一引用，Core 层修改配置字段后立即生效。音量等实时变更项需额外调用 `apu.SoundSetup()`。

### 音频输出

APU 调用 `ISoundDataBuffer.WriteByte` 非常频繁（48000Hz × 8bit = 每秒 48000 次），`WebSoundDataBuffer` 使用 `Channel<byte>` 作为无锁缓冲区，`AudioLoopService` 以 ~42ms（2048 samples）间隔批量消费并通过 SignalR 推送到客户端。

### 内存管理

* `MMU` 是静态类，所有内存缓冲区以 `byte[]` 静态字段存在
* `ArrayRef<byte>` 用于零拷贝的 Span 式切片引用
* 核心库启用了 `unsafe` 代码（PPU 中使用指针操作帧缓冲）

### 调试输出

Nes 核心通过 `Debuger.Setup(IDebugerImpl)` 接入日志，构造和运行时频繁输出（约 10-20 条/次加载），Server 层的 `DebugerImpl` 将日志桥接到 `ILogger<DebugerImpl>`，使用结构化日志模板避免字符串插值开销。
