#!/usr/bin/env bash
# Store 版に同梱する adb を、AOSP のソースから自分たちでビルドする（docs/STORE.md §4 案 B）。
# Google が配る SDK Platform-Tools のバイナリは使わない（SDK の利用規約が再配布を禁じているため）。
#
# MSYS2 の UCRT64 環境で動かす（.github/workflows/build-adb.yml が呼ぶ。手元でも MSYS2 があれば同じように動く）。
# ビルドの手順は MSYS2 の公開レシピ（msys2/MINGW-packages の mingw-w64-android-tools）を、固定したコミットで使う:
#   - adb: nmeum/android-tools（AOSP の adb などを単独でビルドできるようにしたもの。Apache License 2.0）
#   - AdbWinApi.dll / AdbWinUsbApi.dll: レシピはビルド済みのもの（msys2/adbwinapi のリリース）を使うが、
#     それは使わず scripts/build/build-adbwinapi.sh で AOSP のソースからビルドしたものを入れる
# ソースの取得元と SHA-256 はレシピの PKGBUILD が確かめる。
#
# 使い方: bash scripts/build/build-adb.sh <出力フォルダー> <build-adbwinapi.sh の出力フォルダー>
# 出力: adb.exe・AdbWinApi.dll・AdbWinUsbApi.dll・adb.exe が読み込む MSYS2 の DLL、
#       licenses/（各パッケージのライセンス文と、adb.exe に組み込まれたライブラリのライセンス文。
#                 パッケージに無いものは scripts/build/licenses/ から）、
#       SOURCES.txt（版とソースの入手先・ビルドに使ったパッケージの版・各ファイルの SHA-256）
set -euo pipefail

# レシピのコミット。上げるときは、そのコミットの PKGBUILD（版・取得元・パッチ）を読んでから変える
MINGW_PACKAGES_COMMIT=749ef66e081c2c10979f865bb2b60e2b9f612bb3
# レシピに足すパッチ（scripts/build/patches/。入手先は SOURCES.txt と各ファイルの先頭に書く）:
#   adb-0029-protobuf-36-absl-log-macros.patch: protobuf 36 以降で adb のログのマクロが Abseil のものに
#   置き換わってビルドできない問題の修正。nmeum/android-tools の patches/adb/0029（コミット 9a1844a1）をそのまま使う
#   （37.0.0 の次の版に入る見込み。レシピがそれに上がったら外す）
ADB_PATCHES=(adb-0029-protobuf-36-absl-log-macros.patch)

out="${1:?出力フォルダーを指定してください}"
winapi="${2:?build-adbwinapi.sh の出力フォルダーを指定してください}"
if [ "${MSYSTEM:-}" != "UCRT64" ]; then
  echo "MSYS2 の UCRT64 環境で実行してください（いまは MSYSTEM=${MSYSTEM:-なし}）" >&2
  exit 1
fi
here="$(cd "$(dirname "$0")" && pwd)"
for f in AdbWinApi.dll AdbWinUsbApi.dll NOTICE SOURCES-adbwinapi.txt; do
  [ -f "$winapi/$f" ] || { echo "$winapi に $f がありません（先に build-adbwinapi.sh を動かす）" >&2; exit 1; }
done
mkdir -p "$out"
out="$(cd "$out" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "[build-adb] レシピを取得（msys2/MINGW-packages@${MINGW_PACKAGES_COMMIT}）"
git init -q "$work/recipes"
git -C "$work/recipes" fetch -q --depth 1 https://github.com/msys2/MINGW-packages "$MINGW_PACKAGES_COMMIT"
git -C "$work/recipes" checkout -q FETCH_HEAD -- mingw-w64-android-tools
cd "$work/recipes/mingw-w64-android-tools"

echo "[build-adb] ソースの取得・照合・展開（依存パッケージは pacman で入れる）"
MINGW_ARCH=ucrt64 makepkg-mingw --syncdeps --noconfirm --cleanbuild --force --nobuild
srcroot="$(ls -d src/android-tools-*/ | head -1)"
srcroot="$(cd "$srcroot" && pwd)"
for p in "${ADB_PATCHES[@]}"; do
  echo "[build-adb] パッチ: $p"
  patch -d "$srcroot/vendor/adb" -p1 --forward --batch -i "$here/patches/$p"
done

echo "[build-adb] ビルド"
MINGW_ARCH=ucrt64 makepkg-mingw --noextract --noconfirm --force
pkg="$(ls ./*.pkg.tar.zst | grep -v -- '-debug-' | head -1)"
mkdir -p "$work/pkg"
tar -xf "$pkg" -C "$work/pkg"
bin="$work/pkg/ucrt64/bin"

echo "[build-adb] 配布用にまとめる"
cp "$bin/adb.exe" "$out/"
# AdbWinApi は自前でビルドしたものを入れる（パッケージの中のものはビルド済みの配布物なので使わない）
cp "$winapi/AdbWinApi.dll" "$winapi/AdbWinUsbApi.dll" "$out/"
mkdir -p "$out/licenses/android-tools" "$out/licenses/adbwinapi"
cp -r "$work/pkg/ucrt64/share/licenses/android-tools/." "$out/licenses/android-tools/"
cp "$winapi/NOTICE" "$out/licenses/adbwinapi/NOTICE"
# adb.exe に静的に組み込まれるライブラリ（BoringSSL・libusb など、android-tools の vendor/ 以下）のライセンス文
found=0
for d in "$srcroot"/vendor/*/; do
  name="$(basename "$d")"
  for f in "$d"LICENSE* "$d"COPYING* "$d"NOTICE*; do
    [ -f "$f" ] || continue
    mkdir -p "$out/licenses/android-tools/vendor/$name"
    cp "$f" "$out/licenses/android-tools/vendor/$name/"
    found=1
  done
done
[ "$found" = 1 ] || { echo "android-tools の vendor/ にライセンス文が見つかりません" >&2; exit 1; }
for must in boringssl libusb; do
  [ -d "$out/licenses/android-tools/vendor/$must" ] || { echo "vendor/$must のライセンス文が見つかりません" >&2; exit 1; }
done

# adb.exe が読み込む DLL。Windows 自身のもの・同じフォルダーのもの以外は MSYS2 の /ucrt64/bin から写す。
# 見つからないものがあれば止める（足りないまま配らない）
ldd_out="$(ldd "$out/adb.exe")"
echo "$ldd_out"
if grep -qi 'not found' <<< "$ldd_out"; then
  echo "adb.exe の読み込む DLL に見つからないものがあります" >&2
  exit 1
fi
dlls="$(echo "$ldd_out" | awk '{print $3}' | grep -i '^/ucrt64/bin/' | sort -u || true)"
{
  echo "adb を AOSP のソースからビルドしたもの（$(date -u +%Y-%m-%dT%H:%M:%SZ)）"
  echo
  echo "adb.exe: https://github.com/msys2/MINGW-packages/tree/${MINGW_PACKAGES_COMMIT}/mingw-w64-android-tools の手順でビルド"
  echo "  ソース（レシピの source= と sha256sums=。adbwinapi.zip はビルドに含まれるが、その DLL は同梱しない）:"
  MINGW_ARCH=ucrt64 makepkg-mingw --printsrcinfo | grep -E '^\s*(source|sha256sums) = ' | sed 's/^\s*/    /'
  echo "  足したパッチ（このリポジトリの scripts/build/patches/）:"
  for p in "${ADB_PATCHES[@]}"; do
    echo "    $p  sha256=$(sha256sum "$here/patches/$p" | cut -d' ' -f1)"
  done
  echo "    入手先: https://github.com/nmeum/android-tools/blob/9a1844a13b5519a879de88f1dcb1c06fcad15780/patches/adb/0029-protobuf-36-absl-log-macros.patch"
  echo
  cat "$winapi/SOURCES-adbwinapi.txt"
  echo
  echo "同梱した DLL と、それを持つ MSYS2 のパッケージ（ソースは https://github.com/msys2/MINGW-packages の各フォルダー）:"
} > "$out/SOURCES.txt"
missing=()
for dll in $dlls; do
  cp "$dll" "$out/"
  owner="$(pacman -Qqo "$dll")"
  echo "  $(basename "$dll")  ←  $(pacman -Q "$owner")" >> "$out/SOURCES.txt"
  [ -d "$out/licenses/$owner" ] && continue
  lic="$(pacman -Qlq "$owner" | grep '/share/licenses/.\+[^/]$' || true)"
  mkdir -p "$out/licenses/$owner"
  if [ -n "$lic" ]; then
    while read -r f; do cp "$f" "$out/licenses/$owner/"; done <<< "$lic"
  elif [ -f "$here/licenses/$owner/LICENSE" ]; then
    # パッケージにライセンス文が無いものは、上流から写したものを使う（scripts/build/licenses/）。
    # 写したときの版と違えば止める（上流のライセンスが変わっていないか確かめてから更新する）
    ver="$(pacman -Q "$owner" | awk '{print $2}' | sed 's/-[0-9.]*$//')"
    if [ "$ver" != "$(cat "$here/licenses/$owner/VERSION")" ]; then
      echo "$owner の版（$ver）が scripts/build/licenses/$owner/VERSION と違います（上流のライセンス文を確かめて更新する）" >&2
      exit 1
    fi
    cp "$here/licenses/$owner/LICENSE" "$here/licenses/$owner/SOURCE.txt" "$out/licenses/$owner/"
  else
    missing+=("$owner")
  fi
done
if [ "${#missing[@]}" -gt 0 ]; then
  echo "ライセンス文が見つからないパッケージがあります（同梱する DLL のライセンスが分からないまま配らない。scripts/build/licenses/ に足す）: ${missing[*]}" >&2
  exit 1
fi
{
  echo
  echo "ビルドに使った MSYS2 のパッケージの版（同じものを作り直すとき用）:"
  pacman -Q | sed 's/^/  /'
} >> "$out/SOURCES.txt"

# 同梱したものだけで動くかを確かめる（MSYS2 の bin を PATH から外す。Windows 自身のフォルダーは常に探される）
echo "[build-adb] 確認: $(cd "$out" && PATH=/usr/bin ./adb.exe version | head -1)"

# 各ファイルの SHA-256（ビルドのログにも残す。成果物は 14 日で消えるので、同梱したものと照合できるように）
( cd "$out" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum ) > "$work/SHA256SUMS"
mv "$work/SHA256SUMS" "$out/SHA256SUMS"
cat "$out/SHA256SUMS"
