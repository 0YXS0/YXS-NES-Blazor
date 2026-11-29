#!/bin/sh
# ============================================================================
# 提交信息校验器 —— 本地 commit-msg 钩子与 GitHub Actions 共用同一份实现。
#
# 用法：
#   validate-commit-msg.sh <commit-msg-file>       本地钩子（git 传入提交信息文件）
#   validate-commit-msg.sh --message "<标题>"      校验单条标题（CI 校验 PR 标题）
#   validate-commit-msg.sh --range "<base..head>"  校验区间内所有非合并提交
#
# 规则见 Doc/分支与提交规范.md。
# 退出码：0 通过，1 不合规，2 用法错误。
# ============================================================================
set -u

TYPES='feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert'
SCOPES='core|server|web|tests|docs|ci|deploy|room|emulator|save|audio|input|auth|rom|ui|release'
DOC_PATH='Doc/分支与提交规范.md'

usage() {
    cat >&2 <<'EOF'
用法：
  validate-commit-msg.sh <commit-msg-file>
  validate-commit-msg.sh --message "<标题>"
  validate-commit-msg.sh --range "<base..head>"
EOF
}

print_rules() {
    cat >&2 <<EOF

提交信息格式：<type>(<scope>): <subject>

  type   ：$TYPES
  scope  ：可选，取 $SCOPES 之一
  subject：中文简述，不以句号结尾

示例：feat(web): 关于页改为左右双列
规范：$DOC_PATH
EOF
}

# 校验单条提交标题。$1 = 标签（哈希/说明），$2 = 标题
check_subject() {
    label=$1
    subject=$2

    # 去掉回车与首尾空白
    subject=$(printf '%s' "$subject" | tr -d '\r' | sed 's/^[[:space:]]*//; s/[[:space:]]*$//')

    if [ -z "$subject" ]; then
        printf '✗ %s：提交信息为空\n' "$label" >&2
        return 1
    fi

    # 自动生成或无需校验的提交
    case "$subject" in
        "Merge "*|"Revert \""*|fixup!*|squash!*) return 0 ;;
        "#"*) return 0 ;;
    esac

    if ! printf '%s' "$subject" | grep -Eq "^($TYPES)(\([a-z0-9-]+\))?!?: .+\$"; then
        printf '✗ %s：格式不符合 <type>(<scope>): <subject>\n  原文：%s\n' "$label" "$subject" >&2
        return 1
    fi

    # scope 白名单（未写 scope 时为空，跳过）
    scope=$(printf '%s' "$subject" | sed -n 's/^[a-z]\{1,\}(\([a-z0-9-]\{1,\}\))[!]\{0,1\}:.*/\1/p')
    if [ -n "$scope" ] && ! printf '%s' "$scope" | grep -Eq "^($SCOPES)\$"; then
        printf '✗ %s：scope "%s" 不在白名单内\n' "$label" "$scope" >&2
        return 1
    fi

    # 主题不以句号结尾
    if printf '%s' "$subject" | grep -Eq '[.。]$'; then
        printf '✗ %s：主题不要以句号结尾\n  原文：%s\n' "$label" "$subject" >&2
        return 1
    fi

    return 0
}

if [ $# -eq 0 ]; then
    usage
    exit 2
fi

case "$1" in
    --message)
        if [ $# -lt 2 ]; then usage; exit 2; fi
        if ! check_subject 'PR 标题' "$2"; then
            print_rules
            exit 1
        fi
        echo "✓ 提交信息校验通过"
        exit 0
        ;;
    --range)
        if [ $# -lt 2 ]; then usage; exit 2; fi
        range=$2
        tmp=$(mktemp 2>/dev/null || echo "/tmp/commit-range.$$")
        if ! git log --no-merges --format='%h %s' "$range" > "$tmp" 2>/dev/null; then
            echo "✗ 无法读取提交区间：$range" >&2
            rm -f "$tmp"
            exit 2
        fi
        failed=0
        while IFS= read -r line; do
            [ -z "$line" ] && continue
            hash=${line%% *}
            subject=${line#* }
            if ! check_subject "$hash" "$subject"; then failed=1; fi
        done < "$tmp"
        rm -f "$tmp"
        if [ "$failed" -ne 0 ]; then
            print_rules
            exit 1
        fi
        echo "✓ 提交信息校验通过"
        exit 0
        ;;
    -*)
        usage
        exit 2
        ;;
    *)
        file=$1
        if [ ! -f "$file" ]; then
            echo "✗ 找不到提交信息文件：$file" >&2
            exit 2
        fi
        subject=$(sed -n '1p' "$file")
        if ! check_subject '提交信息' "$subject"; then
            print_rules
            exit 1
        fi
        exit 0
        ;;
esac
