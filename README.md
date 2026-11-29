<!--
  README.md — YXS-NES-Blazor
  中英双语 | Chinese-English Bilingual
-->

# 🎮 YXS-NES-Blazor

> 基于 Blazor Server 的 NES 模拟器 | C# 全栈实现 | [GPL v3](LICENSE.txt)

A Blazor Server-based NES emulator — full-stack C# implementation, licensed under GPL v3.

---

## 📖 项目简介

**YXS-NES-Blazor** 是一个运行在浏览器中的 NES（红白机/FC）模拟器，由 [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) (C++) 移植而来。采用 **Blazor Server** 交互式渲染模式，支持**单机游戏**和**多人在线联机**，覆盖桌面端与移动端。

核心亮点：
- 🖥️ **C# 全栈**：模拟器核心（CPU/PPU/APU/Mapper）→ 业务逻辑 → Blazor UI，全链路 C#
- 🌐 **Blazor Server**：服务端实时渲染，浏览器零插件运行
- 🔗 **联机房间**：SignalR + MessagePack 协议，支持多人在线同屏游戏
- 🎨 **NES 复古 UI**：CRT 显示器隐喻设计，像素字体，NES 红/金配色
- 📱 **移动端适配**：虚拟手柄 + 竖屏/横屏双模式布局
- ⚡ **RLE16 帧压缩**：无损压缩，200~2000 字节/帧，低延迟画面传输

## Overview

**YXS-NES-Blazor** is a browser-based NES (Famicom) emulator, ported from [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) (C++). Built with **Blazor Server** interactive rendering, it supports both **single-player** and **online multiplayer** gaming across desktop and mobile devices.

Key highlights:
- 🖥️ **Full-stack C#**: Emulator core → business logic → Blazor UI, all in C#
- 🌐 **Blazor Server**: Server-side real-time rendering, zero browser plugins
- 🔗 **Multiplayer Rooms**: SignalR + MessagePack protocol for online co-op gaming
- 🎨 **Retro NES UI**: CRT monitor aesthetic, pixel font, NES red/gold palette
- 📱 **Mobile Support**: Virtual gamepad + portrait/landscape dual-mode layout
- ⚡ **RLE16 Frame Compression**: Lossless, 200–2000 bytes/frame, low-latency transmission

---

## ✨ 功能特性 / Features

| 模块 Module | 功能 Feature | 状态 Status |
|-------------|-------------|-------------|
| 🎮 核心模拟 Core | CPU (6502)、PPU、APU（矩形波/三角波/噪声/DPCM）、150+ Mapper | ✅ |
| 🖼️ 画面 Video | 256×224 原生分辨率、NES 调色板 64 色、RLE16 帧压缩 | ✅ |
| 🔊 音频 Audio | Web Audio API、AudioWorklet 低延迟播放、GainNode 统一音量 | ✅ |
| 🕹️ 输入 Input | 键盘/手柄映射、触控虚拟手柄、多按键方案、P1~P4 端口分配 | ✅ |
| 💾 存档 Save | 即时存档（10 槽位 + CRT 缩略图）、SRAM 电池存档、原子写入 | ✅ |
| 👥 用户 User | 多用户系统、PBKDF2 PIN 认证、设备隔离、配置跟随 | ✅ |
| 🏠 联机 Multiplayer | 房间创建/加入、观战、踢出/提升/降级、断线重连、房主迁移 | ✅ |
| 📚 ROM 库 Library | 收藏/历史、SHA-256 去重、使用计数追踪、浏览器上传 | ✅ |
| 🔐 权限 Admin | Admin/User 二级角色、管理后台（用户/ROM/日志） | ✅ |
| 📱 移动端 Mobile | 虚拟手柄、竖屏/横屏布局、滑入抽屉面板、方向检测 | ✅ |
| 📝 日志 Logging | Serilog + SQLite 结构化存储、分级保留、自动备份 | ✅ |
| 🧪 测试 Tests | xUnit 616 项、Hub 集成测试、Fake 服务体系 | ✅ |

---

## 🏗️ 架构概览 / Architecture

```
┌─────────────────────────────────────────────┐
│  Browser (Canvas 2D + Web Audio API + JS)   │
├─────────────────────────────────────────────┤
│  YXS-NES-Blazor.Web       (Blazor Server)   │
│  Pages / Controls / Layout / Services       │
├─────────────────────────────────────────────┤
│  YXS-NES-Blazor.Server    (Business Logic)  │
│  NESRunner / RoomService / Hubs / Storage   │
├─────────────────────────────────────────────┤
│  VirtualNes.Core          (Emulator Core)   │
│  CPU / PPU / APU / Mapper / MMU / ROM       │
└─────────────────────────────────────────────┘
```

| 层 Layer | 框架 Target | 职责 Responsibility |
|----------|------------|---------------------|
| **VirtualNes.Core** | `netstandard2.0` | NES 硬件模拟：CPU 6502、PPU 图形、APU 音频、150+ Mapper |
| **YXS-NES-Blazor.Server** | `net10.0` | 业务逻辑：NESRunner 引擎、RoomService 联机房间、SignalR Hub、ROM/存档/用户管理 |
| **YXS-NES-Blazor.Web** | `net10.0` | Blazor Server UI：页面/控件/布局、JS 互操作（Canvas/Audio/Input） |

两条核心运行链路 / Two core runtime paths：

- **单机 / Single**: `JS Input → Blazor Circuit → NESHostService → NESRunner → Core → Canvas + WebAudio`
- **联机 / Multiplayer**: `JS Input → SignalR (MessagePack) → MultiplayerHub → GameRoom Actor → NESRunner → RLE16/PCM → Canvas + WebAudio`

> 联机模式下，帧和音频数据在浏览器 JS 端直接消费，**不经过 Blazor Circuit 往返**，确保低延迟。
> In multiplayer mode, frame and audio data are consumed directly by browser JS, bypassing the Blazor Circuit round-trip for low latency.

---

## 🚀 快速开始 / Quick Start

### 前置要求 / Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- 现代浏览器（Chrome / Firefox / Edge）— 支持 Web Audio API 和 Canvas 2D

### 构建与运行 / Build & Run

```bash
# 克隆仓库 / Clone
git clone https://github.com/MaricoPansy/YXS-NES-Blazor.git
cd YXS-NES-Blazor

# 构建 / Build
dotnet build

# 运行（开发热重载）/ Run with hot reload
dotnet watch --project YXS-NES-Blazor.Web

# 或直接运行 / Or run directly
dotnet run --project YXS-NES-Blazor.Web
# → 浏览器访问 / Open http://localhost:5279
```

### 运行测试 / Run Tests

```bash
dotnet test                                          # 全量测试 / All tests
dotnet test --filter "FullyQualifiedName~Integration" # 集成测试 / Integration
dotnet test --filter "FullyQualifiedName~Architecture" # 架构测试 / Architecture
```

### 部署 / Deploy

VS 2026：选择发布配置 `DeployToServer`，点“发布”即可完成 SSH 部署（停服、切换、启动、健康检查、失败回滚；`data/` 保留）。

```bash
# CLI 一键发布（与 VS 的 DeployToServer 相同）
dotnet publish YXS-NES-Blazor.Web -p:PublishProfile=DeployToServer

# 只发布到本地，不部署
dotnet publish YXS-NES-Blazor.Web -p:PublishProfile=DeployToServer -p:YXSDeployOnPublish=false

# 只做服务器只读预检
pwsh deploy/publish-to-server.ps1 -WhatIf
```

详见 [Doc/部署指南.md](Doc/部署指南.md)（一键发布、手工备用流程、nginx 反代）。

---

## 📸 截图 / Screenshots

### 主要页面 / Main Pages

| 模拟器 / Emulator | 游戏库 / Library | 联机大厅 / Lobby |
|:---:|:---:|:---:|
| ![模拟器](Doc/images/模拟器页面.webp) | ![游戏库](Doc/images/游戏库页面.webp) | ![联机大厅](Doc/images/联机大厅页面.webp) |

| 设置 / Settings | 关于 / About |
|:---:|:---:|
| ![设置](Doc/images/设置页面.webp) | ![关于](Doc/images/关于页面.webp) |

### 管理后台 / Admin Panel

| 用户管理 / Users | ROM 管理 / ROMs | 日志管理 / Logs |
|:---:|:---:|:---:|
| ![用户管理](Doc/images/用户管理页面.webp) | ![ROM管理](Doc/images/ROM管理页面.webp) | ![日志管理](Doc/images/日志管理页面.webp) |

---

## 📚 文档 / Documentation

项目设计文档位于 `Doc/` 目录，入口见 [Doc/README.md](Doc/README.md)。

| 文档 Document | 内容 Content |
|---------------|-------------|
| [架构设计](Doc/架构设计.md) | 系统边界、运行链路、核心决策 |
| [Server 层设计](Doc/Server层设计.md) | 模块职责、服务契约、并发模型 |
| [Web 交互与页面设计](Doc/Web交互与页面设计.md) | 路由、组件、桌面/移动布局 |
| [联机架构设计](Doc/联机架构设计.md) | Hub、房间 Actor、重连、协议 |
| [用户与安全设计](Doc/用户与安全设计.md) | 认证、授权、安全防护 |
| [数据与持久化设计](Doc/数据与持久化设计.md) | ROM/配置/存档/SRAM、迁移一致性 |
| [运维与可观测性设计](Doc/运维与可观测性设计.md) | 日志、健康检查、备份恢复 |
| [部署指南](Doc/部署指南.md) | 直连 / nginx 反代双模式 |
| [测试与验收策略](Doc/测试与验收策略.md) | 测试分层、故障恢复、发布门槛 |
| [产品功能与路线图](Doc/产品功能与路线图.md) | 功能状态、架构债务、里程碑 |

---

## 🤝 贡献 / Contributing

欢迎提交 Issue 和 Pull Request！详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

Contributions are welcome! See [CONTRIBUTING.md](CONTRIBUTING.md).

---

## 🙏 致谢 / Acknowledgments

- [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) — 原始 C++ NES 模拟器项目 / Original C++ NES emulator
- [NESdev Wiki](https://www.nesdev.org/wiki/Nesdev_Wiki) — NES 硬件参考文档 / Hardware reference
- Blazor / SignalR / .NET 团队 — 现代化的 Web 实时框架 / Modern real-time web framework
