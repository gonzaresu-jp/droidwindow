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
# android-tools の版（https://github.com/nmeum/android-tools/releases）。レシピの 37.0.0 から上げて使う。
# 上げるときは、本体と vendor の tar の SHA-256 も書き換える
ANDROID_TOOLS_TAG=37.0.1
ANDROID_TOOLS_SHA256=bf9647dd9cdfebf9540765c075c002b4a562bae911d226ef47be4db38a37cc03
ANDROID_TOOLS_VENDOR_SHA256=172a9a2eff15ab9c27dc690c90c7c3aa5f484789ae64afcccf45b9d5bd50c32f
# レシピに足すパッチ（scripts/build/patches/。入手先は SOURCES.txt と各ファイルの先頭に書く）:
#   adb-0029-protobuf-36-absl-log-macros.patch: protobuf 36 以降で adb のログのマクロが Abseil のものに
#   置き換わってビルドできない問題の修正。nmeum/android-tools の patches/adb/0029（コミット 9a1844a1）をそのまま使う
#   （37.0.1 で取り込み済みなら当てない）
#   adb-windows-include-fmt.patch: 37.0.1 の adb/client/adbusb/windows.cpp が fmt::format を使うのに fmt/format.h を
#   読み込んでおらず、Windows ではビルドできない。その 1 行を足す（このリポジトリで作ったもの）
ADB_PATCHES=(adb-0029-protobuf-36-absl-log-macros.patch adb-windows-include-fmt.patch)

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
# 下でレシピのフォルダーに cd するので、相対パスで渡されても使えるよう絶対パスにする
# （しないと、30 分ほどのビルドが終わったあとの AdbWinApi のコピーで止まる）
winapi="$(cd "$winapi" && pwd)"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "[build-adb] レシピを取得（msys2/MINGW-packages@${MINGW_PACKAGES_COMMIT}）"
git init -q "$work/recipes"
git -C "$work/recipes" fetch -q --depth 1 https://github.com/msys2/MINGW-packages "$MINGW_PACKAGES_COMMIT"
git -C "$work/recipes" checkout -q FETCH_HEAD -- mingw-w64-android-tools
cd "$work/recipes/mingw-w64-android-tools"

# レシピ（37.0.0）を、android-tools の最新の ${ANDROID_TOOLS_TAG} に上げ、mDNS（同じ Wi-Fi のスマホを自動で見つける仕組み。
# QR コードでのペアリングに要る）をオンにする。mDNS は Rust で書かれているので、Rust のクレートをまとめた vendor の tar も取る。
# Corrosion（CMake から Rust をビルドする道具）は android-tools に同梱のものを使う。
# pkgver は 37.0.0 のまま（AdbWinApi の配布物の URL に使われるため。その DLL は使わず、自前でビルドしたものを入れる）
echo "[build-adb] レシピを android-tools ${ANDROID_TOOLS_TAG}・mDNS ありに書き換え"
# MSYS2 の 0001-android-tools-cmake.patch（Windows でビルドするための CMake の修正）は 37.0.1 に当たらないので、
# 37.0.1 に合わせて書き直したもの（scripts/build/patches/msys2-0001-android-tools-cmake-37.0.1.patch）に差し替える
OLD_0001_SHA="$(sha256sum 0001-android-tools-cmake.patch | cut -d' ' -f1)"
cp "$here/patches/msys2-0001-android-tools-cmake-37.0.1.patch" 0001-android-tools-cmake.patch
NEW_0001_SHA="$(sha256sum 0001-android-tools-cmake.patch | cut -d' ' -f1)"
OLD_0001_SHA="$OLD_0001_SHA" NEW_0001_SHA="$NEW_0001_SHA" \
TAG="$ANDROID_TOOLS_TAG" SRC_SHA="$ANDROID_TOOLS_SHA256" VENDOR_SHA="$ANDROID_TOOLS_VENDOR_SHA256" perl -0pi -e '
  my $n = 0;
  $n += s/^_tag=\$\{pkgver\}$/_tag=$ENV{TAG}/m;
  $n += s/^(  "https:\/\/github\.com\/nmeum\/android-tools\/releases\/download\/\$\{_tag\}\/\$\{_realname\}-\$\{_tag\}\.tar\.xz"\n)/$1  "https:\/\/github.com\/nmeum\/android-tools\/releases\/download\/\${_tag}\/\${_realname}-\${_tag}-vendor.tar.xz"\n/m;
  $n += s/^noextract=\("\$\{_realname\}-\$\{_tag\}\.tar\.xz"\)/noextract=("\${_realname}-\${_tag}.tar.xz" "\${_realname}-\${_tag}-vendor.tar.xz")/m;
  $n += s/^sha256sums=\(\x27[0-9a-f]{64}\x27/sha256sums=(\x27$ENV{SRC_SHA}\x27\n            \x27$ENV{VENDOR_SHA}\x27/m;
  $n += s/^(  tar -xf "\$\{_realname\}-\$\{_tag\}\.tar\.xz" \|\| true\n)/$1  tar -xf "\${_realname}-\${_tag}-vendor.tar.xz" -C "\${_realname}-\${_tag}"\n/m;
  $n += s/^(      -DANDROID_TOOLS_USE_BUNDLED_LIBUSB=ON) \\$/$1 \\\n      -DANDROID_TOOLS_ADB_ENABLE_MDNS=ON \\\n      -DANDROID_TOOLS_USE_BUNDLED_CORROSION=ON \\/m;
  $n += s/^(makedepends=\(\n)/$1  "\${MINGW_PACKAGE_PREFIX}-rust"\n/m;
  $n += s/\x27$ENV{OLD_0001_SHA}\x27/\x27$ENV{NEW_0001_SHA}\x27/;
  die "PKGBUILD の書き換えが $n か所しか当たりません（8 か所のはず）。レシピが変わった可能性があります\n" unless $n == 8;
' PKGBUILD
# 調べるとき（ADB_BUILD_KEEP_GOING=1）は、失敗しても他の部分のビルドを続け、エラーをまとめて見られるようにする
if [ "${ADB_BUILD_KEEP_GOING:-}" = 1 ]; then
  perl -0pi -e 's/^(  "\$\{MINGW_PREFIX\}"\/bin\/cmake\.exe --build \.)$/$1 -- -k 0/m or die "cmake --build の行が見つかりません\n"' PKGBUILD
fi
grep -n "_tag=\|vendor.tar.xz\|ENABLE_MDNS\|BUNDLED_CORROSION\|-rust" PKGBUILD

echo "[build-adb] ソースの取得・照合・展開（依存パッケージは pacman で入れる）"
MINGW_ARCH=ucrt64 makepkg-mingw --syncdeps --noconfirm --cleanbuild --force --nobuild
srcroots=(src/android-tools-*/)
[ -d "${srcroots[0]}" ] || { echo "展開したソース（src/android-tools-*/）が見つかりません" >&2; exit 1; }
srcroot="$(cd "${srcroots[0]}" && pwd)"
# tar のシンボリックリンク（37.0.1 では core/include/utils → libutils/include/utils など 69 個）は、MSYS2 では
# 実体の写しとして展開される。リンク先がまだ展開されていないと空や古い写しになり、ヘッダーが足りずにビルドが止まる。
# 展開し終わったあとで、リンク先から写し直す（リンクの連鎖があるので 2 回。tar がリンク先の末尾に / を付けたものは最後）。
# レシピのパッチはこの前（makepkg の prepare）に当たるので、パッチが触るファイルがリンクなら止める（写し直しで消えるため）
echo "[build-adb] シンボリックリンクを、リンク先から写し直す"
links="$(tar -tvJf "android-tools-${ANDROID_TOOLS_TAG}.tar.xz" | awk '$1 ~ /^l/ {print $6 "\t" $8}')"
relink() {
  while IFS=$'\t' read -r l t; do
    [ -n "$l" ] || continue
    p="src/$l"; d="$(dirname "$p")"
    [ -e "$d/${t%/}" ] || { echo "  リンク先がありません: $l -> $t"; continue; }
    rm -rf "$p"; cp -r "$d/${t%/}" "$p"
  done <<< "$1"
}
link_files="$(grep -v '/$' <<< "$links" || true)"
link_dirs="$(grep '/$' <<< "$links" || true)"
for pf in 0001-android-tools-cmake.patch 0002-android-tools-vendor.patch 0003-fix-building-with-gcc-mingw.patch 0004-leave-wstat-as-is.patch 0005-missing-includes.patch; do
  for t in $(grep -E '^\+\+\+ ' "$pf" | awk '{print $2}' | sed 's#^b/##'); do
    if grep -qF "android-tools-${ANDROID_TOOLS_TAG}/$t"$'\t' <<< "$links"; then
      echo "[build-adb] レシピのパッチ $pf が触る $t はシンボリックリンクです（写し直しで変更が消える）" >&2; exit 1
    fi
  done
done
relink "$link_files"; relink "$link_files"; relink "$link_dirs"
for p in "${ADB_PATCHES[@]}"; do
  echo "[build-adb] パッチ: $p"
  # 当たるなら当てる。当たらず、逆向きになら当たるなら、上流で取り込み済みなので当てない。どちらでもなければ止める
  # （逆向きを先に試すと、行を足すだけのパッチは未適用でも「逆向きに当たる」と判定されることがあるため、この順にする）
  if patch -d "$srcroot/vendor/adb" -p1 -N --dry-run --fuzz=0 --batch -s -i "$here/patches/$p" >/dev/null 2>&1; then
    patch -d "$srcroot/vendor/adb" -p1 -N --fuzz=0 --batch -i "$here/patches/$p"
  elif patch -d "$srcroot/vendor/adb" -p1 -R --dry-run --fuzz=0 --batch -s -i "$here/patches/$p" >/dev/null 2>&1; then
    echo "[build-adb]   取り込み済みなので当てない"
  else
    echo "[build-adb]   当たりません: $p" >&2; exit 1
  fi
done

echo "[build-adb] ビルド"
MINGW_ARCH=ucrt64 makepkg-mingw --noextract --noconfirm --force
pkg=""
for p in ./*.pkg.tar.zst; do
  case "$p" in *-debug-*) continue ;; esac
  [ -f "$p" ] && { pkg="$p"; break; }
done
[ -n "$pkg" ] || { echo "ビルドしたパッケージ（*.pkg.tar.zst）が見つかりません" >&2; exit 1; }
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
# mDNS の Rust のクレート（adbmdns/vendor/ 以下。静的に組み込まれる）のライセンス文
# （windows-sys などは license-mit のように小文字で置くので、大文字と小文字を区別せずに探す。
#  クレートごとに 1 つも無ければ止める）
shopt -s nocaseglob
for d in "$srcroot"/vendor/adb/client/adbmdns/vendor/*/; do
  name="$(basename "$d")"
  n=0
  for f in "$d"LICENSE* "$d"LICENCE* "$d"COPYING* "$d"NOTICE* "$d"UNLICENSE*; do
    [ -f "$f" ] || continue
    mkdir -p "$out/licenses/android-tools/rust/$name"
    cp "$f" "$out/licenses/android-tools/rust/$name/"
    n=$((n + 1))
  done
  if [ "$n" = 0 ]; then
    # winapi-x86_64-pc-windows-gnu など、ライセンス文を同梱しないクレートがある（Cargo.toml の license だけ）。
    # そのときは Cargo.toml の名前・版・license を書き出す（同じ作者の winapi のライセンス文は winapi/ に入る）。
    # license も無ければ止める
    lic="$(grep -m1 -E '^license *=' "$d"Cargo.toml 2>/dev/null || true)"
    [ -n "$lic" ] || { echo "Rust のクレート $name のライセンス文が見つかりません" >&2; exit 1; }
    mkdir -p "$out/licenses/android-tools/rust/$name"
    { grep -m1 -E '^name *=' "$d"Cargo.toml; grep -m1 -E '^version *=' "$d"Cargo.toml; echo "$lic"
      grep -m1 -E '^authors *=' "$d"Cargo.toml || true
      echo "（このクレートはライセンス文を同梱していない。上の license の条件で使う。MIT と Apache-2.0 の文は ../winapi/ などにある）"
    } > "$out/licenses/android-tools/rust/$name/LICENSE-from-Cargo.toml.txt"
  fi
done
shopt -u nocaseglob
[ -d "$out/licenses/android-tools/rust" ] || { echo "mDNS の Rust のクレートのライセンス文が見つかりません" >&2; exit 1; }
# Rust の標準ライブラリ（std など。adb.exe に静的に入る）の著作権表示とライセンス文は、MSYS2 の rust パッケージの
# share/doc/rustc/ にある（COPYRIGHT-library.html が標準ライブラリの表示。条件は MIT と Apache-2.0）。どれか無ければ止める
mkdir -p "$out/licenses/rust-std"
for f in COPYRIGHT-library.html licenses/MIT.txt licenses/Apache-2.0.txt; do
  [ -f "/ucrt64/share/doc/rustc/$f" ] || { echo "Rust の標準ライブラリのライセンス文（/ucrt64/share/doc/rustc/$f）が見つかりません" >&2; exit 1; }
  cp "/ucrt64/share/doc/rustc/$f" "$out/licenses/rust-std/"
done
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
  echo "  ただし android-tools は ${ANDROID_TOOLS_TAG}（https://github.com/nmeum/android-tools/releases/tag/${ANDROID_TOOLS_TAG}）に上げ、mDNS をオンにした（-DANDROID_TOOLS_ADB_ENABLE_MDNS=ON。Rust のクレートは同じリリースの vendor の tar）"
  echo "  レシピの 0001-android-tools-cmake.patch は、37.0.1 に合わせて書き直した scripts/build/patches/msys2-0001-android-tools-cmake-37.0.1.patch に差し替えた  sha256=$(sha256sum "$here/patches/msys2-0001-android-tools-cmake-37.0.1.patch" | cut -d' ' -f1)"
  echo "  ソース（レシピの source= と sha256sums=。adbwinapi.zip はビルドに含まれるが、その DLL は同梱しない）:"
  MINGW_ARCH=ucrt64 makepkg-mingw --printsrcinfo | grep -E '^\s*(source|sha256sums) = ' | sed 's/^\s*/    /'
  echo "  足したパッチ（公開リポジトリ https://github.com/gonzaresu-jp/droidwindow/tree/main/scripts/build/patches 。配った版のパッチは消さない。下の sha256 で照合できる）:"
  for p in "${ADB_PATCHES[@]}"; do
    echo "    $p  sha256=$(sha256sum "$here/patches/$p" | cut -d' ' -f1)"
  done
  echo "    入手先: https://github.com/nmeum/android-tools/blob/9a1844a13b5519a879de88f1dcb1c06fcad15780/patches/adb/0029-protobuf-36-absl-log-macros.patch"
  echo "    adb-windows-include-fmt.patch と msys2-0001-android-tools-cmake-37.0.1.patch は DroidWindow で作ったもの（上の公開リポジトリにある。ビルドの手順は同じ場所の scripts/build/build-adb.sh）"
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
    # share/licenses/<名前>/ より下の階層は保つ（同じ名前のファイルが別のフォルダーにあると上書きされるため）
    while read -r f; do
      rel="${f#*/share/licenses/*/}"
      mkdir -p "$out/licenses/$owner/$(dirname "$rel")"
      cp "$f" "$out/licenses/$owner/$rel"
    done <<< "$lic"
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
# （echo の引数の中で動かすと、adb.exe が起動できなくても echo の結果で隠れて止まらないので、先に変数に受ける）
adb_ver="$(cd "$out" && PATH=/usr/bin ./adb.exe version)" || { echo "同梱したものだけでは adb.exe が動きません" >&2; exit 1; }
echo "[build-adb] 確認: ${adb_ver%%$'\n'*}"

# 各ファイルの SHA-256（ビルドのログにも残す。成果物は 14 日で消えるので、同梱したものと照合できるように）
( cd "$out" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum ) > "$work/SHA256SUMS"
mv "$work/SHA256SUMS" "$out/SHA256SUMS"
cat "$out/SHA256SUMS"
