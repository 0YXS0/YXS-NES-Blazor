# YXS-NES-Blazor Web 交互与页面设计

> 文档版本：v2.4（2026-11-29）
> 文档职责：页面布局、桌面/移动差异、移动端功能与浏览器交互架构
> 实现项目：`YXS-NES-Blazor.Web`

## 1. Web 层职责

Web 层负责：

- Razor 路由、页面状态和组件组合；
- 当前 Blazor Circuit 拥有的页面生命周期；
- 桌面、移动竖屏和移动横屏布局；
- Canvas、WebAudio、键盘、Gamepad、Pointer、全屏和方向检测；
- 将用户动作转换为 Server 服务调用或浏览器 Hub 命令。

Web 层不负责文件路径、联机授权、房间状态权威或 NES Core 生命周期。桌面端和移动端共享业务状态与领域能力，差异仅存在于呈现、操作入口和浏览器能力适配。

## 2. 客户端架构

```text
MainLayout
  ├─ NavMenu / NavUserButton / ReconnectModal
  └─ Route Page
      ├─ 普通页面：同一 Razor DOM + 响应式 CSS
      └─ Emulator
          └─ EmulatorPageBase（共享状态、服务、模式、生命周期）
              ├─ EmulatorDesktopLayout（常驻三栏）
              └─ EmulatorMobileLayout（竖屏/横屏 + 抽屉）

Browser JavaScript
  ├─ emulatorInput.js：键盘、Gamepad、Pointer 和输入心跳
  ├─ emulatorCanvas.js：RLE16/RGBA、ResizeObserver 和截图
  ├─ emulatorAudio.js / AudioWorklet：音频
  ├─ mobileOrientation.js：设备与方向
  ├─ fullscreen.js：全屏
  └─ multiplayerClient.js：联机 HubConnection、重连和媒体
```

普通页面通过 CSS 改变排版；模拟器为了保证触控游戏体验，使用独立桌面/移动 Razor 布局，但复用 LeftPanel、RightPanel、NESCanvas、存档、玩家和聊天组件。

## 3. 设备分类与响应式规则

### 3.1 当前实现

当前存在三套独立规则：

| 范围 | 当前规则 | 作用 |
|---|---|---|
| Emulator Razor 布局 | SSR User-Agent；随后尝试 `maxTouchPoints > 0` 或移动 UA | 选择 DesktopLayout 或 MobileLayout |
| 移动专属 CSS | `(max-width: 768px), (pointer: coarse)` | 加载 `app.mobile.css` |
| 普通页面响应式 | 多数使用 `max-width: 768px`；导航折叠使用 Bootstrap `lg` 约 992px | 工具栏、网格、标签和导航排版 |

SSR 的 UA 预判用于减少桌面布局闪现。`isMobileDevice()` 不以窗口宽度为主，因此横屏手机仍保持移动布局；触屏笔记本也可能被归类为移动设备。

### 3.2 当前不一致

- 触屏笔记本可能选择 MobileLayout，但若主指针不是 coarse 且宽度大于 768px，移动 CSS 不一定加载。
- 769–991px 的设备可能显示折叠导航，但普通页面仍使用桌面排版。
- JS 触屏补充检测发生在组件首次渲染前，JS 不可用时只保留 UA 结果，未在 OnAfterRender 中再次确认。
- “移动设备”与“小视口”是不同概念，当前用布尔 `_isMobile` 无法表达手机、平板、触屏电脑和窄桌面窗口。

### 3.3 目标设计

统一为 `DeviceProfile`：

```text
InputMode: FinePointer | CoarsePointer | Hybrid
Viewport: Compact | Medium | Wide
Orientation: Portrait | Landscape
DisplayMode: Embedded | Fullscreen
Activity: Foreground | Background | Frozen
```

- Razor 只根据稳定 DeviceProfile 选择模拟器布局；
- CSS 与 Razor 使用相同 compact/medium 边界；
- UA 只用于 SSR 初值，交互渲染后用 `matchMedia` 和能力检测校正；
- 可用空间以 `visualViewport`、安全区和全屏元素实测值为准，不以设备型号或物理分辨率推断；
- 设备配置变化只重排 UI，不重建 NESRunner 或联机会话。

## 4. 路由与页面职责

| 页面 | 路由 | 当前职责 |
|---|---|---|
| Home | `/` | ROM 上传、游戏库入口、房间号和最近游戏 |
| Emulator | `/emulator?rom={romId}`、`/emulator?room={roomId}` | 单机/联机统一模拟器 |
| RomLibrary | `/library` | ROM 搜索、筛选、上传、收藏、删除和启动 |
| Lobby | `/lobby` | 房间列表、筛选、创建、密码加入和快速加入 |
| Room | `/room/{roomId}` | 兼容重定向到 Emulator |
| Settings | `/settings` | 图像、声音、模拟器、控制器和用户设置 |
| About | `/about` | 项目、技术栈和许可证 |
| Error/NotFound | `/Error`、`/not-found` | 异常和状态码目标页 |

没有移动端专用路由。路由参数只表达导航意图，不作为文件路径或权限依据。

## 5. 全局布局差异

| 项目 | 桌面端 | 移动端 |
|---|---|---|
| 导航 | 品牌、全部菜单和用户按钮横向常驻 | 汉堡按钮展开折叠菜单，显示背景遮罩，选择菜单后关闭 |
| 主内容 | 宽视口和多列布局 | 页面左右内边距缩小，内容改为单列或换行 |
| 用户入口 | 导航右侧紧凑按钮 | 折叠菜单内占满一行 |
| 页脚 | 页面底部显示 | 当前仍显示，会占用模拟器可用高度 |
| 弹窗 | 固定最大宽度居中 | 接近全宽、最大高度 90vh、内部滚动 |
| 错误重连 | ReconnectModal | 同一组件，尺寸由响应式样式收缩 |

移动导航遮罩通过 Blazor `@onclick` 关闭，不依赖 Bootstrap JavaScript。

## 6. 各页面桌面端与移动端差异

### 6.1 首页

| 桌面端 | 移动端 | 功能差异 |
|---|---|---|
| Hero 下方两张卡片并排 | 两张卡片改为单列 | 功能相同 |
| 支持鼠标拖拽和文件选择 | 主要使用系统文件选择器；仍显示拖拽文案 | 移动端拖拽不是主要入口 |
| 最近游戏横向卡片区域 | 卡片按窄宽度换行/滚动 | 点击启动功能相同 |

### 6.2 游戏库

| 桌面端 | 移动端 | 功能差异 |
|---|---|---|
| 搜索、排序、视图、上传在一行 | 搜索占整行，其余控件换行 | 功能相同 |
| 网格卡片较宽，操作按钮悬停出现 | 150px/140px 自适应网格，收藏/删除按钮常显 | 移动端没有 hover，改为常显 |
| 页脚统计与分页横向排列 | 页脚纵向，分页换行居中 | 功能相同 |
| 网格/列表都可切换 | 保留切换，列表元数据字号缩小 | 功能相同 |

### 6.3 联机大厅

| 桌面端 | 移动端 | 功能差异 |
|---|---|---|
| 搜索、状态筛选、创建按钮同一行 | 搜索占整行，筛选和创建换行 | 功能相同 |
| 房间卡单行显示游戏、标签、人数、延迟、时间、加入 | 卡片换行，游戏信息占满一行 | 信息相同但阅读顺序改变 |
| 创建房间表单双列 | 人数和游戏选择改为纵向 | 功能相同 |
| 房间号、加入和快速加入横排 | 允许换行，房间号输入缩窄 | 功能相同 |

### 6.4 设置

| 桌面端 | 移动端 | 功能差异 |
|---|---|---|
| 左侧竖向标签，右侧固定内容区 | 顶部水平等宽标签，内容随页面自然滚动 | 功能相同 |
| 双列字段和横向单选 | 单列字段和纵向单选 | 功能相同 |
| 内容区可独立滚动 | 取消固定最大高度，避免嵌套滚动 | 更适合触控滚动 |
| 完整标签文字 | 字号缩小并允许省略 | 小屏可能需要依赖图标/title 识别 |

### 6.5 关于、错误与用户弹窗

- About 桌面端为左右双列（左：项目介绍，右：技术栈），≤960px 改为单列；并在标题区显示应用版本与精确到秒的构建时间。
- Error/NotFound 保留相同行为，仅缩小数字、文字和按钮。
- UserSelector 接近全宽、最大 90vh，列表和表单缩小内边距；功能与桌面相同。

## 7. 模拟器共享状态

`EmulatorPageBase` 是两端唯一业务状态源，持有：

- EmulatorMode、ROM、房间、玩家、聊天和房主状态；
- 当前帧、FPS、暂停、速度、缩放和比例；
- 存档槽位及左右面板开关；
- 单机后台服务、联机事件、JS 引用和 Dispose 流程。

布局组件只读取 Base 状态并调用 Base 行为。旋转和桌面/移动重排不得创建第二份 Runner、重新加入房间或复制存档状态。

## 8. 桌面模拟器布局

```text
emulator-shell desktop
  ├─ emulator-upper
  │   ├─ LeftPanel
  │   ├─ canvas-wrapper
  │   │   ├─ NESCanvas / placeholder
  │   │   └─ FpsOverlay
  │   └─ RightPanel
  └─ emulator-lower
      └─ ControlBar
```

### 8.1 左右面板

- 单机：左侧 ROM 列表，右侧 10 槽位存档管理。
- 联机：左侧房间信息、离开按钮和 ROM 列表；右侧玩家/聊天标签。
- 面板常驻，切换 ROM、槽位、玩家或聊天不遮挡 Canvas。
- 联机非房主的 ROM 列表只读。
- ROM 列表在进入页面、切换 ROM、切换标签或搜索后，自动把当前选中项滚动到可视区中部；移动端在抽屉打开时完成定位。

### 8.2 完整控制栏

桌面端提供：

- 房主/单机：播放暂停、软复位、硬复位、0.5x–4x 速度；
- 所有用户：1x–4x/适应缩放、8:7/4:3 比例、全屏、截图；
- 单机：ROM 名称、Mapper 和区域信息。

联机非房主隐藏模拟器控制和速度，但仍可调整本地缩放、比例、全屏和截图。

## 9. 移动模拟器竖屏布局

```text
mobile portrait
  ├─ mobile-status-bar
  │   ├─ 游戏名/房间人数
  │   └─ 左抽屉按钮
  ├─ mobile-canvas-area
  │   ├─ NESCanvas / placeholder
  │   ├─ FpsOverlay
  │   └─ VirtualGamepad(portrait，ROM 已加载时)
  └─ ControlBarMobile（ROM 已加载时）
```

### 9.1 状态栏

- 显示游戏名；无 ROM 时显示“NES 模拟器”。
- 联机时显示 `_players.Count/4`，当前未使用房间 MaxPlayers。
- 📋 打开左抽屉；联机时左抽屉实际同时包含房间信息和 ROM，按钮标题仍写“ROM 列表”。

### 9.2 虚拟手柄

竖屏手柄覆盖在 Canvas 上：左下 D-Pad、右下 A/B、底部中间 Select/Start。只有 ROM 已加载时渲染，支持多指组合。

### 9.3 精简控制栏

当前包含：播放/暂停、左抽屉、右抽屉、截图、全屏。其中播放和全屏只在 `IsHost` 时显示。

移动端没有软/硬复位、速度、缩放和比例入口，也不显示 Mapper/区域信息。这不是领域能力缺失，而是当前移动控制栏没有暴露。

## 10. 移动模拟器横屏布局

```text
mobile landscape
  ├─ landscape-game-area
  │   ├─ 22% D-Pad
  │   ├─ 56% Canvas / placeholder
  │   └─ 22% A/B
  └─ landscape-float-bar（ROM 已加载时）
      ├─ Select / Start
      └─ ControlBarMobile
```

- 左右手柄分区适合双拇指操作，不在 Canvas 上叠加方向键和 A/B。
- 底部浮动条只在 ROM 已加载时出现。
- 横屏没有竖屏状态栏。
- 方向改变后关闭两个抽屉，Canvas 的 ResizeObserver 重新适配容器。

当前无 ROM 的横屏页面只有“浏览游戏库”链接，没有可打开左抽屉的按钮；联机等待开始时也无法从横屏页面打开玩家/聊天或离开房间。这是当前布局缺口，不是目标行为。

## 11. 模拟器功能差异矩阵

| 功能 | 桌面端 | 移动竖屏 | 移动横屏 | 当前说明 |
|---|---|---|---|---|
| ROM/房间左面板 | 常驻 | 左抽屉 | ROM 加载后由控制栏打开 | 横屏无 ROM 时不可达 |
| 存档或玩家/聊天 | 常驻 | 右抽屉 | ROM 加载后由控制栏打开 | 未加载时不可达 |
| 键盘 | 支持 | 脚本仍支持 | 脚本仍支持 | 移动端不是主要输入 |
| Gamepad | 支持 | 支持 | 支持 | 50ms 轮询 |
| 虚拟手柄 | 无 | 完整覆盖式 | 左右分体式 | Pointer 多指 |
| 播放/暂停 | 单机/Host | 单机/Host | 单机/Host | 功能一致 |
| 软/硬复位 | 单机/Host | 无入口 | 无入口 | 移动端功能缺口 |
| 速度 | 单机/Host | 无入口 | 无入口 | 移动端功能缺口 |
| 缩放/比例 | 所有用户 | 无入口 | 无入口 | 移动端依赖当前值和自动适应 |
| 截图 | 所有用户 | 所有用户 | 所有用户 | 联机从 Canvas 截图 |
| 全屏 | 所有用户 | 仅单机/Host | 仅单机/Host | 移动非房主缺失 |
| FPS | 配置开启显示 | 同左 | 同左 | 共享状态 |
| ROM 元信息 | 单机控制栏 | 不显示 | 不显示 | 信息密度差异 |
| 离开房间 | 左面板常驻 | 左抽屉 | 左抽屉 | 横屏等待阶段不可达 |

## 12. 单机与联机的移动端差异

### 12.1 单机

- 左抽屉选择 ROM，右抽屉管理 10 个存档槽位。
- 页面启动 FrameTimer、AudioLoop 和 AutoSave。
- 截图统一使用 Canvas toBlob。
- 切出页面暂停 Runner，返回时恢复最后一帧。

### 12.2 联机

- 左抽屉显示房间状态、离开按钮和房主可选 ROM；Guest 只读。
- 右抽屉显示玩家和聊天，而不是存档面板。
- 媒体由浏览器 HubConnection 直接消费 RLE16/PCM。
- 输入当前仍通过 OnInputChange/Circuit 再回到浏览器 HubConnection。
- 被踢、房间关闭或令牌失败后清理 UI 并返回大厅。

ControlBarMobile 的 📋/💾 标题没有随联机模式改成“房间”和“玩家/聊天”，属于可用性缺口。

## 13. 移动抽屉架构

`MobileDrawer` 支持 left、right、bottom，当前模拟器只使用左右两种：

- fixed 定位，顶部避开 52px 全局导航；
- 左宽 260px，右宽 280px；
- transform + visibility 动画；
- 内容独立纵向滚动；
- 打开时渲染全屏遮罩，点击或在遮罩按 Escape 关闭；
- Base 保证左右抽屉互斥，旋转时全部关闭。

当前没有焦点陷阱、dialog/drawer ARIA 语义、显式关闭按钮或打开后焦点迁移。遮罩虽可聚焦，但键盘和读屏体验尚未完整。

## 14. 移动输入架构

### 14.1 当前链路

虚拟手柄按钮只输出 `data-nes-button`。`emulatorInput.js` 使用 document 级 Pointer 事件委托：

```text
pointerdown/up/cancel/lostcapture
  → activePointers(pointerId)
  → currentFlags 位图
  → requestAnimationFrame 检查变化
  → 变化立即发送 + 50ms 心跳
  → .NET OnInputChange
  → 单机 NESHost / 联机 Hub 客户端
```

Pointer Capture 保证手指滑出按钮后仍能收到释放事件；多指通过 pointerId Map 合并。pointerdown 在真实用户手势中调用 `tryResumeAudioSync`，用于满足 iOS/Android AudioContext 启动限制。

### 14.2 当前清理缺口

- Emulator Dispose 只停止输入推送和 Gamepad 轮询，没有调用 `stopVirtualGamepad`。
- `currentFlags`、activePointers 和 pressed 样式在页面销毁时未统一清零。
- `initNesInput` 每次进入页面都会增加 keydown/keyup 监听，没有 AbortController 或只绑定一次保护。
- window blur、document visibilitychange 和页面导航没有统一的“发送零状态”流程。

目标是提供单一 `InputSession.start/updateRef/clear/stop`，任何失焦、隐藏、旋转、抽屉操作、离开页面、Circuit 断开或 Hub 断开都先同步零状态，再释放监听器。

## 15. 移动画面、音频、全屏与视口

### 15.1 Canvas

NESCanvas 逻辑分辨率为 256×224。适应模式使用 ResizeObserver 计算容器可用宽高并保持比例；方向切换依赖容器 resize 触发重新计算。

竖屏 Canvas 与虚拟手柄共享区域；横屏 Canvas 占 56% 宽度。固定倍率选项虽然保存在共享状态中，但移动端没有直接切换入口。

### 15.2 音频

- 单机：AudioLoopService → JS → AudioWorklet；
- 联机：multiplayerClient.js 直接将 PCM 推入 WebAudio；
- 首次按键/触控同步尝试恢复 AudioContext；
- AudioWorklet 不可用时回退 ScriptProcessor。

### 15.3 视口问题

当前全局 `.app-shell` 使用 `height: 100vh`，移动模拟器使用 `height: 100%`；未使用 `100dvh/100svh` 和 `env(safe-area-inset-*)`。地址栏伸缩、刘海、圆角和底部 Home Indicator 可能压缩或遮挡控制区。

目标移动壳使用动态视口单位和安全区内边距，并在 fullscreen、orientationchange、visualViewport.resize 后统一重新测量 Canvas。

### 15.4 当前全屏实现

`fullscreen.js` 当前只封装 request/exit/is/toggle，页面调用 `toggleFullscreen("emulator-canvas-area")`，没有监听 `fullscreenchange`，也没有在 Razor 状态中记录全屏状态。

当前行为存在以下问题：

- `document.fullscreenElement` 才是浏览器权威状态，但页面不能感知用户按系统返回键或浏览器手势退出；
- 竖屏全屏元素包含 Canvas 和覆盖式虚拟手柄，但不包含状态栏和底部 ControlBarMobile；
- 横屏全屏元素只有中间 Canvas 区，左右 D-Pad/A/B 与底部浮动条会被排除在全屏树之外；
- 全屏进入/退出后的方向、可用高度、安全区和 Canvas 尺寸没有统一重算；
- 请求拒绝、API 不支持或 iOS 浏览器限制只写 Console，没有可恢复的 UI 提示。

### 15.5 目标全屏状态

全屏是独立显示状态，不等同于横屏：

```text
DisplayMode = Embedded | Fullscreen
Orientation = Portrait | Landscape
LayoutDensity = Standard | Compact | Critical
```

规则：

1. 移动端请求全屏的目标元素是整个 `emulator-shell mobile`，保证 Canvas、虚拟手柄、退出入口和必要控制处于同一全屏树；桌面端可继续使用画面区全屏。
2. 使用 `fullscreenchange` 统一更新 DisplayMode；系统手势退出、页面导航和请求失败都走同一状态收敛流程。
3. 进入或退出全屏前先清零当前输入并关闭抽屉；DOM 稳定后重新测量视口、计算布局并恢复输入监听。
4. 全屏只影响当前浏览器呈现，Host、Guest、Spectator 都有权限使用；不能复用房主领域权限判断。
5. 全屏中始终保留可触达的退出按钮。工具栏可在无操作后自动收起，但首次触控或点击空白区域应恢复。
6. 不强制依赖 Screen Orientation Lock。若浏览器支持，只能在用户手势后的全屏状态中选择性锁定，并在退出全屏时释放；不支持时使用实际方向布局。
7. 全屏请求被拒绝时保持 Embedded 状态、展示非阻断提示，不改变模拟器或房间状态。

## 16. 方向、全屏与空间不足处理

`mobileOrientation.js` 以 `innerWidth > innerHeight` 判断方向，优先监听 Screen Orientation change，并以 resize 兜底，200ms 防抖。EmulatorMobileLayout 保存 DotNetObjectReference，并在 Dispose 时停止监听。

当前组件尝试在 OnInitializedAsync 调用 JS 获取初始方向；JS 不可用时默认 portrait，OnAfterRender 只注册监听而不重新读取当前方向。因此直接以横屏进入时可能先保持竖屏，直到收到 resize/orientation 事件。

目标是在首次交互渲染后执行“读取当前方向 + 注册监听”的原子初始化，并用实例级清理句柄代替全局清理数组。

### 16.1 布局输入

布局计算统一使用以下实测值：

- `visualViewport.width/height`，不可用时回退 `document.documentElement.clientWidth/clientHeight`；
- `env(safe-area-inset-top/right/bottom/left)`；
- 当前 DisplayMode 和 Orientation；
- 主输入能力、浏览器缩放和软键盘占用；
- Canvas 固有比例 256:224、最小触控目标 44×44 CSS px。

最终派生 `LayoutProfile`，避免在 Razor 中散落设备型号判断：

| Profile | 适用条件 | 布局策略 |
|---|---|---|
| PortraitStandard | 竖屏且高度充足 | 状态栏、Canvas、完整虚拟手柄、精简控制栏顺序排列 |
| PortraitCompact | 竖屏短屏、分屏或软键盘占用 | 隐藏次要元信息，缩小间距，二级控制收入“更多”抽屉 |
| LandscapeStandard | 横屏且左右触控区满足最小尺寸 | D-Pad / Canvas / A-B 三分区，底部浮动条 |
| LandscapeCompact | 横屏高度或宽度不足 | Canvas 优先，按键允许部分覆盖画面安全边缘，Select/Start 与工具栏合并为可展开浮层 |
| FullscreenPortrait | 全屏竖屏 | 使用全部安全区，保留覆盖式手柄和自动隐藏工具栏 |
| FullscreenLandscape | 全屏横屏 | 整个游戏壳全屏，左右手柄和退出入口不得被裁出 |
| Critical | 任意方向均无法满足最小触控目标 | 停止接收游戏输入并提示旋转设备、退出全屏或关闭分屏 |

### 16.2 空间降级顺序

空间不足时必须按固定优先级降级，不能简单缩放全部控件：

1. 先扣除安全区和软键盘占用，保证退出全屏、断线提示等系统级操作可达。
2. 保证 D-Pad、A/B、Select/Start 的最小触控尺寸和互不遮挡。
3. Canvas 保持比例缩小，允许留黑边，不拉伸或裁剪游戏画面。
4. 隐藏游戏名、FPS、房间人数等次要信息。
5. 缩小间距和装饰边框，将截图、抽屉、复位、速度、比例等收入单个“更多”入口。
6. 横屏仍不足时切换为边缘覆盖式手柄；覆盖区域不得遮挡退出全屏和连接状态。
7. 仍无法满足 44×44 CSS px 触控目标时进入 Critical，不再继续缩小按键，显示明确恢复选项。

布局变化期间必须先清零 Pointer 状态。连续 resize/orientation/fullscreenchange 使用一次调度合并，布局稳定后只执行一次 Canvas 重测和 UI 刷新。

## 17. 全局页面生命周期与连接状态

刷新、断线、后台和异常不是 Emulator 专属问题，所有路由页面都受统一浏览器会话协调器管理。目标状态模型：

```text
PageActivity: Foreground | Background | Frozen
BrowserNetwork: Online | Offline
CircuitState: Connected | Reconnecting | Failed
HubState: NotUsed | Connected | Reconnecting | Failed
DisplayMode: Embedded | Fullscreen
FaultState: Healthy | RecoverableError | FatalError
```

各维度独立。例如 Circuit 可以重连而联机 Hub 仍正常；浏览器 online 也不代表服务器可达。UI 不能只用一个 `IsConnected` 布尔值表达全部状态。

### 17.1 任意页面事件矩阵

| 事件 | 普通页面 | 模拟器页面 | 恢复规则 |
|---|---|---|---|
| Blazor 内部导航 | 取消当前页面任务、释放订阅，URL 表达可恢复筛选 | 清零输入；单机暂停；联机只取消 UI 订阅，不伪造离房 | 新页面从服务端权威数据初始化 |
| 浏览器刷新/直接打开 URL | 新 Circuit，重新读取 Cookie 和持久数据 | 全屏自动结束；单机 Scoped Runner 丢失，只能按 URL 重新加载 ROM；联机以 sessionStorage 令牌在宽限期内恢复 | 不依赖 beforeunload 完成关键写入 |
| Circuit 短暂断线 | 全局模态遮罩，禁用写操作，保留表单草稿 | 立即清零输入并暂停本地交互；联机 Hub 状态单独显示 | Circuit 恢复后重建 .NET 引用并刷新页面数据 |
| Circuit 恢复失败/被拒绝 | 提供重试和刷新；刷新前提示未提交内容 | 清零输入、停止本地媒体；联机令牌仍可用于新页面恢复 | 新 Circuit 重新初始化，不重放旧命令 |
| 联机 Hub 断线 | Lobby/房间相关操作只读并显示状态 | 不影响 Circuit 页面本身；清零联机输入并停止媒体消费 | 自动重连后用轮换令牌重新 Join，并重新拉取房间快照 |
| 浏览器进入后台/冻结 | 暂停非必要动画、定时刷新和预加载 | 清零输入、挂起音频；单机以 Background 原因自动暂停；联机不暂停房间，只停止本客户端输入和渲染 | 回前台先重新测量视口和连接，再由用户手势恢复音频/游戏 |
| offline/online | offline 时禁止提交；online 只触发可达性检查 | offline 时清零输入；online 后等待 Circuit/Hub 各自确认 | 不因 online 事件直接宣告已连接 |
| 可恢复异常 | 保留页面壳，局部 ErrorBoundary/Toast 展示重试 | 停止失败的子管线，不影响其他房间/页面能力 | 只重试幂等读取；写命令先查询权威状态 |
| 未处理异常 | 全局错误边界记录关联 ID，提供返回首页/刷新 | 清零输入、挂起音频并退出全屏 | 不自动重放存档、删除、创建房间等非幂等操作 |

### 17.2 状态保存边界

- URL 保存页面身份、ROM/RoomId、筛选和可分享的只读状态。
- 服务端文件保存用户、配置、收藏、存档和 ROM，不用浏览器事件保证最终落盘。
- sessionStorage 只保存标签页级联机 ParticipantId/重连令牌，不保存密码和长期身份。
- 表单草稿、滚动位置、抽屉和全屏属于易失 UI 状态；刷新后默认重置，重要表单应在刷新前提示。
- 所有写命令携带操作 ID 或支持查询结果；连接恢复后禁止盲目重发未知结果的写请求。

### 17.3 当前全局缺口

当前只有 Blazor ReconnectModal、`blazor-error-ui` 和联机 Hub 自动重连，尚无统一 PageActivity/Network/Fault 协调器。ReconnectModal 在重连失败后会等页面重新可见再重试，但普通页面没有统一禁用提交、恢复后刷新权威数据或保护表单草稿的契约。

## 18. 模拟器生命周期与恢复

首次交互渲染：

1. 单机订阅帧/音频并启动 FrameTimer、AudioLoop、AutoSave；联机初始化浏览器 Hub 会话。
2. 初始化输入引用、键位映射、输入心跳、Gamepad 和虚拟手柄。
3. 独立初始化音频，失败不阻断输入和画面。
4. ROM 已加载时让 Canvas 进入可渲染状态。

Dispose：

- 单机暂停 Runner，并停止三个后台服务；
- 联机取消 UI 事件订阅，不伪造主动离房；
- 停止输入推送和 Gamepad 轮询；
- 释放 .NET 对象引用和方向监听。

Blazor Circuit 重连通过静态弱引用取得新的输入对象引用；联机 Hub 连接使用独立重连令牌。移动端必须分别展示 Circuit 与 Hub 状态，不能把页面可操作等同于媒体连接已恢复。

补充规则：

- `PauseReason` 区分 User、Background、CircuitLost、Fault，恢复时只能撤销系统自动添加的原因，不能覆盖用户主动暂停。
- 后台或断线时先同步零输入，再挂起音频/渲染；处理顺序不能反转。
- 联机页面回前台不得自动执行房间 Pause/Resume；只恢复本地媒体和输入资格。
- Circuit 恢复后必须更新所有 JS 持有的 DotNetObjectReference，旧引用调用失败应静默丢弃并重新绑定。
- 全屏、方向和可用空间在恢复前重新读取；不能复用进入后台前的尺寸。
- 若恢复超过房间宽限期，清除过期会话并返回大厅，不循环重试旧令牌。

## 19. 移动端权限和可访问性

- 所有领域敏感命令继续由 Server 授权；移动端隐藏按钮只用于减少误操作。
- 虚拟手柄需要足够触控尺寸、按下反馈和多指支持。
- 抽屉打开后应移动焦点、限制背景交互，并提供按钮关闭。
- 图标按钮必须根据当前模式提供“ROM/房间”“存档/玩家聊天”等准确名称。
- 全屏入口和退出是本地显示能力，对 Host、Guest、Spectator 一致开放。
- 屏幕旋转、系统手势取消、来电和页面隐藏都必须释放输入。
- 扫描线和动画遵守 `prefers-reduced-motion`。

## 20. 当前移动端与页面生命周期问题

| 等级 | 当前问题 | 目标修复 |
|---|---|---|
| P1 | 设备分类、移动 CSS 和导航断点不统一 | 统一 DeviceProfile、DisplayMode、可用空间测量和媒体查询常量 |
| P1 | 横屏无 ROM/等待联机时没有抽屉入口 | 状态栏或浮动菜单始终可达 |
| P1 | 联机非房主无全屏，横屏全屏会丢失左右按键 | 全屏作为本地能力开放，并以整个移动游戏壳为全屏目标 |
| P1 | 输入监听和 currentFlags 销毁不完整 | InputSession 原子清零和可释放监听 |
| P1 | 任意页面的刷新、Circuit/Hub 断线、后台和异常缺少统一状态机 | PageLifecycleCoordinator + 独立连接状态 + 幂等恢复协议 |
| P2 | 移动端缺少复位、速度、缩放、比例入口 | 增加“更多控制”底部抽屉；按权限显示 |
| P2 | 按钮标题没有随模式变化 | 使用动态 aria-label/title |
| P2 | 初始横屏可能先呈现 portrait | OnAfterRender 原子读取方向并监听 |
| P2 | 未适配 dynamic viewport 和 safe area | 使用 dvh/svh、visualViewport 和 safe-area inset |
| P2 | 抽屉缺少焦点管理和 ARIA | 补全 dialog/navigation 语义和焦点陷阱 |
| P2 | 页脚占用移动游戏高度 | 模拟器移动模式隐藏或折叠全局页脚 |
| P2 | 小屏、分屏和全屏空间不足时只依赖固定百分比 | LayoutProfile 分级降级，低于最小触控尺寸时进入 Critical |

## 21. 移动端与生命周期验收清单

- 手机竖屏、手机横屏、平板、触屏笔记本和窄桌面窗口选择正确布局及 CSS。
- 首次横屏进入不闪烁竖屏布局。
- 无 ROM、联机等待、游戏中和暂停状态都能打开正确抽屉并离开房间。
- Host、Guest、Spectator 的本地/领域控制权限与桌面一致。
- 双指方向+A/B、Select/Start、滑出按钮、pointercancel、锁屏/切后台均不粘键。
- Embedded/Fullscreen × Portrait/Landscape × Standard/Compact 的组合均能操作；横屏全屏保留左右按键、必要工具栏和退出入口。
- 首次触控后音频可播放，旋转和全屏后 Canvas/音频继续工作；系统手势退出全屏后页面状态立即一致。
- 地址栏伸缩、刘海和 Home Indicator 不遮挡控制栏与虚拟按键。
- 极短、极窄、分屏和浏览器缩放场景按既定顺序降级，不出现小于 44×44 CSS px 的游戏按钮；Critical 提示可恢复。
- 抽屉可由触控、键盘和读屏打开、操作和关闭。
- Circuit/Hub 分别断开恢复时 UI、媒体和输入状态正确。
- Home、Library、Lobby、Settings、About 和 Emulator 分别验证刷新、离线、Circuit 重连失败、后台恢复与局部/全局异常。
- 恢复后不重复创建房间、发送聊天、存档、删除或上传；所有非幂等命令结果可确认。
- 桌面与移动共享的 ROM、存档、房间、聊天和设置结果一致。

自动化策略见[测试与验收策略.md](测试与验收策略.md)。
