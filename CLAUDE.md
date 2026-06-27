# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES（红白机/FC）模拟器，C# 实现。分为两层：
- **VirtualNes.Core** — 模拟器核心库，从 VirtuaNES (C++) 移植而来
- **YXS-NES-Blazor.Web** — Blazor Server 前端，在浏览器中运行模拟器

## 构建与运行

```bash
# 构建整个解决方案
dotnet build

# 运行 Web 应用 (默认 http://localhost:5279)
dotnet run --project YXS-NES-Blazor.Web

# 仅构建核心库
dotnet build VirtualNes.Core/VirtualNes.Core.csproj
```

项目使用 `.slnx` 解决方案格式（.NET 新格式），通过 `dotnet build` 或 Visual Studio 打开。

## 技术栈

| | VirtualNes.Core | YXS-NES-Blazor.Web |
|---|---|---|
| 目标框架 | `netstandard2.0` | `net10.0` |
| 语言版本 | C# 8.0 | 最新（隐式 using） |
| 特殊标记 | `AllowUnsafeBlocks` | `InteractiveServer` 渲染模式 |
| 外部依赖 | `System.Memory` 4.6.0 | Bootstrap（静态文件） |

核心库不依赖 Web 项目，Web 项目通过项目引用依赖核心库。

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
├── Mapper  — 存储体映射器（Bank Switching，100+ 种 Mapper）
├── MMU     — 全局内存管理（静态类，所有 RAM/VRAM/寄存器缓冲区）
└── NesConfig — 制式配置（NTSC 60Hz / PAL 50Hz 时序参数）
```

**关键数据流：**
- `NES.EmulateFrame()` 按扫描线模拟一帧，交替推进 CPU 和 PPU
- CPU 通过 `NES.Read()`/`NES.Write()` 访问内存，内部路由到 MMU/Mapper/PPU/APU
- PPU 输出写入帧缓冲 `ppu.GetScreenPtr()` → 272×240 像素
- APU 音频数据写入 `ISoundDataBuffer` 接口回调
- 输入通过 `PAD.Sync(ControllerState)` 每帧注入
- 存档通过 `NES.GetState()`/`LoadState()` 实现完整状态序列化

**三种渲染模式**（`EnumRenderMethod`）：`PRE_RENDER`、`POST_RENDER`、`POST_ALL_RENDER`、`TILE_RENDER`，影响 CPU/PPU 同步时序。

### Web 前端架构（YXS-NES-Blazor.Web）

标准 Blazor Web App（.NET 10），使用 Interactive Server 渲染模式：
- `Program.cs` — 标准 Minimal API 入口
- `App.razor` — HTML 壳（Bootstrap + Blazor Web 脚本）
- `Routes.razor` — 路由定义，使用 `MainLayout`
- `Components/Pages/` — Razor 页面（当前为模板页面）

## 重要约定

### 核心库中的服务定位器

核心库使用 `Supporter.S` 静态单例访问外部服务（文件 I/O、配置）。在 Web 项目中使用时，必须先初始化：

```csharp
// Supporter.S 需要被设置为一个实现 ISupporter 的实例
// 核心库通过这个模式避免直接依赖 System.IO 或 ASP.NET
```

### 调试输出

核心库通过 `Debuger.Setup(IDebugerImpl)` 接入日志输出。Web 项目应提供一个实现将日志桥接到 `ILogger`。

### 音频输出

核心库通过 `ISoundDataBuffer` 接口输出音频采样。Web 项目需要实现此接口，将音频数据送入浏览器（如 Web Audio API）。

### 内存管理

- `MMU` 是静态类，所有内存缓冲区以 `byte[]` 静态字段存在
- `ArrayRef<byte>` 用于零拷贝的 Span 式切片引用
- 核心库启用了 `unsafe` 代码（PPU 中使用指针操作帧缓冲）
