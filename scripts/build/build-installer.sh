#!/usr/bin/env bash
# DroidWindow 個人版のインストーラーを作る（Inno Setup 6 が要る: https://jrsoftware.org/isdl.php）
# 出力: build/installer/DroidWindow-Setup.exe
# 先にヘルパーの APK を署名付きでビルドしておく（android/app/build/outputs/apk/release/app-release.apk。csproj が同梱する）
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/build/installer"
ISCC="${ISCC:-/c/Program Files (x86)/Inno Setup 6/ISCC.exe}"
[ -x "$ISCC" ] || { echo "Inno Setup 6 の ISCC.exe が見つかりません（ISCC で場所を渡せます）" >&2; exit 1; }
# scrcpy と自前ビルドの adb を同梱する（入れる PC に scrcpy が無くても動くように。docs/STORE.md §4）
SCRCPY_BUNDLE_DIR="${SCRCPY_BUNDLE_DIR:-D:/tools/scrcpy-win64-v5.0.1}"
ADB_BUNDLE_DIR="${ADB_BUNDLE_DIR:-D:/gtmp/adb-selfbuilt}"
[ -f "$SCRCPY_BUNDLE_DIR/scrcpy.exe" ] || { echo "SCRCPY_BUNDLE_DIR に scrcpy の Windows 版を展開したフォルダーを渡してください（今: $SCRCPY_BUNDLE_DIR）" >&2; exit 1; }
[ -f "$ADB_BUNDLE_DIR/adb.exe" ] || { echo "ADB_BUNDLE_DIR に build-adb の成果物を展開したフォルダーを渡してください（今: $ADB_BUNDLE_DIR）" >&2; exit 1; }
rm -rf "$OUT"
mkdir -p "$OUT"
( cd "$ROOT/windows/ScrcpyLauncher" && dotnet publish -c Release -o "$OUT/app" -p:DebugType=none "-p:ScrcpyBundleDir=$(cygpath -w "$SCRCPY_BUNDLE_DIR")" "-p:AdbBundleDir=$(cygpath -w "$ADB_BUNDLE_DIR")" )
[ -f "$OUT/app/scrcpy/scrcpy.exe" ] || { echo "scrcpy が出力にありません" >&2; exit 1; }
[ -f "$OUT/app/droidwindow-helper.apk" ] || { echo "droidwindow-helper.apk が出力にありません（ヘルパーを先にビルドしてください）" >&2; exit 1; }
# 版はヘルパーの versionName に合わせる（exe のファイルバージョンは 1.0.0.0 のままで、版ごとに変わらないため）
VER="$(sed -n 's/.*versionName *"\([0-9.]*\)".*/\1/p' "$ROOT/android/app/build.gradle" | head -1)"
[ -n "$VER" ] || { echo "android/app/build.gradle の versionName が読めません" >&2; exit 1; }
"$ISCC" -Q "-DAppVersion=$VER" "-DSourceDir=$(cygpath -w "$OUT/app")" "-O$(cygpath -w "$OUT")" "$(cygpath -w "$ROOT/windows/installer/DroidWindow.iss")"
echo "-> $OUT/DroidWindow-Setup.exe"
