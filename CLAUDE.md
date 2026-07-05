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

设计文档：`Doc/架构设计.md`、`Doc/Server层设计指南.md`、`Doc/NES功能列表.md`、`Doc/Web页面布局.md`、`Doc/服务器实现流程任务列表.md`、`Doc/存档格式.md`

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

NuGet 依赖最小化原则。

## 当前开发状态

**单机 MVP 完成**（阶段三），联机功能（阶段四）和高级功能（阶段五）待实施。

| 层 | 状态 |
|-|-|
| **VirtualNes.Core** | ✅ CPU/PPU/APU/Mapper 就绪，MMU 已去静态化，NES 实现 IDisposable |
| **Server — Impl/** | ✅ DebugerImpl(S)、SupporterImpl(S)、WebSoundDataBuffer(Scoped) |
| **Server — Services/** | ✅ Configuration/RomStorage/SaveState(Singleton)、NESHost/Audio/InputPolling(Scoped) |
| **Server — Background/** | ✅ FrameTimer/AudioLoop/AutoSave（Scoped，Emulator.razor 管理生命周期） |
| **Server — Hubs/** | ✅ EmulatorHub + IEmulatorClient；MultiplayerHub 未实现 |
| **Web — 页面/控件** | ✅ 12 页面 + 17 控件（含 SaveManagerModal、SaveThumbnail） |

## 服务生命周期

| 类型 | 服务 | 原因 |
|------|------|------|
| **Singleton** | DebugerImpl, SupporterImpl, ConfigurationService, RomStorageService, SaveStateService | 静态 Core 依赖或全局共享 |
| **Scoped** | NESHostService, WebSoundDataBuffer, AudioService, InputPollingService, FrameTimerService, AudioLoopService, AutoSaveService | **每个浏览器标签页独立 NES 实例** |

**FrameTimerService / AudioLoopService / AutoSaveService** 不再是 `IHostedService`，由 `Emulator.razor.OnAfterRenderAsync(firstRender)` 调用 `Start()`，`Dispose()` 调用 `StopAsync()`。

**三个后台服务均有 `_disposed` 守卫**：`StopAsync()` 和 `Dispose()` 内 `try-catch ObjectDisposedException` 防止 DI 容器 dispose 服务后 `Emulator.Dispose()` 再次调用 Cancel 导致 Circuit 崩溃。

**SupporterImpl.CurrentRomId** 在 `NESHostService.LoadRomAsync` 的 `_nesLock` 外设置（避免 Task.Run 时序问题）。静态 `Supporter.S` 只持有一个 SupporterImpl（Singleton），多电路通过锁序列化 Core 访问。

## 架构

### 虚拟核心（VirtualNes.Core）

`NES` 类组装子系统：CPU(6502) → PPU(272×240帧缓冲) → APU(5声道+扩展) → PAD → ROM → Mapper → MMU

**关键数据流：**
* `EmulateFrame()` 按扫描线交替推进 CPU 和 PPU
* PPU 输出 `GetScreenPtr()` → 272×240 `uint*` 数组（调色板索引 0-63）
* `ConvertFrameBuffer()` 裁剪 272×240→256×224 并通过 `NESPalette.GetColor()` 查表转 RGBA
* APU 音频写入 `ISoundDataBuffer.WriteByte(byte)`
* 输入通过 `PAD.Sync(ControllerState)` 每帧注入
* 存档通过 `NES.GetState()`/`LoadState()` 序列化完整 NES 状态

### Server 层

```
YXS-NES-Blazor.Server/
├── Impl/          — DebugerImpl(S), SupporterImpl(S), WebSoundDataBuffer(Scoped)
├── Services/NES/  — INESHostService + NESHostService（Scoped）
├── Services/Configuration/ — ConfigurationService（S，配置热生效）
├── Services/RomStorage/    — RomStorageService（S，含 MarkAsFailed 标记不兼容 ROM）
├── Services/SaveState/     — SaveStateService（S，10 槽位 + 缩略图 + FrameCount 元数据）
├── Services/Audio/         — AudioService（Scoped）
├── Services/Background/    — FrameTimer + AudioLoop + AutoSave + InputPolling（均 Scoped）
├── Hubs/          — EmulatorHub + IEmulatorClient
├── Extensions/    — DI注册、Core初始化、文件日志
└── Utilities/     — NESPalette、RomParser、KeyMappingConverter 等
```

#### 存档格式

见 `Doc/存档格式.md`。概要：
- `.vns` 文件：`State.ToBytes()` 二进制序列化，22 字节 FILEHDR2 + 长度前缀 + 标签块（REG/RAM/MMU/MMC/CTR/SND/DISK/EXCTR）
- `_meta.json`：`SaveSlotInfo` 列表，含 `SlotIndex`/`SavedAt`/`FrameCount`/`GameName`/`RomId`/`FileSize`/`ThumbnailData`
- 缩略图：128×112 RGBA raw bytes → Base64 ≈76KB，最近邻下采样
- SRAM `.sav`：原始二进制，无头部
- `SaveToSlot` 签名含 5 个参数：`romId, slotIndex, stateData, gameName?, thumbnailBase64?, frameCount`

### Web 前端

Blazor Web App（.NET 10），Interactive Server 渲染模式。内联 `@code` 块。

#### 画布渲染
* PPU 272×240 → 裁剪至 256×224（NES 标准可见区域）
* 帧渲染**绕过 Blazor 组件树**：`OnFrameFromService` 直接调用 JS `renderNesFrame`，`NESCanvas.FrameData` 参数未使用
* 默认缩放自适应：JS `fitCanvasToContainer` + `ResizeObserver`
* 帧丢弃：`_framePending > 2` 时丢弃

#### 存档系统
* **SaveManagerModal** — 独立弹窗（5×2 卡片网格），替换旧的 SaveStatePanel 侧面板
* `SaveThumbnail` 组件 — 128×112 canvas，含 change detection + try-catch JSException 保护
* 存/读档后**自动关闭弹窗**，打开弹窗**自动暂停游戏**（`_modalAutoPaused` 标记）
* 自动存档：槽位 9，180s 间隔，无缩略图但含 FrameCount

#### 暂停机制
* `TogglePause()` 设置 `volatile _isPaused` + 异步传播到后台 `PeriodicTimer`
* **三重拦截消除延迟**：`OnFrameFromService` 入口检查 + `InvokeAsync` lambda 内检查 + `Interlocked.Exchange(ref _framePending, 0)` 清队列

## 重要约定

### 线程安全
* `EmulateFrame()` 严格串行化（FrameTimerService + `_nesLock`）
* `WebSoundDataBuffer` 有界 `Channel<byte>`（4096, DropOldest）
* `InputPollingService` `ConcurrentDictionary` 按 ConnectionId 隔离
* `_framePending` 用 `Interlocked.Increment/Decrement`
* `_isPaused` 标记为 `volatile`，跨线程可见

### 异步保存模式
`HandleSaveState` / `HandleDeleteSlot` 为 `async Task`，执行后调用 `StateHasChanged()` + `await InvokeAsync(StateHasChanged)` 双重重渲染，确保子组件（SaveThumbnail）被正确重建。

### PPU 像素格式
`GetScreenPtr()` 返回 `uint*`（调色板索引 0-63），`ConvertFrameBuffer()` 裁剪 272×240→256×224，通过 `NESPalette.GetColor()` 查表转 RGBA（小端序 → byte[] 为 [R][G][B][A]）。

### 初始化顺序
`CoreIntegrationExtensions.InitializeNesCore()` 启动时执行：`Debuger.Setup` → `LoadConfig` → `Supporter.Setup` → 创建 data 目录。每电路 NES 管道由 `Emulator.razor.OnAfterRenderAsync` 启动。
