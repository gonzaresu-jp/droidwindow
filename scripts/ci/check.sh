#!/usr/bin/env bash
# CI と pre-push フックが共通で呼ぶ検査。ローカルと CI で同じ基準を使うため、検査はここに集約する。
#   SKIP_PREPUSH_TESTS=1    … テストを飛ばす（構文チェック・秘密検査は実行）
#   SKIP_FULL_SECRET_SCAN=1 … pre-push で差分スキャン済みの場合に全ファイル再スキャンを省く
set -euo pipefail
cd "$(dirname "$0")/../.."

fail=0

echo "[check] シェルスクリプトの構文チェック"
while IFS= read -r -d '' f; do
  if ! bash -n "$f"; then echo "  NG: $f"; fail=1; fi
done < <(git ls-files -z -- '*.sh' 'scripts/hooks/*')

echo "[check] 秘密情報らしきファイルが追跡されていないか"
# .env・鍵ファイルに加え、ヘルパーの署名に使う keystore.properties とキーストア・証明書（.jks / .keystore /
# .p12 / .pfx）も対象（.gitignore と揃える）。keystore.properties.example は見本なので除く
secret_files="$(git ls-files \
  | grep -E '(^|/)\.env(\.[^/]+)?$|\.pem$|id_rsa|\.key$|(^|/)keystore\.properties$|\.(jks|keystore|p12|pfx)$' \
  | grep -vE '(^|/)\.env\.example$' || true)"
if [ -n "$secret_files" ]; then
  echo "  NG: 秘密情報らしきファイルが Git 管理されています:"
  printf '%s\n' "$secret_files" | sed 's/^/    /'
  fail=1
fi

if [ "${SKIP_FULL_SECRET_SCAN:-0}" = "1" ]; then
  echo "[check] 秘密値らしき文字列（全ファイル検査は pre-push 差分検査済みのためスキップ）"
else
  echo "[check] 秘密値らしき文字列（トークン・鍵）"
  bash scripts/ci/secret-scan.sh || fail=1
fi

echo "[check] 秘密値検査（secret-scan.sh）の検出テスト"
bash scripts/ci/test-secret-scan.sh || fail=1

if [ -f scripts/guard/guard-check.sh ]; then
  echo "[check] エージェント用ガード（scripts/guard）の判定テスト"
  bash scripts/ci/test-guard.sh || fail=1
fi

# pre-push は最後にこの check.sh を呼ぶ。test-pre-push から呼ばれた pre-push の中では
# 再度 test-pre-push を走らせない（判定が壊れたときに check → test → pre-push → check と循環しないため）
if [ "${IN_PREPUSH_TEST:-0}" != "1" ]; then
  echo "[check] pre-push の保護ブランチ判定テスト"
  bash scripts/ci/test-pre-push.sh || fail=1
fi

# ---- プロジェクト固有の検査（ここを埋める）----
# 例:
#   find . -name '*.js' -not -path './node_modules/*' -print0 | xargs -0 -n1 node --check
#   cargo check / tsc --noEmit / python -m py_compile など
# ------------------------------------------------

if [ "${SKIP_PREPUSH_TESTS:-0}" = "1" ]; then
  echo "[check] SKIP_PREPUSH_TESTS=1 によりテストをスキップ（PR の CI で必ず通すこと）"
else
  echo "[check] テスト"
  # ---- テストコマンド（ここを埋める）----
  # 例: npm test / pytest / cargo test / go test ./...
  echo "  （テストコマンド未設定: scripts/ci/check.sh を編集してください）"
  # ---------------------------------------
fi

if [ "$fail" -ne 0 ]; then
  echo "[check] 失敗" >&2
  exit 1
fi
echo "[check] OK"
