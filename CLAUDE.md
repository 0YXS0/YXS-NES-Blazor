# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

NES 模拟器，C# 实现。三层架构：

```
VirtualNes.Core  ←  YXS-NES-Blazor.Server  ←  YXS-NES-Blazor.Web
   (模拟器核心)         (业务逻辑层)              (Blazor UI 层)
```

* **VirtualNes.Core** — VirtuaNES (C++) 移植，CPU/PPU/APU/Mapper/ROM/MMU
* **YXS-NES-Blazor.Server** — 业务逻辑中间层，NES 实例管理、SignalR、ROM 存储等
* **YXS-NES-Blazor.Web** — Blazor Server 前端，纯 UI 层，DI 调用 Server 层

> 目录名用连字符（`YXS-NES-Blazor.Server`），C# 命名空间用下划线（`YXS_NES_Blazor.Server`）。

设计文档（13 份，详见 `Doc/`）：

| 文档 | 版本 | 用途 |
|------|------|------|
| `Doc/架构设计.md` | v1.7 | 三层架构总览、接口定义、数据流、关键设计决策 |
| `Doc/Server层设计指南.md` | v1.6 | Server 层类/方法级设计契约、线程模型、生命周期 |
| `Doc/NES功能列表.md` | v1.1 | 98 项功能目录（P0-P2 优先级） |
| `Doc/Web页面布局.md` | v1.1 | 9 页面 + 18 控件 UI 布局、设计风格 |
| `Doc/Server实现流程任务列表.md` | v1.3 | 49 项任务、5 阶段实施跟踪 |
| `Doc/存档格式.md` | v2.3 | .vns 二进制格式、用户隔离目录结构、归属规则 |
| `Doc/用户管理架构设计.md` | v1.5 | User 系统（名+PIN认证、配置跟随、跨设备同步） |
| `Doc/单机与联机统一管理方案.md` | v1.4 | NESRunner 统一引擎设计、共享状态访问协议 |
| `Doc/联机实施方案.md` | v1.4 | 联机房间管理、帧循环、SignalR Hub 详细设计 |
| `Doc/健康检查与监控.md` | v1.0 | 健康端点、SRAM 崩溃保护、NES 实例泄漏检测 |
| `Doc/安全设计.md` | v1.0 | 密码哈希、SignalR 速率限制、输入净化、ROM 上传安全 |
| `Doc/日志架构设计.md` | v1.0 | Serilog 日志架构（实例追溯、错误分流、异步防阻塞） |
| `Doc/测试策略.md` | v1.0 | xUnit+Moq 测试框架、覆盖率目标、联机自动化测试 |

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
| 外部依赖 | `System.Memory` 4.6.0 | `Microsoft.AspNetCore.App` | Bootstrap |

NuGet 依赖最小化原则。Server 层 `Microsoft.AspNetCore.App` 框架引用已包含 SignalR、DI、Configuration、Logging、`System.Threading.Channels` 等。

## 服务生命周期

| 生命周期 | 服务 | 原因 |
|---------|------|------|
| **Singleton** | DebugerImpl, SupporterImpl, RomStorageService, SaveStateService | 静态 Core 依赖或全局共享（4 项） |
| **Scoped** | NESHostService, ConfigurationService, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService, UserService | 每个浏览器标签页独立 NES 实例、配置和 Profile（8 项） |

> **已变更：** ConfigurationService 从 Singleton 改为 Scoped（Per-Circuit 配置隔离）。WebSoundDataBuffer 从 DI 移除（由 NESRunner 内部创建）。联机服务（IRoomService、NESInstanceManager）按 Singleton 注册（待实现阶段）。

**FrameTimerService / AudioLoopService / AutoSaveService** 不再是 `IHostedService`，由 `Emulator.razor` 管理生命周期（`OnAfterRenderAsync(firstRender)` 调用 `Start()`，`DisposeAsync()` 调用 `StopAsync()`）。三个服务均有 `_started` 防重复调用和 `_disposed` 守卫。

**Emulator.razor 必须实现 `IAsyncDisposable`**（非 `IDisposable`），使用 `async ValueTask DisposeAsync()` 而非 `async void Dispose()`——后者在 Circuit 断开时未处理异常可致进程崩溃。

## 架构要点

### NESRunner 统一引擎（文档设计阶段，代码待实现）

`Doc/单机与联机统一管理方案.md` 定义了 NESRunner 类——封装 NES 构造/销毁、Tick（pad.Sync+EmulateFrame+apu.Process+ConvertFrameBuffer）、GetState/LoadState/Reset 等全部 NES 操作的引擎类。不绑定 DI 生命周期，可被单机 Scoped NESHostService 和联机 GameRoom 共用。

当前过渡期：NESHostService 直接持有 `NES _nes` 实例，内联执行所有操作。

### 存档系统

**用户隔离：** 存档按 用户隔离，接口签名 `SaveToSlot(string userName, string romId, ...)`。User 系统设计见 `Doc/用户管理架构设计.md`。

**目录结构：** `data/state/{userName}/{romId}/slot_n.vns`、`data/save/{userName}/{romName}.sav`

**联机存档归属：** 房间存活期存 `data/rooms/{roomId}/`，关闭时迁移到房主 Profile。仅房主可存档。

**旧格式迁移：** `data/state/{romId}_slot{n}.vns` → `data/state/Default/{romId}/`，启动时一次性执行。

**SRAM 写入原子性：** 所有存档文件使用"写临时文件 + 原子重命名"模式（`AtomicFileWriter`）。

### 线程安全

* `EmulateFrame()` 严格串行化（FrameTimerService + `_nesLock`）
* **ConvertFrameBuffer 必须在锁内执行**——锁外执行存在 Use-After-Dispose 漏洞
* `SupporterImpl.CurrentRomId`（Singleton 字段）**仅 NES 构造期间使用**，受 NESRunner 静态 `_createLock`（含 finally 释放）保护
* 存/读档操作通过 **Scoped `INESHostService.CurrentRomId`** 定位 ROM，不依赖 Singleton `_supporter.CurrentRomId`
* `EmulatorHub` 和 `AutoSaveService` 从 `_nesHost.CurrentRomId` 获取 ROM ID，从 `UserService.CurrentProfileName` 获取 用户名
* `WebSoundDataBuffer` 使用有界 `Channel<byte>`（4096, DropOldest）
* `InputPollingService` 使用 `ConcurrentDictionary` 按 ConnectionId 隔离
* `_framePending` 用 `Interlocked.Increment/Decrement`
* `_isPaused` 标记为 `volatile`，跨线程可见
* **Singleton 不能注入 Scoped 依赖（Captive Dependency）**。SaveStateService 通过调用方传 `userName` 参数解决；SupporterImpl 通过 `NesUserContext`（AsyncLocal）获取 用户名

### 重要约定

**Dispose 模式：** `Emulator.razor` 必须 `IAsyncDisposable` + `async ValueTask DisposeAsync()`，每个后台服务 StopAsync 独立 try-catch。

**配置切换：** `IConfigurationService.LoadProfileConfig` 原地更新 `_config` 字段值（不替换引用，Core 层自动感知）。

**PPU 像素格式：** `GetScreenPtr()` 返回 `uint*`（调色板索引 0-63），`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表转 RGBA。

**初始化顺序：** `CoreIntegrationExtensions.InitializeNesCore()`：① `Debuger.Setup` → ② `CreateScope` 内 `LoadConfig`（Config 是 Scoped） → ③ `Supporter.Setup` → ④ 创建 data 子目录（roms/save/state/config/profiles/rooms/bios/logs）。

**Singleton/Scoped 访问：** `SupporterImpl` (Singleton) 通过 `NesUserContext.Current` (AsyncLocal) 获取当前 用户名。`NESRunner.Tick/Reset/DisposeAsync` 在操作前设置，`finally` 中清理（DisposeAsync 的 finally 必须在 `_nes.Dispose()` 完成后执行）。

**帧预算补偿：** 单机 FrameTimerService 和联机 RunFrameLoop 均有 Stopwatch 帧预算测量 + 帧债务系统（上限 10 帧），防止 Tick 耗时超出 16.67ms 预算后帧率下降。
