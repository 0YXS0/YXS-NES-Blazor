---
name: Pull Request
about: 提交代码变更 / Submit a code change
title: ''
labels: ''
assignees: ''
---

## 变更描述 / Description
<!-- 清晰、简洁地描述本次变更。A clear and concise description of the changes. -->


## 分支信息 / Branches
<!-- 分支模型与合并流向见 Doc/分支与提交规范.md -->
- 来源分支 / From：
- 目标分支 / To：

## 变更类型 / Type of Change
<!-- 勾选适用的类型；对应提交信息的 type 前缀 -->
- [ ] 🐛 Bug 修复 / Bug fix（`fix`）
- [ ] ✨ 新功能 / New feature（`feat`）
- [ ] 🔧 重构 / Refactoring（`refactor`）
- [ ] 📝 文档 / Documentation（`docs`）
- [ ] 🧪 测试 / Tests（`test`）
- [ ] ⬆️ 依赖或构建 / Build & deps（`build`）
- [ ] 🔒 安全修复 / Security fix（`fix`）
- [ ] ⚙️ CI / 工具链（`ci`）

## 涉及模块 / Affected Modules
<!-- 勾选受影响的模块 -->
- [ ] Core 模拟器
- [ ] Server 业务层
- [ ] Web UI
- [ ] 联机 / Multiplayer
- [ ] 存档 / Save State
- [ ] ROM 库 / Library
- [ ] 移动端 / Mobile
- [ ] 测试 / Tests
- [ ] 文档 / 构建 / 部署

## 关联 Issue / Related Issues
<!-- 例如：Closes #123 -->
- 

## 测试计划 / Test Plan
<!-- 描述你如何测试本次变更。How did you test the changes? -->
- [ ] `dotnet build` 通过
- [ ] `dotnet test` 全部通过
- [ ] 手动测试（注明场景）：

## 检查清单 / Checklist
<!-- PR 提交前确认 -->
- [ ] 提交信息符合 `<type>(<scope>): <subject>`（本地 `core.hooksPath=.githooks` 已启用并通过）
- [ ] 代码风格与项目保持一致
- [ ] 新增功能有对应的测试覆盖
- [ ] 相关文档已更新
- [ ] 变更已在本地验证（构建 + 测试通过）
- [ ] 目标为 `release/*` 或 `master` 时：已递增 `Directory.Build.props` 版本并更新 CHANGELOG
