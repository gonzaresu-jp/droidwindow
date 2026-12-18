#!/usr/bin/env bash
# Microsoft Store に出す MSIX を作る（Windows SDK の makeappx.exe が要る）
# 出力: build/msix/DroidWindow-<版>.msix（署名しない。Store に出すと Microsoft が署名する）
# 先にヘルパーの APK を正式な鍵で署名付きビルドしておく（android/app/build/outputs/apk/release/app-release.apk。csproj が同梱する）
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/build/msix"
MAKEAPPX="${MAKEAPPX:-$(ls -d "/c/Program Files (x86)/Windows Kits/10/bin/"10.*/x64/makeappx.exe 2>/dev/null | sort -V | tail -1 || true)}"
[ -x "$MAKEAPPX" ] || { echo "makeappx.exe が見つかりません（Windows SDK を入れるか、MAKEAPPX で場所を渡してください）" >&2; exit 1; }
# scrcpy と自前ビルドの adb（mDNS 入り）を同梱する（docs/STORE.md §4 は非公開の内部文書）
SCRCPY_BUNDLE_DIR="${SCRCPY_BUNDLE_DIR:-D:/tools/scrcpy-win64-v5.0.1}"
ADB_BUNDLE_DIR="${ADB_BUNDLE_DIR:-D:/gtmp/adb-mdns-built}"
[ -f "$SCRCPY_BUNDLE_DIR/scrcpy.exe" ] || { echo "SCRCPY_BUNDLE_DIR に scrcpy の Windows 版を展開したフォルダーを渡してください（今: $SCRCPY_BUNDLE_DIR）" >&2; exit 1; }
[ -f "$ADB_BUNDLE_DIR/adb.exe" ] || { echo "ADB_BUNDLE_DIR に build-adb の成果物を展開したフォルダーを渡してください（今: $ADB_BUNDLE_DIR）" >&2; exit 1; }
# 版はヘルパーの versionName に合わせ、4 つ目は 0（Store は 4 つ目を使わない）。Store には前より大きい版しか出せない
VER="$(sed -n 's/.*versionName *"\([0-9.]*\)".*/\1/p' "$ROOT/android/app/build.gradle")"
VER="${VER%%$'\n'*}"
[[ "$VER" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "android/app/build.gradle の versionName が x.y.z の形ではありません（$VER）" >&2; exit 1; }
# 同梱するヘルパーの版と、PC 側が知っている版（Helper.BundledVersion）が違うと、更新の案内が出続ける
grep -q "BundledVersion = new(${VER//./, })" "$ROOT/windows/ScrcpyLauncher/Helper.cs" || { echo "windows/ScrcpyLauncher/Helper.cs の BundledVersion が versionName（$VER）と違います" >&2; exit 1; }
# 手元で試した登録（Add-AppxPackage -Register）が残っていると、そのファイルを消してしまうので先に止める
if powershell.exe -NoProfile -Command "if (Get-AppxPackage Yuzuki17.DroidWindow) { exit 1 }"; then :; else
  echo "DroidWindow（Yuzuki17.DroidWindow）が登録されています。Remove-AppxPackage で外してから作ってください" >&2; exit 1
fi
rm -rf "$OUT"
mkdir -p "$OUT"
# HelperVersion: 同梱する APK が この版でビルドしたものかを csproj が署名の記録（app-release.signing.txt）で確かめる
( cd "$ROOT/windows/ScrcpyLauncher" && dotnet publish -c Release -o "$OUT/app" -p:DebugType=none "-p:HelperVersion=$VER" "-p:ScrcpyBundleDir=$(cygpath -w "$SCRCPY_BUNDLE_DIR")" "-p:AdbBundleDir=$(cygpath -w "$ADB_BUNDLE_DIR")" )
[ -f "$OUT/app/scrcpy/scrcpy.exe" ] || { echo "scrcpy が出力にありません" >&2; exit 1; }
[ -f "$OUT/app/droidwindow-helper.apk" ] || { echo "droidwindow-helper.apk が出力にありません（ヘルパーを先にビルドしてください）" >&2; exit 1; }
cp -r "$ROOT/windows/msix/Assets" "$OUT/app/Assets"
sed "s/Version=\"0\.0\.0\.0\"/Version=\"$VER.0\"/" "$ROOT/windows/msix/AppxManifest.xml" > "$OUT/app/AppxManifest.xml"
grep -q "Version=\"$VER.0\"" "$OUT/app/AppxManifest.xml" || { echo "AppxManifest.xml の版を書き換えられませんでした" >&2; exit 1; }
# Git Bash が /o などをパスに変えないよう、- の形で渡す
"$MAKEAPPX" pack -o -d "$(cygpath -w "$OUT/app")" -p "$(cygpath -w "$OUT/DroidWindow-$VER.msix")"
echo "-> $OUT/DroidWindow-$VER.msix"
