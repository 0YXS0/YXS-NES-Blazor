# 贡献指南 / Contributing Guide

感谢你对 YXS-NES-Blazor 的关注！欢迎提交 Issue 和 Pull Request。

Thank you for your interest in YXS-NES-Blazor! Issues and Pull Requests are welcome.

---

## 项目结构 / Project Structure

```
YXS-NES-Blazor/
├── VirtualNes.Core/          # 模拟器核心 (netstandard2.0)
│   ├── CPU.cs, PPU.cs, APU.cs, NES.cs, MMU.cs, ROM.cs
│   ├── Mapper/               # 150+ 映射器
│   └── ApuEX/                # 外部音频芯片
├── YXS-NES-Blazor.Server/    # 业务逻辑层 (net10.0)
│   ├── Services/             # NES/Room/RomStorage/User 等
│   ├── Hubs/                 # EmulatorHub + MultiplayerHub
│   └── Utilities/            # 工具类
├── YXS-NES-Blazor.Web/       # Blazor Server UI (net10.0)
│   ├── Components/Pages/     # 8 个路由页面
│   ├── Components/Controls/  # 20+ 控件
│   └── wwwroot/              # JS/CSS/字体
└── YXS-NES-Blazor.Tests/     # xUnit 测试（725 项）
```

## 开发流程 / Development Workflow

### 前置要求 / Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- 可选：Visual Studio 2022 17.9+ 或 VS Code + C# Dev Kit

### 构建与运行 / Build & Run

```bash
dotnet build
dotnet watch --project YXS-NES-Blazor.Web   # 开发热重载
dotnet run --project YXS-NES-Blazor.Web     # http://localhost:5279
dotnet test                                  # 运行所有测试
```

### 分支模型与提交规范 / Branches & Commits

`master` 为生产主分支；日常开发从 `develop` 切 `feature/*`。完整模型、命令与发布流程见 [Doc/分支与提交规范.md](Doc/分支与提交规范.md)。

| 分支 | 用途 | 来源 | 合并去向 |
|---|---|---|---|
| `master` | 生产主分支，等同线上版本 | `release/*`、`hotfix/*` | 只进不出 |
| `develop` | 开发主干，始终可运行 | `feature/*`、`hotfix/*` | `test` |
| `feature/*` | 单需求 / 单模块开发 | `develop` | `develop` |
| `test` | 提测 | `develop` | `release/*` |
| `release/*` | 预发布 UAT，只修 bug | `test`、`hotfix/*` | 先 `master`，再回合 `develop` |
| `hotfix/*` | 线上紧急修复 | `master` | `master` + `develop` |

提交信息格式：`<type>(<scope>): <subject>`

- `type`：`feat` `fix` `docs` `style` `refactor` `perf` `test` `build` `ci` `chore` `revert`
- `scope`：可选，白名单见规范文档
- `subject`：中文简述，不以句号结尾
- 示例：`feat(web): 关于页改为左右双列`

启用本地校验（每个克隆一次）：

```bash
git config core.hooksPath .githooks
# 或
pwsh scripts/install-git-hooks.ps1
```

### 提交 PR 的步骤 / PR Workflow

1. 从 `develop` 切出功能分支：`git switch -c feature/my-feature develop`
2. 编写代码，确保：
   - 代码风格与周围代码一致
   - 新增功能有对应的测试覆盖
   - 所有测试通过：`dotnet test`
3. 按规范提交：`git commit -m "feat(web): 简短描述"`
4. 推送：`git push -u origin feature/my-feature`
5. 创建 Pull Request 到 `develop`（`release/*`、`hotfix/*` 除外），填写 PR 模板

## 代码约定 / Code Conventions

- 目录名用连字符（`YXS-NES-Blazor.Server`），C# 命名空间用下划线（`YXS_NES_Blazor.Server`）
- 新文件开头不加版权注释
- 优先使用原生 API，避免引入不必要的依赖
- Core 层保持 `netstandard2.0` 兼容，不引入 `Span<T>`/`IAsyncEnumerable` 等新特性
- Static 字段注意多实例安全性

## C++ 移植注意事项 / C++ Porting Notes

本项目模拟器核心从 [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) (C++) 移植。常见移植错误模式：

| 模式 Pattern | 说明 Issue |
|-------------|-----------|
| `i` 与 `1` 字形混淆 | 循环变量 `i` 被误写为字面量 `1` |
| 指针运算优先级 | `*(int*)p[4]` 应为 `*((int*)&p[4])` |
| 值类型与 null 比较 | `if (irq_enable != null)` 对 `byte` 永远为 true |
| C++ fall-through | switch case 有意贯穿，C# 中不应加 `break` |
| 存档数据遗漏 | 需保存 PPU 内部状态（loopy_y/shift 等） |

移植对照以 [AxibugEmuOnline](https://github.com/Sin365/AxibugEmuOnline) 原始 C++ 实现为准。

## 测试 / Testing

```bash
dotnet test                                          # 全量
dotnet test --filter "FullyQualifiedName~NESHostService"   # 单类
dotnet test --filter "FullyQualifiedName~Integration"      # 集成测试
dotnet test --filter "FullyQualifiedName~Architecture"     # 架构测试
```

测试约定：
- 时间测试用 `ManualTimeProvider`，禁止 `Thread.Sleep`
- Core 测试加入 `[Collection(NesCoreCollection.Name)]` 串行
- 文件测试用 GUID 临时目录，`Dispose` 清理

详见 [Doc/测试与验收策略.md](Doc/测试与验收策略.md)。

## 发布 / Release

每次发布**必须**递增版本号，完整分支流程见 [Doc/分支与提交规范.md](Doc/分支与提交规范.md)：

1. 从 `test` 切出 `release/x.y.z`，该分支只修 bug、不加新功能；
2. 修改仓库根目录 [Directory.Build.props](Directory.Build.props) 的 `<Version>`（语义化版本）；这是应用版本的唯一来源；
3. 把 [CHANGELOG.md](CHANGELOG.md) 的 `[Unreleased]` 定版为 `[x.y.z] - YYYY-MM-DD`；
4. UAT 验收通过后合并到 `master`，并在该提交打 `vX.Y.Z` tag；
5. 构建/发布（见 [Doc/部署指南.md](Doc/部署指南.md)），部署后打开 `/about` 核对：**版本号**为新版本、**构建时间**为本次构建时间（精确到秒）；
6. 把 `release/*` 回合 `develop`，删除发布分支。

## 设计文档 / Design Docs

所有设计决策和架构文档位于 `Doc/` 目录，入口见 [Doc/README.md](Doc/README.md)。在提交重大功能 PR 之前，请先阅读相关设计文档。

---

## 许可证 / License

本项目采用 GPL v3 许可证。贡献代码即表示你同意在 GPL v3 下发布你的贡献。
By contributing, you agree that your contributions will be licensed under GPL v3.
