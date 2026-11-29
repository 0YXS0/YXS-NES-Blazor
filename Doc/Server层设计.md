# YXS-NES-Blazor Server 层设计

> 文档版本：v3.0（2026-11-29）
> 文档职责：Server 模块、服务契约、并发、生命周期和错误边界
> 实现项目：`YXS-NES-Blazor.Server`

## 1. 设计原则

1. Server 是 Web 与 Core 之间唯一业务层。
2. Web 只能依赖公开服务接口和公开 DTO，不访问房间内部类型。
3. Singleton 不得直接依赖 Scoped 服务。
4. 每个 NES 实例只有一个 Runner 所有者和一把实例锁。
5. 联机授权必须在 RoomService 领域边界再次验证，不能只依赖 UI 或 Hub。
6. 文件路径、用户身份和权限信息必须由服务器生成或验证。
7. 后台循环必须可停止、可等待、可重复释放。

## 2. 模块结构

| 目录 | 职责 |
|---|---|
| `Impl/` | Core 的平台桥接、调试输出和音频缓冲实现 |
| `Services/NES/` | NESRunner、单机主机接口和实例管理 |
| `Services/Background/` | 帧、音频、输入和自动存档后台服务 |
| `Services/Room/` | 房间注册表、Actor、状态机、联机帧循环 |
| `Services/RomStorage/` | ROM 文件、元数据、收藏和历史 |
| `Services/SaveState/` | 即时存档、SRAM、磁盘差分（联机存档直接使用房主用户存档） |
| `Services/Configuration/` | 全局与用户配置加载和保存 |
| `Services/User/` | 用户资料、登录、PIN 和设备关联 |
| `Hubs/` | 单机与联机 SignalR 传输适配器 |
| `Security/` | Data Protection 票据、密码、路径和限速安全组件 |
| `Logging/` | 日志字段和过期目录清理 |
| `Utilities/` | 原子写入、图像编码、调色板和格式转换 |

## 3. 服务生命周期

| 生命周期 | 服务 | 说明 |
|---|---|---|
| Singleton | DebugerImpl、SupporterImpl | Core 静态桥接只初始化一次 |
| Singleton | ConfigurationService | 当前为全局可变配置，存在跨 Circuit 串扰 |
| Singleton | RomStorageService、SaveStateService | 全局文件仓储 |
| Singleton | NESInstanceManager、RoomService | 全局联机房间和 Runner 注册表 |
| Singleton | 票据、Cookie、密码及限速服务 | 无会话可变状态 |
| Scoped | NESHostService、AudioService、InputPollingService | 每 Circuit 单机实例 |
| Scoped | FrameTimerService、AudioLoopService、AutoSaveService | 由单机页面管理启动和停止 |
| Scoped | UserService | 当前 Circuit 用户状态 |

`RoomService` 同时作为 Singleton 和 HostedService 使用，两个注册必须解析为同一实例。

## 4. Core 平台桥接

### 4.1 初始化顺序

应用在任何 NES 操作前依次完成：

1. 初始化 Debuger；
2. 加载模拟器配置；
3. 初始化 Supporter；
4. 创建 `data/` 子目录；
5. 执行旧存档格式的一次性迁移。

### 4.2 SupporterImpl

SupporterImpl 负责 Core 所需的配置、ROM、SRAM、磁盘差分和环境查询。当前它是 Singleton，并通过 `NesUserContext` 的 AsyncLocal 获取 SRAM 存储用户名。

约束：

- `CurrentRomId` 只应作为构造期兼容桥接，不得作为多实例运行期状态源。
- 异步 fire-and-forget 任务不得依赖隐式 NesUserContext。
- 新增持久化调用应显式携带 StorageIdentity。

### 4.3 WebSoundDataBuffer

每个 NESRunner 内部创建独立缓冲，不通过 DI 共享。当前使用有界 Channel 和 DropOldest，适合实时音频但必须监控欠载与溢出。

## 5. NESRunner 契约

NESRunner 是单机和联机共享的模拟执行边界，不绑定 DI 生命周期。

主要职责：

- 创建、替换和销毁 NES；
- 同步输入并执行模拟帧；
- 在锁内完成 272×240 到 256×224 RGBA 转换；
- 提供 Reset、SoftReset、GetState、LoadState、视频模式和声道控制；
- 持有每实例 SoundBuffer、ROM 信息、帧计数及用户上下文；
- 在事件触发前复制输出，避免调用方持有 Core 内存。

并发规则：

- 所有 Core 操作进入实例 `_nesLock`。
- 构造阶段进入静态 `_createLock`，并在 finally 中恢复全局桥接状态。
- 不在 `_nesLock` 内执行未知外部回调。
- Dispose 最多等待锁 3 秒；超时和异常均必须记录。

当前缺陷是配置和 CurrentRomId 仍有全局来源。目标是由 `NESRunnerOptions` 显式传入 ROM、制式、四人模式、配置快照和 StorageIdentity。

## 6. 单机服务

### 6.1 NESHostService

Scoped 薄包装，负责当前 Circuit 的 Runner、输入聚合、暂停状态和速度状态。页面切换可保留已加载 ROM，但 Circuit 销毁必须释放 Runner。

`CurrentRomId` 当前实现转发 Singleton SupporterImpl，不符合 Scoped 语义；调用方应优先使用页面或 Runner 的 ROM 标识。

### 6.2 FrameTimerService

- 使用 PeriodicTimer 驱动单机 Tick；
- 支持 NTSC/PAL 和速度倍率；
- 采用帧债务补偿且追赶上限为 10 帧；
- Start 必须防重复，StopAsync 必须等待循环退出。

### 6.3 AudioLoopService

消费当前 Runner 的 SoundBuffer，通过 JS 互操作推送浏览器。它只在单机模式运行，联机音频由联机 Hub 媒体链路发送。

### 6.4 InputPollingService

按连接和玩家索引保存完整按钮状态。状态更新必须使用按钮掩码；离开、断线或切换模式时清零。

### 6.5 AutoSaveService

定期保存 SRAM 或状态时必须显式使用当前用户和 ROM 标识。任一保存失败只记录错误，不允许终止帧循环。

## 7. 房间与 Hub

房间 Actor、状态机、重连和媒体协议统一定义在[联机架构设计.md](联机架构设计.md)。Server 层只规定以下边界：

- MultiplayerHub 是传输适配器，不持有领域状态；
- RoomService 是最终授权和房间状态权威；
- GameRoom、RoomParticipant、密码摘要和令牌摘要不得公开；
- 网络广播只能消费 Actor 命令结果，不应重新读取可变房间对象；
- EmulatorHub 只服务单机会话，不参与联机房间。

## 8. 仓储服务

仓储路径、格式、原子性和迁移统一定义在[数据与持久化设计.md](数据与持久化设计.md)。服务层约束如下：

- RomStorageService 负责 ROM 与库元数据，不负责当前用户身份。
- SaveStateService 是 Singleton，所有用户操作必须显式传入存储主体。
- ConfigurationService 当前同时承担仓储和会话配置，目标是拆成 Singleton 仓储与 Scoped 配置会话。
- UserService 删除用户时必须调用统一删除编排，不允许只删除 profile。

## 9. DTO 与错误契约

公开 DTO 必须满足：

- 不包含文件绝对路径、密码摘要、令牌摘要或 ConnectionId；
- 集合在发布后不再由服务端修改；
- 二进制负载声明大小上限；
- 新增字段保持向后兼容，删除/重命名字段必须升级协议版本。

当前 RoomInfo 和 PlayerSlot 是深拷贝的可变类型。目标是改为只读 record 和只读集合。

错误处理分层：

| 层 | 处理方式 |
|---|---|
| 参数与领域校验 | 返回稳定错误码和可展示消息 |
| 权限失败 | 拒绝命令，不泄漏目标是否存在的敏感细节 |
| 文件失败 | 记录资源标识和操作，不记录密码、PIN 或令牌 |
| Core 失败 | 停止对应 Runner，不影响其他房间/会话 |
| 应用停止 | 进入幂等关闭流程并记录未完成资源 |

## 10. 并发和锁顺序

1. 不同时持有多个 NESRunner 锁。
2. 不在 NESRunner 锁内等待网络、文件迁移或用户回调。
3. 房间写状态只在 Actor 中修改。
4. 文件资源锁按规范化资源键获取；禁止以原始用户输入作为锁键。
5. Actor 内允许等待当前房间的 Runner 操作，但长耗时文件迁移应转为显式状态和可恢复工作流。

## 11. 禁止依赖

- Singleton 服务禁止注入 UserService、NESHostService 或其他 Scoped 服务。
- Web 禁止注入 IRoomService 和 INESInstanceManager。
- Hub 禁止直接拼接存储路径。
- Core 禁止引用 ASP.NET Core、SignalR 或 Web 类型。
- 后台任务禁止通过静态页面实例访问 Circuit 状态。

## 12. 当前待修复项

- Actor 快照在命令结果外生成；
- ConfigurationService 和 CurrentRomId 跨实例共享；
- 用户删除编排不完整；
- 配置、ROM 元数据、收藏和历史缺少统一并发写保护；
- 房间关闭的取消/异常兜底不完整；
- 音频与可丢视频共用联机帧队列；
- DTO 尚未语言级不可变。

优先级和验收状态见[产品功能与路线图.md](产品功能与路线图.md)。
