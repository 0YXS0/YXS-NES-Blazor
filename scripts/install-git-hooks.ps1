#requires -Version 5.1
<#
.SYNOPSIS
    启用仓库自带的 Git 客户端钩子（提交信息规范校验）。

.DESCRIPTION
    执行 git config core.hooksPath .githooks，使 .githooks/commit-msg 在每次
    git commit 前校验提交信息格式。该配置是每个克隆的本地设置，不能提交到仓库。

    等价命令（Linux/macOS/Git Bash）：
        git config core.hooksPath .githooks

.EXAMPLE
    pwsh scripts/install-git-hooks.ps1
#>
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    git config core.hooksPath .githooks

    # 保证钩子在 Linux/macOS 克隆中带可执行位（Windows 由 Git 自带 sh 运行，不依赖该位）
    git update-index --chmod=+x .githooks/commit-msg 2>$null | Out-Null

    Write-Host '✓ 已启用提交信息校验：core.hooksPath = .githooks'
    Write-Host "  校验脚本：scripts/validate-commit-msg.sh"
    Write-Host "  规范文档：Doc/分支与提交规范.md"
    Write-Host ''
    Write-Host '如需临时绕过（仅限紧急情况）：git commit --no-verify'
}
finally {
    Pop-Location
}
