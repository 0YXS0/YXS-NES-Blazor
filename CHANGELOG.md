# Changelog

本项目所有显著变更均记录于此。
All notable changes to this project are documented here.

格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.0.0/)，版本号遵循 [Semantic Versioning](https://semver.org/lang/zh-CN/)。

---

## [Unreleased]

## [1.1.11] - 2026-12-13

### 修复 / Fixed
- 联机输入改由浏览器直接发送到 Hub：移除每个输入经过 Blazor 电路与两次 JS 互操作的额外往返，修复“延迟显示 20ms 但实际手感 100ms+”的联机不跟手（单机路径不变）
- `EnsureConnectedAsync` 热路径：已连接且用户未变时不再重复签发票据/走 JS；未连接时直接丢弃输入，避免阻塞和票据开销
- 玩家列表中的延迟数字标注为“网络 RTT”，说明其不含输入与画面渲染延迟

### 测试 / Testing
- 测试总数保持 725 通过；本地实测联机输入由 `emulatorInput.js` 的 push 循环直接调用 `multiplayerClient.sendInput`，不再经过 Blazor 电路

## [1.1.10] - 2026-12-13

### 新增 / Added
- 审计范围扩展：用户登录/切换/创建/PIN 变更/角色变更/删除、ROM 上传/改名/删除、单机 ROM 加载/会话起止/暂停/恢复/复位、存档保存/加载/删除、配置保存/恢复默认、房间升/降观战/槽位重分配/存档下载、限速与房间命令失败、联机身份校验失败、系统启动/关闭
- 审计页新增「类别」过滤（user/room/game/save/rom/security/system），可组合事件、操作者、房间、ROM、结果查询
- 更新 `Doc/日志与审计设计.md` 的已实现事件清单

### 测试 / Testing
- 新增 UserService 审计事件与审计类别过滤测试；测试总数 722 → 725

## [1.1.9] - 2026-12-13

### 修复 / Fixed
- 修复“审计日志”导航项被误嵌入“日志查看”的 `<li>` 导致换行、高度异常与标题不在同一排
- 审计日志页补充“自 v1.1.8 起记录、历史操作请查看「日志查看」”的说明与空结果提示

## [1.1.8] - 2026-12-13

### 新增 / Added
- 新增审计日志（`AuditEvents` 表 + `IAuditLogger` + `/admin/audit` 页面）：记录房间创建/加入/重连/加入失败/离开/踢人/断线/房主迁移/开始/暂停/恢复/复位/换卡/存档加载/销毁与联机连接，包含操作者、角色、房间名、ROM 名等人类可读字段
- 审计页支持按事件类型、操作者、房间、ROM、结果、时间范围、关键词过滤，展开查看 Participant/Slot/Connection/TraceId/Detail
- 新增 `Doc/日志与审计设计.md`

### 测试 / Testing
- 新增 `AuditLogStore`/`AuditQueryService` 与 RoomService 审计事件测试；测试总数 710 → 722

## [1.1.7] - 2026-12-13

### 修复 / Fixed
- 联机非房主底部控制栏不显示“按键方案”按钮：该按钮是本地按键配置入口，已移出房主专属条件，房主/访客均可用
- 修复断线参与者仍占槽位时 `JoinRoom` 抛 `Sequence contains no matching element`：满员判定与槽位占用口径统一，槽位耗尽返回“房间已满”，并补充断线占位/重连回归测试

### 测试 / Testing
- 新增 3 项 RoomService 回归测试（断线占位满员、有效令牌重连、无效令牌满员）；测试总数 707 → 710

## [1.1.6] - 2026-12-13

### 修复 / Fixed
- 模拟器音量在页面切换或刷新后回到 100%：浏览器 `localStorage` 持久化主音量，初始化时恢复滑块与 `AudioService.MasterVolume` 会话镜像
- 速度倍率滑块在导航返回后显示 1x、但实际仍在倍速：初始化时从 `INESHostService.SpeedMultiplier` 还原
- 画面缩放与存档槽位在导航返回后重置：新增 Scoped `EmulatorUiState` 保存缩放，存档槽位按 ROM 记忆

### 界面与可访问性 / UI & A11y
- 修复页脚遮挡长页面、关于页特性列表中文断行、ROM 列表标签字号过小、Library 标签移动端裁切
- `lang=zh-CN`、skip link、全局 `focus-visible`、`aria-expanded`/Toast `role`/对话框 `aria-modal` + 焦点 + Esc、canvas/图标/表单 `aria-label`、对比度提升、错误提示中文化
- Lobby 创建/加入防重复提交；恢复默认/删除方案/删除存档二次确认；safe-area 适配；抽屉/确认框锁定背景滚动；模拟器页不再拦截 Tab；Library “最近”计数修正

### 清理 / Chores
- 删除未接入任何页面的 `AudioConfigPanel.razor` / `VideoConfigPanel.razor` 死组件

### 测试 / Testing
- 新增 `EmulatorUiState`（缩放、按 ROM 槽位）与 `AudioService` 主音量会话镜像测试；测试总数 687 → 707

## [1.1.5] - 2026-12-13

### 性能 / Performance
- 联机客户端视频帧改为按 `requestAnimationFrame` 合并（只渲染最新帧），避免弱网/慢设备下 WebSocket 消息在 JS 队列累积导致延迟持续增长
- 单机每帧画面与音频合并为一次 JS 互操作（`renderNesRleWithAudio`），消除高 RTT 下每帧两次电路往返对有效帧率的限制

### 修复 / Fixed
- 业务 Hub 单客户端并行调用上限由 1 调整为 2：8MiB 存档上传/读档期间 `SendInput`/`Ping` 不再排队冻结（全局默认与 Blazor 电路仍为 1）

### 运维 / Operations
- 生产 nginx 启用 gzip（`gzip_proxied any` + `gzip_types`）：首页 209KB → 24KB、`app.css` 121KB → 22KB、`signalr.min.js` 48KB → 14KB

## [1.1.4] - 2026-12-12

### 性能 / Performance
- 单机/联机帧循环不再每帧转换 RGBA：仅截图、存档缩略图与 `RequestFrame` 按需转换，消除约 13.8MB/s 无用写带宽与每帧 57,344 次调色板查表
- RLE 编码复用 57KB 调色板索引缓冲并改用 `ArrayPool` 工作缓冲，去掉每帧 `MemoryStream` 与 `ToArray` 拷贝（约 3.4MB/s 分配）
- 前端自定义脚本改用静态资源指纹路径，获得 immutable 长缓存，避免重复下载/校验

### 修复 / Fixed
- `GetFramePixels` 按需转换与 `Dispose` 的竞态：先快照缓冲引用再进入锁，避免 `fixed(空数组)` 写入空指针

### 测试 / Testing
- 补充 RoomService 命令测试（建房/加入/开始游戏/房主权限/暂停恢复幂等）、NESInstanceManager 注册表测试与输入转换器测试；测试总数 615 → 686

## [1.1.3] - 2026-12-12

### 修复 / Fixed
- 移动端访问 `/` 与 `/emulator` 返回 HTTP 500：SSR 预渲染阶段调用 JS 互操作只捕获 `JSException`，实际异常为 `InvalidOperationException`
- 联机大厅加入房间失败时 `Toast` 为 null 触发 `NullReferenceException`，导致电路崩溃并反复重试（布局在首帧后主动推送级联值 + 调用处判空）
- 联机房间重复暂停/恢复不再报「游戏当前未暂停」，改为幂等
- 缺失可选存档 `TurboFile.vtf` 时不再记录 Error 级日志

## [1.1.2] - 2026-11-29

### 修复 / Fixed
- 发布 Target 参数引用错误：`PublishUrl`/`PublishDir` 以反斜杠结尾时 `\"` 被当作转义引号，导致 VS 一键发布报 `No publish output found`（改用 `-Command "& '脚本' ..."` 形式）

## [1.1.1] - 2026-11-29

### 修复 / Fixed
- 部署脚本可能选中过期 `..\Publish` 导致发布旧版本；`dotnet publish -p:YXSDeployWhatIf=true` 预检可能触发真实部署（现改为跳过部署 Target，预检改用脚本直调）

## [1.1.0] - 2026-11-29

### 安全 / Security
- 增强输入校验与安全性防护，提升系统健壮性
- SRAM 存档隔离、FDS BIOS 大小写兼容（Linux）、Cookie 签名安全重构

### 新增 / Added
- 关于页左右双列布局（≤960px 单列），展示应用版本与精确到秒的构建时间
- VS 2026 一键发布到 Linux 服务器：`DeployToServer` 发布配置 + SSH 部署脚本（保留 `data/`、健康检查、自动回滚）
- 后台权限与管理系统（用户/ROM/日志管理页面）
- ROM 管理增强：浏览器上传、SHA-256 去重、使用计数追踪、PendingDelete 机制
- 日志系统：Serilog + SQLite 结构化存储、分级保留、自动备份、健康检查
- ROM 元数据/收藏/历史切换至 SQLite 存储
- 多按键方案系统 v2.0（命名方案 + 端口分配 P1~P4）
- NES ROM 自动扫描与去重导入

### 变更 / Changed
- 引入 Git 分支模型（master / develop / feature / test / release / hotfix）与提交信息规范，提交由本地钩子与 CI 校验
- 版本号统一由 `Directory.Build.props` 管理（「关于」页与页脚同源），每次发布必须递增
- 移除 ROM 源路径与 FSW 机制
- 统一通知弹窗样式（NES CRT 风格 NotificationToast + ConfirmDialog）
- 移除聊天室功能
- 联机画面传输切换为 RLE16 无损格式（替代 JPEG）
- 模拟器主页面重构：单机/联机统一为 Emulator.razor + 桌面/移动布局分离
- 用户系统重构：多设备隔离、PBKDF2 PIN 认证、Cookie 自动登录
- 联机房间 Actor 架构重构（命令队列串行化）
- 移动端虚拟手柄与双模式布局（竖屏/横屏）
- 联机房间存档改为直接使用房主存档：房主可存档/读档/删除，其他成员只读浏览；移除房间私有存档与关闭迁移

### 移除 / Removed
- 删除 `CLAUDE.md` 项目指引文件
- 移除未实现的 `/health/live`、`/health/ready` 设计章节（`运维与可观测性设计` §7、`测试与验收策略` §17.1）及相应文档引用

### 修复 / Fixed
- 提升模拟器准确性：PPU 裁剪、ISB 指令周期、NTSC 奇帧、APU PAL 支持等 18 项 C++ 移植缺陷
- Mapper016 EEPROM 初始化修复（Datach 系列 ROM）
- 联机断线重连：SessionStorage 持久化、120s 宽限期、房主恢复
- 存档数据完整性：PPU 内部状态序列化、原子文件写入
- ROM 切换时的使用计数泄漏
- Blazor Server LogContext.PushProperty 异步上下文不可靠问题
- ROM 列表（单机与联机）在进入页面、切换 ROM、切换标签后自动滚动到当前选中项
- Hub 集成测试随机端口冲突导致的偶发失败（改用系统分配端口）

### 测试 / Testing
- xUnit 测试套件扩展至 615 项
- Hub 集成测试（Kestrel 最小宿主）
- Fake 服务体系（FakeSupporter/FakeNesHostService/FakeRoomService 等）
- ManualTimeProvider + CountingSignal 测试基础设施

---

## 格式说明

- **新增 / Added** — 新功能
- **变更 / Changed** — 现有功能的变更
- **修复 / Fixed** — Bug 修复
- **安全 / Security** — 安全相关改进
- **测试 / Testing** — 测试覆盖增强
