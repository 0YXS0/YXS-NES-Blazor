# 提交门禁测试清单映射（阶段 001）

> 本清单只记录**本阶段已自动化**的范围，对应《Doc/测试与验收策略.md》v3.0 的小节编号。
> §6.1、§6.2 的快速部分与 §3、§11.1、§12.1 的现有安全基线已纳入提交门禁；
> **阶段 002–007 的范围（Core/诊断 ROM、NESRunner、RoomService 完整状态机、Hub/E2E、
> 容量/性能/长稳、仓储迁移等）仍待后续阶段实现**，本清单不代表全部发布验收已完成；
> RoomService 的基础命令测试与 NESInstanceManager 注册表测试已于阶段补充。

## 运行方式

```bash
dotnet build YXS-NES-Blazor.slnx --nologo
dotnet test YXS-NES-Blazor.Tests/YXS-NES-Blazor.Tests.csproj --nologo --blame-hang-timeout 2m
```

挂起诊断：`test.runsettings`（TestSessionTimeout=120s，经 csproj `RunSettingsFilePath` 挂接）
+ `xunit.runner.json`（`longRunningTestSeconds=15`、`diagnosticMessages=true`）
+ 外部编排器的 `--blame-hang-timeout 2m`。

## 测试类 → v3.0 小节映射

| 测试类 / 方法 | v3.0 小节 | 覆盖点 |
|---|---|---|
| `Architecture/ProjectGraphTests` 全部方法 | §6.1（架构约束） | 从实际 slnx/csproj 解析项目图：Core 不引用 Server/Web、Server 不引用 Web；Core=netstandard2.0，Server/Web/Tests=net10.0；仓库根自 `AppContext.BaseDirectory` 向上探测，无硬编码绝对路径 |
| `Architecture/ServiceRegistrationTests.AddNesEmulatorServices_RegistersExpectedLifetime` | §6.1（DI 契约） | 设计表关键 Singleton/Scoped 描述符生命周期 |
| `Architecture/ServiceRegistrationTests.AddNesEmulatorServices_RegistersRoomServiceAsHostedService` | §6.1 | RoomService 的 IHostedService 工厂注册 |
| `Architecture/ServiceRegistrationTests.AddNesSignalR_RegistersSignalRWithMessagePackProtocol` | §6.1 | MessagePack Hub 协议注册 |
| `Architecture/ServiceRegistrationTests.Container_BuildsWithValidateOnBuildAndValidateScopes` | §6.1 | ValidateOnBuild+ValidateScopes 全图构建（临时目录 Fake 环境，不写仓库 data、不监听端口） |
| `Architecture/ServiceRegistrationTests.ScopedNesPipelineServices_AreIsolatedPerScope` | §6.1 | INESHostService/UserService/FrameTimerService/AudioLoopService/AutoSaveService 双 Scope 实例隔离 + Singleton 对照 |
| `Architecture/ServiceRegistrationTests.ScopedServices_CannotBeResolvedFromRootWhenScopesValidated` | §6.1 | 根容器俘获 Scoped 服务被拒绝 |
| `Room/PublicRoomContractTests.PublicDtos_DoNotExposeSecretsOrTransportConnectionIds` | §6.1 / §12.1 | RoomInfo/PlayerSlot 属性面无密码、Salt、票据、令牌、ConnectionId 字段 |
| `Room/PublicRoomContractTests.Snapshot_JsonPayload_ContainsNoSecretsOrAbsolutePaths` | §12.1 | JSON 广播样本无秘密与绝对路径 |
| `Room/PublicRoomContractTests.Snapshot_MessagePackPayload_ContainsNoSecretBytes` | §12.1 | MessagePack（AddMessagePackProtocol 默认协议选项）序列化字节中敏感字段不可见 |
| `Room/PublicRoomContractTests.RoomInfo_JsonRoundTrip_PreservesDefaultsEnumsAndNulls` | §6.1 | 默认值/枚举（字符串形式）/null 的 JSON 稳定往返 |
| `Room/PublicRoomContractTests.RoomInfo_MessagePackRoundTrip_PreservesDefaultsEnumsAndNulls` | §6.1 | 同上的 MessagePack 往返 |
| `Room/PublicRoomContractTests.JoinRoomResult_ReconnectToken_NeverEntersRoomInfoBroadcast` | §12.1 | 调用者私有重连令牌不进入 RoomInfo 广播快照 |
| `Room/GameRoomActorTests.ConcurrentCommands_AreExecutedSerially_AndNeverOverlap` | §6.2 | 500 并发命令串行执行、无重叠，3 轮重复结果确定 |
| `Room/GameRoomActorTests.SequentiallyEnqueuedCommands_ExecuteInFifoOrder` | §6.2 | 单写入方 FIFO 顺序 |
| `Room/GameRoomActorTests.EnqueueAsync_CommandException_PropagatesToCallerWithoutKillingLoop` | §6.2 | 命令异常回传且命令循环存活 |
| `Room/GameRoomActorTests.CreateReconnectToken_*` / `RoomParticipant_DoesNotStorePlaintextToken` | §12.1 | 重连令牌 ≥256 bit 熵、仅保存 SHA-256 摘要 |
| `Room/GameRoomActorTests.VerifyReconnectToken_*` | §12.1 | 摘要比较路径（CryptographicOperations.FixedTimeEquals）、过期/空白/篡改拒绝 |
| `Security/SafeStoragePathTests` 全部方法 | §3 / §11.1 | 表驱动：绝对路径、点段、两类分隔符、空白、Unicode Form C 规范化别名、根前缀碰撞、尾随点/空格、Windows 保留设备名（含上标变体，跨平台拒绝）、超长/大小写边界；跨平台差异用显式条件断言 |
| `Security/MultiplayerTicketTests` 全部方法 | §12.1 | 空身份、默认(10min)/自定义寿命、篡改、过期（手动 TimeProvider，无 Sleep）、DataProtection purpose/provider 绑定、UserId/用户名绑定、随机 nonce、并发签发与验证 |

## 本阶段暴露并修复的最小缺陷

| 缺陷 | 修复 | 锁定测试 |
|---|---|---|
| `SafeStoragePath` 未统一 Unicode 规范，Form D 组合别名行为未定义 | 统一 Form C：非 Form C 输入拒绝（不做静默规范化） | `CombineUnderRoot_DecomposedFormD_IsRejected_ComposedFormC_IsAccepted` |
| `SafeStoragePath` 放行 Windows 保留设备名（CON/NUL/COM1…含上标变体） | 按存储格式跨平台拒绝 | `CombineUnderRoot_WindowsReservedDeviceName_*` / `_SuperscriptComLptVariants_*` |
| `MultiplayerTicketService` 直接使用 `DateTimeOffset.UtcNow`，过期路径不可确定性测试 | 注入 `TimeProvider`（可选参数，默认 `TimeProvider.System`；DI 中 `TryAddSingleton(TimeProvider.System)`） | `DefaultLifetime_*` / `CustomLifetime_*` |
| `RoomService` 领域命令（建房/加入/开始/暂停/恢复/离开）此前无测试 | 补真实 RoomService + 测试替身 Hub/Manager 的行为测试 | `Room/RoomServiceTests` 全部方法（含暂停/恢复幂等回归） |
| `NESInstanceManager` 房间→Runner 注册表无语义测试 | 覆盖缺失 ROM、重复创建替换、销毁移除与计数 | `Room/NESInstanceManagerTests` 全部方法 |
| KeyboardEvent.code / Gamepad → NES 按钮映射无测试 | 表驱动锁定映射契约与摇杆死区边界 | `Utilities/ConverterTests` 全部方法 |
| 模拟器 UI 状态在页面导航后重置（缩放、存档槽位） | Scoped 会话状态 + 按 ROM 记忆槽位 | `Services/EmulatorUiStateTests` 全部方法 |
| 主音量仅存在于页面实例/客户端 GainNode，导航后丢失 | 服务端会话镜像 + 浏览器 localStorage 持久化 | `Services/AudioServiceTests` 全部方法 |
| 满员判定只看在线人数，断线占位时 JoinRoom 抛 LINQ 异常 | 满员与槽位占用口径统一，返回业务错误 | `RoomServiceTests.JoinRoom_WhenAllSlotsHeldByDisconnectedParticipants_ReturnsRoomFull` / `Rejoin_*` |
| 日志只按 Level/Category/Instance 过滤，无法按用户/ROM/房间与动作对象查询 | 新增审计事件表、写入服务与 `/admin/audit` 页面 | `Services/AuditLogTests` 全部方法 / `RoomServiceTests.*_WritesAuditEvent*` |

## 待后续阶段（002–007，未自动化）

- §4/§5：Core 诊断 ROM、NESRunner/多 Runner、SRAM、后台循环行为
- §7：RoomService 完整状态机、授权矩阵、容量、真实 HubConnection/WebSocket
- §8/§9：仓储事务、迁移、用户删除、Cookie 属性、上传/模糊、安全响应头
- §10：Playwright / Razor / Circuit / Canvas / Audio / 移动端实机
- §13+：弱网、媒体背压、Metrics、性能、恢复、容量、24 小时长稳
