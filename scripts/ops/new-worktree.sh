#!/usr/bin/env bash
# per-session worktree を作る（AGENTS.md §14）
#   使い方: bash scripts/ops/new-worktree.sh <slug> [base-ref]
#   作成先: $WORKTREE_ROOT/<slug>（既定: リポジトリの隣の <repo名>-worktrees/）
#   ブランチ: agent/<slug>（base-ref の既定は origin/main）
set -euo pipefail

slug="${1:-}"
base="${2:-origin/main}"
if [ -z "$slug" ] || ! printf '%s' "$slug" | grep -Eq '^[a-z0-9][a-z0-9._-]*$'; then
  echo "usage: bash scripts/ops/new-worktree.sh <slug> [base-ref] （slug は英小文字・数字・. _ -）" >&2
  exit 1
fi

# worktree の中から実行しても、元のリポジトリ（共通の .git がある側）を基準にする
# （--show-toplevel だと worktree 自身が基準になり、<slug>-worktrees が入れ子にできる）
common="$(cd "$(git rev-parse --git-common-dir)" && pwd)"
if [ "$(basename "$common")" = ".git" ]; then
  repo="$(dirname "$common")"
else
  repo="$(git rev-parse --show-toplevel)"
fi
name="$(basename "$repo")"
root="${WORKTREE_ROOT:-$(dirname "$repo")/${name}-worktrees}"
dest="$root/$slug"
branch="agent/$slug"

if [ -e "$dest" ]; then
  echo "既に存在します: $dest" >&2
  exit 1
fi
if git -C "$repo" show-ref --verify --quiet "refs/heads/$branch"; then
  echo "ブランチが既に存在します: $branch" >&2
  exit 1
fi

git -C "$repo" fetch --quiet origin 2>/dev/null || echo "[warn] fetch に失敗しました（オフライン?）。手元の $base を使います" >&2
mkdir -p "$root"
git -C "$repo" worktree add -b "$branch" "$dest" "$base"

echo
echo "作成しました:"
echo "  パス    : $dest"
echo "  ブランチ : $branch（起点: $base）"
if [ -f "$repo/.env" ]; then
  echo
  echo "注意: .env は Git 管理外のため worktree には複製されません。動作確認に必要なら手動でコピーしてください。"
fi
echo
echo "後始末（マージ後）:"
echo "  git -C \"$repo\" worktree remove \"$dest\""
echo "  git -C \"$repo\" branch -D \"$branch\"  # スカッシュマージ後は -d が拒否するため、取り込み済みを確認してから"
