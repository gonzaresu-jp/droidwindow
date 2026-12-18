#!/usr/bin/env bash
# scripts/ci/secret-scan.sh の検出テスト
#   一時リポジトリにダミーの鍵を入れたコミットを作り、利用者の git 設定（diff.noprefix など）を
#   変えても --range / --new / 全ファイル検査で見つかることを確かめる。
#   ダミー値はこのファイル自体が検査に掛からないよう、連結して組み立てる。
set -uo pipefail
cd "$(dirname "$0")/../.."
SCAN="$PWD/scripts/ci/secret-scan.sh"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
repo="$tmp/repo"
mkdir -p "$repo/scripts/ci"
cp "$SCAN" "$repo/scripts/ci/secret-scan.sh"

g() { git -C "$repo" -c user.name=test -c user.email=test@example.invalid -c core.hooksPath=/dev/null -c commit.gpgsign=false -c core.autocrlf=false "$@"; }
g init -q
g commit -q --allow-empty -m init
base="$(g rev-parse HEAD)"
fake="AKIA""ABCDEFGHIJKLMNOP"
printf 'key=%s\n' "$fake" > "$repo/leak.txt"
g add leak.txt
g commit -q -m leak

fail=0; n=0
expect() { # 説明 期待（found|clean） secret-scan の引数...
  local desc="$1" want="$2" rc
  shift 2
  n=$((n + 1))
  (cd "$repo" && bash scripts/ci/secret-scan.sh "$@" >/dev/null 2>&1); rc=$?
  if [ "$want" = found ] && [ "$rc" -ne 1 ]; then echo "  NG: 見つからなかった: $desc（exit $rc）"; fail=1; fi
  if [ "$want" = clean ] && [ "$rc" -ne 0 ]; then echo "  NG: 誤検出した: $desc（exit $rc）"; fail=1; fi
}

for cfg in "" diff.noprefix=true diff.mnemonicPrefix=true diff.srcPrefix=x/ diff.dstPrefix=y/ diff.relative=true; do
  for k in diff.noprefix diff.mnemonicPrefix diff.srcPrefix diff.dstPrefix diff.relative; do
    g config --unset-all "$k" 2>/dev/null || true
  done
  [ -n "$cfg" ] && g config "${cfg%%=*}" "${cfg#*=}"
  expect "--range（${cfg:-既定}）" found --range "$base..HEAD"
  expect "--new（${cfg:-既定}）"   found --new HEAD
done
expect "全ファイル検査" found
expect "鍵を含まない範囲" clean --range "$base..$base"

# 行に secret-scan: allow があれば除外される
printf 'key=%s # secret-scan: allow\n' "$fake" > "$repo/leak.txt"
g commit -q -am allow
expect "secret-scan: allow の行" clean --range "HEAD~1..HEAD"

if [ "$fail" -ne 0 ]; then echo "[test-secret-scan] 失敗" >&2; exit 1; fi
echo "[test-secret-scan] OK（${n} 件）"
