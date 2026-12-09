# 使い方（個人版 0.1）

## ビルド

### Windows（`windows/`）
```powershell
$env:PATH += ";C:\Program Files (x86)\Microsoft Visual Studio\Installer"   # NativeAOT のリンカ探索に vswhere が要る
dotnet publish windows\ScrcpyLauncher -c Release -o windows\dist
```
→ `windows\dist\phonelaunch.exe`（単一ネイティブバイナリ、約 2.8MB）。初回起動で `%APPDATA%\scrcpy-launcher\config.json` を作る。

scrcpy を同梱するとき（Store 版など）は `-p:ScrcpyBundleDir=<scrcpy の Windows 版を展開したフォルダー> -p:AdbBundleDir=<自前ビルドの adb のフォルダー>` を付ける。`windows\dist\scrcpy\` に入り、設定の `scrcpyDir` が空（既定）ならそれを使う。adb は scrcpy に入っている Google のものを使わず、GitHub Actions の `build-adb`（`scripts/build/build-adb.sh`）で AOSP のソースからビルドしたものに差し替える（[STORE.md](STORE.md) §4）。`AdbBundleDir` が無いとビルドが止まる。同梱する scrcpy が、ライセンスを調べた版（`windows\scrcpy-bundle\scrcpy-files.sha256`）と違うときも止まる（scrcpy の版を上げたら [STORE.md](STORE.md) §4-2 の手順で更新する）。ヘルパーの APK が無いとき、正式な鍵で署名されていないときも止まる（先に android で `assembleRelease` を実行しておく。署名の確認は、手元で試すだけなら `-p:AllowDebugHelper=true` で外せる。[STORE.md](STORE.md) §5）。

### Android（`android/`）
```powershell
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
cd android; .\gradlew.bat assembleRelease
```
→ `android\app\build\outputs\apk\release\app-release.apk`（約 13KB）。`android\keystore.properties` があればその鍵で、無ければ debug 鍵で署名する。配るものは `.\gradlew.bat assembleRelease -PrequireReleaseKey` でビルドする（鍵が無ければ止まる。[STORE.md](STORE.md) §5）。

## 初回設定（一度だけ）

初めての起動（設定ファイルが無いとき）は、引数なし・`tray` のどちらでも「はじめに」の案内が開き、下の 1〜6 を状態を確かめながら進められる（`phonelaunch welcome`、トレイの「はじめにの案内…」でも開ける）。

1. スマホで開発者向けオプション → USB デバッグ と ワイヤレスデバッグ をオン
2. USB で PC に繋ぐ
3. `phonelaunch status` で端末が見えることを確認
4. `phonelaunch tray` でタスクトレイに常駐させ、トレイアイコンのメニューから
   - 「アプリを選ぶ…」：スマホのアプリ一覧を自動取得し、クリックで選んで保存 → スタートメニュー「Phone」にショートカットも作られる（外したものは消える）
   - 「Windows 起動時に開始」：スタートアップに登録／解除
   - 「設定…」（または `phonelaunch settings`）：起動時の常駐、画面オフの扱い、ナビゲーションバー、日本語入力の方式、タイムアウト、scrcpy のフォルダー、追加の接続先、追加の scrcpy オプションを画面で変える（それ以外の項目は「設定ファイルを開く」で config.json を直接編集）。scrcpy が見つからないときは起動時にこの画面が開く
5. （Wi-Fi で使うなら）一度だけペアリング: 状態ウィンドウの「Wi-Fi でペアリング…」を押し、スマホのワイヤレスデバッグ →「ペア設定コードによるデバイスのペア設定」に出る 6 桁のコードを入れる（IP とポートは mDNS で自動検出。ペアリング後そのまま Wi-Fi で接続）
6. ヘルパーを入れる: `adb install app-release.apk` → `phonelaunch grant`（権限付与と、貼り付け用のユーザー補助をオン。既存のユーザー補助は残る）
7. （家の外から Tailscale 経由で使うなら）USB 接続中に `phonelaunch tcpip`、「設定…」の「見つからないときに試す接続先」に `<tailnet IP>:5555`（config の `fallbackHosts`）

### ヘルパーの導入と状態確認

トレイの「接続状態・ヘルパー…」（または `phonelaunch info`）で、繋がっているスマホとヘルパーの状態を確認できる。
スマホのヘルパーが同梱の版（`Helper.BundledVersion`。`android/app/build.gradle` の versionName と合わせる）より古ければ、ここに「新しい版があります」と出る。アプリを開いたときにもトレイの通知で知らせる（トレイ起動中に 1 回）。
ヘルパーが入っていなければ「ヘルパーを入れる」（exe の隣の `scrcpy-helper.apk` を adb で入れる）→「権限を付与」の順に押す。
アプリのショートカットのアイコンはヘルパーから取得し `%LOCALAPPDATA%\scrcpy-launcher\icons\` に保存する。
PC で開いたアプリのウィンドウにも同じアイコンを使う（`icons\window\<パッケージ名>\` に scrcpy 用の `scrcpy.png` と `disconnected.png` を置き、環境変数 `SCRCPY_ICON_DIR` で scrcpy に渡す。scrcpy 5 は `SCRCPY_ICON_PATH` ではなくこの変数を読む）。

## 毎回

トレイアイコンをクリックしてアプリを選ぶか、スタートメニューのショートカットを開くだけ。トレイは接続を監視しない（メニューで選んだときだけ接続する）。接続順は USB → 接続済み TCP → mDNS（同一 LAN）→ fallbackHosts。

- ショートカット（`phonelaunch app <package>` など）から開いても、実際に scrcpy を起動するのはトレイ（WM_COPYDATA で依頼。トレイが動いていなければ起動して待つ）。トレイが見守るので、次の 2 つが使える
- 自動のつなぎ直し（`autoReconnect`、既定オン）: scrcpy が「端末との接続が切れた」（終了コード 2）で終わったら、5 秒おきに最大 1 分つなぎ直しを試し、つながったら同じものを開き直す。ウィンドウを閉じたとき（終了コード 0）と、開いてから 30 秒以内に切れたとき（開いては切れる、を繰り返さないため）は何もしない
- スマホとの通り道: アプリを開くたびに `adb reverse localabstract:scrcpyhelper_pc tcp:<トレイの待ち受けポート>` を張る。入口は adb がつながっている間残る（ウィンドウを閉じても消えない）。ヘルパーは用があるときだけここへつなぎ、合言葉（ヘルパーが作り、PC は adb の出力で受け取る）で互いを確かめてから送る（両方の乱数と見出しにかける HMAC-SHA256 のチャレンジ・レスポンス）。PC は 127.0.0.1 でだけ待ち受け、同時に受ける接続は 4 本まで。入口を作れなかったときはトレイの通知で 1 回知らせる
  - スマホの共有メニュー「PC にコピー」: 画像を PNG と DIB で PC のクリップボードに入れる（一辺 4096 を超える画像は縮める）
  - 通知（`forwardNotifications`、既定オフ）: スマホの通知を PC の通知に出す。設定画面で切り替えると、つながっているスマホにすぐ伝え（ヘルパーの設定と `cmd notification allow_listener` / `disallow_listener`）、アプリを開くたびにも合わせ直す。続いている通知・まとめの通知・同じ内容での出し直しは送らない。ロック画面で内容を隠す通知（アプリの指定と、Android 12 以降では利用者のアプリ・チャネルごとの設定）はアプリ名だけ送る。端末全体の「機密性の高い内容を隠す」はアプリから読めないので反映できない。PC につながっていない間の通知は送らない（ためない）

アプリのウィンドウを動かす・大きさを変えると、トレイがアプリごとに覚え（config の `pinnedApps[].window`、物理画素）、次は `--window-x/-y/-width/-height` で同じ場所に開く。設定画面の「ウィンドウの位置と大きさを覚えて…」でオフにできる。

## Android ヘルパーの動き

- 信頼する Wi-Fi（ヘルパーの画面で「今の Wi-Fi を信頼する」）ではワイヤレスデバッグをオン、ほかの Wi-Fi ではオフにする。Wi-Fi 名が読めないとき（位置情報オフ等）はオフ。一度も設定していない間は何も変えない
- Wi-Fi 名の取得に位置情報の権限が要る（`phonelaunch grant` で付与）

- 常駐しない。`BOOT_COMPLETED` で「Wi-Fi 接続時に起こして」と OS に登録（`registerNetworkCallback(PendingIntent)`）し、Wi-Fi 接続イベントで `adb_wifi_enabled=1` を書き戻すだけ
- 権限 `WRITE_SECURE_SETTINGS` は adb からしか付与できない（design.md §4）

## 入力と貼り付け（トレイ常駐中に有効）

- キーボードは物理キーボードとしてスマホへ送り、日本語変換はスマホ側の IME が行う
- 半角/全角キー: Windows の IME は切り替えず、スマホ側 IME の日本語／英数を切り替える
- Ctrl+Shift+S: 前面のアプリのウィンドウの表示部分を PNG で「ピクチャ\scrcpy-launcher」に保存し、PC のクリップボードにも入れる（画面に見えているものを写すので、ほかのウィンドウが重なっているとそれも写る）。このキーはスマホのアプリには届かない
- 録画: トレイの「録画して開く」（または `phonelaunch record [package]`）。scrcpy の `--record` で「ビデオ\scrcpy-launcher」に MP4 を書き、ウィンドウを閉じると保存が終わる。音声も入る（Android 11 以降）
- ピクチャ・ビデオを OneDrive などで同期している場合は、保存したファイルもそこへ送られる
- Ctrl+V: PC のクリップボードのテキストを、ヘルパーが入力欄へ直接書き込む（ロック中でも可）
- Ctrl+V（クリップボードが画像のとき）: PNG にして `adb push` → `content write` でヘルパーの `ImageProvider` に置き、ヘルパーが Android のクリップボードに入れて入力欄に貼り付けさせる。受け付けるかは貼り付け先のアプリしだい。ロック中は Android がクリップボードを読ませないため不可（PC に理由を表示）。スマホのクリップボードの中身は画像に置き換わる。ヘルパー 0.7.0 以降
- PC で開いている間は、ヘルパーがスマホを起こしたままにする（ロック画面中は Android が約 10 秒でスリープさせるため）。ウィンドウを閉じると自動で解除

## つながっているかの見分け方

- トレイのアイコンが灰色のときは、スマホとつながっていない。色がついていればつながっている
- アイコンにマウスを乗せるか、メニューを開くと先頭に「スマホとつながっています（USB / Wi-Fi）」などと出る。押すと接続状態の画面を開く
- トレイを起動した直後は「スマホを探しています…」。USB → すでにつながっているもの → 同じ Wi-Fi（ペアリング済みのスマホ）の順につなぎに行く。予備の接続先（Tailscale など）には、アプリを開いたときだけつなぐ
- その後は 15 秒ごとに状態を見る（自分からはつなぎに行かない。アプリを開くとつなぎ直す）。2 回続けて見えなかったら「切れた」とする
- つながった・切れたの通知は、5 分に 1 回まで

