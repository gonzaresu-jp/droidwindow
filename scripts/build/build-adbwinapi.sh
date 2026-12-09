#!/usr/bin/env bash
# adb.exe が USB の接続に使う AdbWinApi.dll / AdbWinUsbApi.dll を、AOSP のソースから自分たちでビルドする（docs/STORE.md §4 案 B）。
# MSYS2 のレシピはこの 2 つを、msys2/adbwinapi のリリースに置かれたビルド済みのものから取る。
# そのビルド済みのものは使わず、同じ手順（msys2/adbwinapi の CMakeLists.txt とパッチ）をここで動かす。
#
# MSVC（Visual Studio）と cmake と git のある Windows で動かす（.github/workflows/build-adb.yml が Git Bash で呼ぶ）。
# 使い方: bash scripts/build/build-adbwinapi.sh <msys2/adbwinapi を取り出したフォルダー> <出力フォルダー>
# 出力: AdbWinApi.dll・AdbWinUsbApi.dll・NOTICE（AOSP のライセンス文）・SOURCES-adbwinapi.txt（ソースの入手先）
set -euo pipefail

# AOSP の platform/development のタグと、そのタグが指すコミット（取得した後に照合する）。
# msys2/adbwinapi の build.cmd（固定したコミット）と同じタグにそろえる
AOSP_TAG=android-17.0.0_r1
AOSP_COMMIT=4dafd114fab3c3d9543a5aff0ad097f479915176

recipe="${1:?msys2/adbwinapi を取り出したフォルダーを指定してください}"
out="${2:?出力フォルダーを指定してください}"
recipe="$(cd "$recipe" && pwd)"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "[build-adbwinapi] AOSP の platform/development（${AOSP_TAG}）を取得"
git clone -q --depth 1 --branch "$AOSP_TAG" https://android.googlesource.com/platform/development "$work/development"
got="$(git -C "$work/development" rev-parse HEAD)"
if [ "$got" != "$AOSP_COMMIT" ]; then
  echo "タグ ${AOSP_TAG} の指すコミットが固定した値と違います（${got} ≠ ${AOSP_COMMIT}）。中身を確かめてから AOSP_COMMIT を変えてください" >&2
  exit 1
fi

echo "[build-adbwinapi] msys2/adbwinapi のパッチと CMakeLists.txt を当ててビルド（MSVC、x64、ランタイムは静的リンク）"
git -C "$work/development" apply "$recipe/0001-adbwinusb-fix-build.patch"
cp "$recipe/CMakeLists.txt" "$work/development/CMakeLists.txt"
cmake -A x64 -S "$work/development" -B "$work/build"
cmake --build "$work/build" --config Release

cp "$work/build/Release/AdbWinApi.dll" "$work/build/Release/AdbWinUsbApi.dll" "$out/"
# host/windows/usb のライセンス文（Apache License 2.0）
cp "$work/development/host/windows/usb/NOTICE" "$out/NOTICE"
{
  echo "AdbWinApi.dll / AdbWinUsbApi.dll: AOSP の platform/development の host/windows/usb を MSVC でビルドしたもの"
  echo "  ソース: https://android.googlesource.com/platform/development  タグ ${AOSP_TAG}（コミット ${AOSP_COMMIT}）"
  echo "  手順: https://github.com/msys2/adbwinapi/tree/$(git -C "$recipe" rev-parse HEAD) の CMakeLists.txt と 0001-adbwinusb-fix-build.patch"
} > "$out/SOURCES-adbwinapi.txt"
ls -la "$out"
