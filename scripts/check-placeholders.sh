#!/usr/bin/env bash
# テンプレートの未記入箇所（{{...}}）を一覧する。
#   bash scripts/check-placeholders.sh         … 一覧を表示（残っていれば exit 1）
#   bash scripts/check-placeholders.sh --quiet … 表示せず終了コードだけ返す
set -euo pipefail
cd "$(dirname "$0")/.."

# README.md・TEMPLATE-CHANGELOG.md・このスクリプト自身は説明のために {{...}} を含むので対象外
# 名前は英大文字で始まる 2 文字以上（{{PROJECT_NAME}} など）。C# の補間文字列で { を重ねた
# \p{{L}} のような 1 文字は拾わない
hits="$(git ls-files -z | xargs -0 grep -nE '\{\{[A-Z][A-Z0-9_]+\}\}' -- 2>/dev/null \
  | grep -vE '^(README\.md|TEMPLATE-CHANGELOG\.md|scripts/check-placeholders\.sh):' || true)"

if [ -z "$hits" ]; then
  [ "${1:-}" = "--quiet" ] || echo "未記入のプレースホルダはありません"
  exit 0
fi
if [ "${1:-}" != "--quiet" ]; then
  echo "未記入のプレースホルダ（ファイル:行: 内容）:"
  printf '%s\n' "$hits" | sed 's/^/  /'
  echo
  echo "使わない項目は、行ごと削除してかまいません。"
fi
exit 1
