# 使い方（個人版 0.1）

## ビルド

### Windows（`windows/`）
```powershell
$env:PATH += ";C:\Program Files (x86)\Microsoft Visual Studio\Installer"   # NativeAOT のリンカ探索に vswhere が要る
dotnet publish windows\ScrcpyLauncher -c Release -o windows\dist
```
→ `windows\dist\DroidWindow.exe`（単一ネイティブバイナリ、約 2.8MB）。初回起動で `%APPDATA%\scrcpy-launcher\config.json` を作る。

scrcpy を同梱するとき（Store 版など）は `-p:ScrcpyBundleDir=<scrcpy の Windows 版を展開したフォルダー> -p:AdbBundleDir=<自前ビルドの adb のフォルダー>` を付ける。`windows\dist\scrcpy\` に入り、設定の `scrcpyDir` が空（既定）ならそれを使う。adb は scrcpy に入っている Google のものを使わず、GitHub Actions の `build-adb`（`scripts/build/build-adb.sh`）で AOSP のソースからビルドしたものに差し替える（[STORE.md](STORE.md) §4）。`AdbBundleDir` が無いとビルドが止まる。同梱する scrcpy が、ライセンスを調べた版（`windows\scrcpy-bundle\scrcpy-files.sha256`）と違うときも止まる（scrcpy の版を上げたら [STORE.md](STORE.md) §4-2 の手順で更新する）。ヘルパーの APK が無いとき、正式な鍵で署名されていないときも止まる（先に android で `assembleRelease` を実行しておく。署名の確認は、手元で試すだけなら `-p:AllowDebugHelper=true` で外せる。[STORE.md](STORE.md) §5）。

#### インストーラー（Store を通さない版を配るとき）
```bash
SCRCPY_BUNDLE_DIR=<scrcpy を展開したフォルダー> ADB_BUNDLE_DIR=<adb-selfbuilt を展開したフォルダー> bash scripts/build/build-installer.sh   # Inno Setup 6 が要る
```
→ `build\installer\DroidWindow-Setup.exe`。管理者の権限は要らず、利用者ごとに `%LOCALAPPDATA%\scrcpy-launcher` に入る。入れる前に動いている DroidWindow を止め、フォルダーの中身（exe・同梱の scrcpy と adb・ヘルパーの APK・ライセンス）をまとめて入れ替える。exe だけを差し替えると、隣のヘルパーの APK が古いまま残り、ヘルパーの更新に失敗し続けるので、配るときはこれを使う。共有ドライブの exe を直接起動するのも避ける（起動時の警告、使用中で差し替えられない、ドライブが見えないと常駐できない）。映している画面は、入れ替えのときに閉じる。サイレント（`/VERYSILENT`）で入れても、終わったらトレイを起動し直す。設定（`%APPDATA%\scrcpy-launcher`）は、入れ替えでもアンインストールでも消さない。アンインストールは Windows の「設定 → アプリ」から。アンインストールで消えるのは、アプリのフォルダー、スタートメニューの DroidWindow フォルダー（ピン留めしたアプリのショートカットも）、ログイン時に起動するショートカット、アプリのアイコンの控え

### Android（`android/`）
```powershell
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
cd android; .\gradlew.bat assembleRelease
```
→ `android\app\build\outputs\apk\release\app-release.apk`（約 13KB）。`android\keystore.properties` があればその鍵で、無ければ debug 鍵で署名する。配るものは `.\gradlew.bat assembleRelease -PrequireReleaseKey` でビルドする（鍵が無ければ止まる。[STORE.md](STORE.md) §5）。
Gradle は JDK 21 で動かす（`android/gradle/gradle-daemon-jvm.properties`）。PATH の java が 25 以降だと、lint（`lintVitalAnalyzeRelease`）が JDK の版の文字列を読めずに落ちるため。版はちょうど 21 が要る（17 や 25 しか無いと「条件に合う JDK が無い」と止まる）。Gradle は、すでに入っている JDK 21（Android Studio の jbr・`~/.gradle/jdks`・Eclipse Adoptium など）を探して使い、自分でダウンロードはしない。Android Studio では、設定の「Gradle JDK」よりこの指定が優先される。

## 初回設定（一度だけ）

画面はひとつ（メイン画面）にまとめてある。左のタブで「ホーム」「アプリを選ぶ」「設定」「はじめに」を切り替える。
トレイアイコンを左クリックするとホームで開く（右クリックは、アプリ・スマホの画面・録画などすぐ使う項目のメニュー）。
コマンドからも開ける: `DroidWindow open`（常駐を始めてホームを開く。スタートメニューの「DroidWindow」はこれ）・`info`（ホーム）・`setup`（アプリを選ぶ）・`settings`（設定）・`welcome`（はじめに）。同時に開くのは 1 枚だけ（開いていれば前に出す）。
ホームには、接続状態・選んだアプリのボタン（12 個まで。ほかはトレイのメニューから）・「スマホの画面をそのまま表示」・スマホとヘルパーの状態が出る。

初めての起動（設定ファイルが無いとき）は、引数なし・`tray` のどちらでもメイン画面が「はじめに」のタブで開き、下の 1〜6 を状態を確かめながら進められる（`DroidWindow welcome`、メイン画面の「はじめに」タブでも開ける）。

1. スマホで開発者向けオプション → USB デバッグ と ワイヤレスデバッグ をオン
2. USB で PC に繋ぐ
3. `DroidWindow status` で端末が見えることを確認
4. `DroidWindow tray` でタスクトレイに常駐させ、メイン画面（トレイアイコンを左クリック）のタブから
   - 「アプリを選ぶ」：スマホのアプリ一覧を自動取得し、クリックで選んで保存（「元に戻す」で保存前に戻す） → スタートメニュー「DroidWindow」にショートカットも作られる（外したものは消える）
   - 「設定」（または `DroidWindow settings`）：起動時の常駐（スタートアップへの登録／解除）、画面オフの扱い、ナビゲーションバー、画面の言語（自動＝Windows に合わせる／日本語／English／简体中文。変えたら DroidWindow の再起動で反映。保存すると今すぐ再起動するかを聞き、「はい」ならトレイを起動し直す（開いている scrcpy のウィンドウはそのまま残るが、つなぎ直しやウィンドウの位置の記憶は新しいトレイでは引き継がない。初めての起動で scrcpy の場所を聞いているときは聞かず、次の起動から新しい言語になる）。スタートメニューの「スマホの画面」などの名前も新しい言語にする）、文字の入力の方式、タイムアウト、scrcpy のフォルダー、追加の接続先、追加の scrcpy オプションを画面で変える（それ以外の項目は「設定ファイルを開く」で config.json を直接編集）。「保存」してもタブはそのまま（「元に戻す」で保存してある値に戻す）。scrcpy が見つからないときは起動時にこのタブで開き、保存すると閉じて先へ進む
5. （Wi-Fi で使うなら）USB でつないだまま、ホームか「はじめに」の「Wi-Fi でつなぐ…」を押す。次の順に試す:
   - USB 越しに今の Wi-Fi をヘルパーの「信頼する Wi-Fi」に入れ（ヘルパー 0.9.9 以降）、ワイヤレス デバッグをオンにして、スマホの IP（wlan0）と、mDNS の接続の広告（`adb-<USB のシリアル>-…`）のポートで `adb connect` する（広告が見つからなければ `getprop service.adb.tls.port`）。USB で「常に許可」した鍵をスマホが Wi-Fi でも受け入れれば、ペアリングは要らない（未実測）。信頼する Wi-Fi に入れるのは、つながったときだけ。つながらずワイヤレス デバッグが元はオフだったときは、オフに戻す
   - つながらなければ、画面の QR コードをスマホの「ワイヤレス デバッグ」→「QR コードによるデバイスのペア設定」で読み取る（カメラアプリでは読めない。中身は `WIFI:T:ADB;…` で、カメラアプリには Wi-Fi の QR コードに見える）。「スマホで設定を開く」を押すと、adb でつながっているスマホの開発者向けオプションを、ワイヤレス デバッグの項目を目立たせて開く（`am start -a android.settings.APPLICATION_DEVELOPMENT_SETTINGS --es :settings:fragment_args_key toggle_adb_wireless`。ワイヤレス デバッグの画面そのものは公開されておらず、外から開けない）。つながっていないときは、ヘルパーの「ワイヤレス デバッグを開く（QR コード用）」で同じ画面を開ける。PC は mDNS で `_adb-tls-pairing` の広告（QR に入れた名前）を待ち、`adb pair` してつなぐ
   - カメラが使えなければ、「ペア設定コードによるデバイスのペア設定」に出る 6 桁のコードを入れる（今までどおり）
6. ヘルパーを入れる: `adb install app-release.apk` → `DroidWindow grant`（権限付与と、貼り付け用のユーザー補助をオン。既存のユーザー補助は残る）
7. （家の外から Tailscale 経由で使うなら）USB 接続中に `DroidWindow tcpip`、「設定」タブの「見つからないときに試す接続先」に `<tailnet IP>:5555`（config の `fallbackHosts`）

### ヘルパーの導入と状態確認

メイン画面のホーム（または `DroidWindow info`）で、繋がっているスマホとヘルパーの状態を確認できる。
スマホのヘルパーが同梱の版（`Helper.BundledVersion`。`android/app/build.gradle` の versionName と合わせる）より古ければ、トレイがスマホとつながったときに自動で更新する（PC でスマホの画面を使っている最中＝scrcpy が動いている間は更新しない。更新したらトレイの通知で知らせる）。更新できなかったとき（署名が違うなど）は、ホームに「新しい版があります」と出て、アプリを開いたときにトレイの通知でも知らせる（トレイ起動中に 1 回）。
ヘルパーが入っていなければ「ヘルパーを入れる」（exe の隣の `droidwindow-helper.apk` を adb で入れる）→「権限を付与」の順に押す。
アプリのショートカットのアイコンはヘルパーから取得し `%LOCALAPPDATA%\scrcpy-launcher\icons\` に保存する。
PC で開いたアプリのウィンドウにも同じアイコンを使う（`icons\window\<パッケージ名>\` に scrcpy 用の `scrcpy.png` と `disconnected.png` を置き、環境変数 `SCRCPY_ICON_DIR` で scrcpy に渡す。scrcpy 5 は `SCRCPY_ICON_PATH` ではなくこの変数を読む）。

## 毎回

トレイアイコンをクリックしてアプリを選ぶか、スタートメニューのショートカットを開くだけ。トレイは接続を監視しない（メニューで選んだときだけ接続する）。接続順は USB → 接続済み TCP → mDNS（同一 LAN）→ fallbackHosts。

- ショートカット（`DroidWindow app <package>` など）から開いても、実際に scrcpy を起動するのはトレイ（WM_COPYDATA で依頼。トレイが動いていなければ起動して待つ）。トレイが見守るので、次の 2 つが使える
- 自動のつなぎ直し（`autoReconnect`、既定オン）: scrcpy が「端末との接続が切れた」（終了コード 2）で終わったら、5 秒おきに最大 1 分つなぎ直しを試し、つながったら同じものを開き直す。ウィンドウを閉じたとき（終了コード 0）と、開いてから 30 秒以内に切れたとき（開いては切れる、を繰り返さないため）は何もしない
- スマホとの通り道: アプリを開くたびに `adb reverse localabstract:scrcpyhelper_pc tcp:<トレイの待ち受けポート>` を張る。入口は adb がつながっている間残る（ウィンドウを閉じても消えない）。ヘルパーは用があるときだけここへつなぎ、合言葉（ヘルパーが作り、PC は adb の出力で受け取る）で互いを確かめてから送る（両方の乱数と見出しにかける HMAC-SHA256 のチャレンジ・レスポンス）。PC は 127.0.0.1 でだけ待ち受け、同時に受ける接続は 4 本まで。入口を作れなかったときはトレイの通知で 1 回知らせる
  - スマホの共有メニュー「PC にコピー」: 画像を PNG と DIB で PC のクリップボードに入れる（一辺 4096 を超える画像は縮める）。共有画面の上にある Android の「コピー」ボタンはスマホのクリップボードに入れるだけで PC には届かない（バックグラウンドのアプリは Android 10 以降クリップボードを読めないので、ヘルパーからも拾えない）。そのため、PC の「はじめに」とヘルパーの「つなぎかた」で「PC にコピー」を選ぶよう案内している
  - 通知（`forwardNotifications`、既定オフ）: スマホの通知を PC の通知に出す。設定画面で切り替えると、つながっているスマホにすぐ伝え（ヘルパーの設定と `cmd notification allow_listener` / `disallow_listener`）、アプリを開くたびにも合わせ直す。続いている通知・まとめの通知・同じ内容での出し直しは送らない。ロック画面で内容を隠す通知（アプリの指定と、Android 12 以降では利用者のアプリ・チャネルごとの設定）はアプリ名だけ送る。端末全体の「機密性の高い内容を隠す」はアプリから読めないので反映できない。PC につながっていない間の通知は送らない（ためない）
    - PC の通知には、送ってきたアプリのアイコン（`icons\<package>.png`。無ければ adb でヘルパーから取って保存。待つのは 2 秒まで、間に合わなければトレイのアイコン）を大きく出す（`NIIF_USER | NIIF_LARGE_ICON`）
    - 押すと、そのアプリを PC で開く（選んでいないアプリも。ウィンドウの題名はアプリ名）。ヘルパー 0.9.3 以降は、通知に番号を付けて送り（PC が `CHANNEL` の `ntfid` で受け取れると伝えたときだけ。`NTF` の 6 つ目。古い PC は 5 つでないと捨てるため）、PC はアプリを開いてから `OPEN_NOTICE`（adb の broadcast）でその番号を送る。ヘルパーは覚えている通知の contentIntent（最近の 50 件。スマホで消えた通知は外す）を scrcpy の仮想ディスプレイ（いちばん新しいもの）で開き、押したら消える通知はスマホでも消す。Android の「裏からの画面の起動」の制限があるので、ヘルパーが送る側として明示的に許し（`MODE_BACKGROUND_ACTIVITY_START_ALLOWED`）、ヘルパーのユーザー補助がオン（PC でアプリを開いている間は自動でオン）のときに許される（Xperia / Android 17 で実測。オフでヘルパーの画面も出ていないときは止められ、アプリの最初の画面のまま）
    - Windows の「通知を押した」にはどの通知かの情報が無いので、押して動くのは最後に出した通知だけ

アプリのウィンドウを動かす・大きさを変えると、トレイがアプリごとに覚え（config の `pinnedApps[].window`、物理画素）、次は `--window-x/-y/-width/-height` で同じ場所に開く。設定画面の「ウィンドウの位置と大きさを覚えて…」でオフにできる。

## Android ヘルパーの動き

- 信頼する Wi-Fi（ヘルパーの画面で「今の Wi-Fi を信頼する」）ではワイヤレスデバッグをオン、ほかの Wi-Fi ではオフにする。Wi-Fi 名が読めないとき（位置情報オフ等）はオフ。一度も設定していない間は何も変えない
- Wi-Fi 名の取得に位置情報の権限が要る（`DroidWindow grant` で付与）

- 常駐しない。`BOOT_COMPLETED` で「Wi-Fi 接続時に起こして」と OS に登録（`registerNetworkCallback(PendingIntent)`）し、Wi-Fi 接続イベントで `adb_wifi_enabled=1` を書き戻すだけ
- 権限 `WRITE_SECURE_SETTINGS` は adb からしか付与できない（design.md §4）
- 表示言語（0.9.3 以降）: ヘルパーの画面の「言語 / Language / 语言」で、端末の設定に合わせる／日本語／English／简体中文を選ぶ。Android 13 以降はアプリごとの言語（`LocaleManager`、`res/xml/locales_config.xml`）なので、端末の設定の「アプリの言語」と同じもの。Android 12 までは選んだものを覚え、画面とサービス（PC で使用中の通知など）だけその言語にする

## 入力と貼り付け（トレイ常駐中に有効）

- キーボードは物理キーボードとしてスマホへ送り、変換はスマホ側の入力アプリ（IME）が行う（日本語・中国語の拼音・韓国語など、言語を問わない）
- Ctrl+Space: そのままスマホへ送る（スマホのキーボードの言語の切り替えに使える）
- 半角/全角キー: Windows の IME は切り替えず、スマホ側 IME の日本語／英数を切り替える
- Ctrl+Shift+S: 前面のアプリのウィンドウの表示部分を PNG で「ピクチャ\scrcpy-launcher」に保存し、PC のクリップボードにも入れる（画面に見えているものを写すので、ほかのウィンドウが重なっているとそれも写る）。このキーはスマホのアプリには届かない
- 録画: トレイの「録画して開く」（または `DroidWindow record [package]`）。scrcpy の `--record` で「ビデオ\scrcpy-launcher」に MP4 を書き、ウィンドウを閉じると保存が終わる。音声も入る（Android 11 以降）
- ピクチャ・ビデオを OneDrive などで同期している場合は、保存したファイルもそこへ送られる
- Ctrl+V: PC のクリップボードのテキストを、ヘルパーが入力欄へ直接書き込む（ロック中でも可）
- Ctrl+V（クリップボードが画像のとき）: PNG にして `adb push` → `content write` でヘルパーの `ImageProvider` に置き、ヘルパーが Android のクリップボードに入れて入力欄に貼り付けさせる。受け付けるかは貼り付け先のアプリしだい。ロック中は Android がクリップボードを読ませないため不可（PC に理由を表示）。スマホのクリップボードの中身は画像に置き換わる。ヘルパー 0.7.0 以降
- PC で開いている間は、ヘルパーがスマホを起こしたままにする（ロック画面中は Android が約 10 秒でスリープさせるため）。ウィンドウを閉じると自動で解除

## つながっているかの見分け方

- トレイのアイコンが灰色のときは、スマホとつながっていない。色がついていればつながっている
- アイコンにマウスを乗せるか、メニューを開くと先頭に「スマホとつながっています（USB / Wi-Fi）」などと出る。押すとメイン画面のホームを開く
- トレイを起動した直後は「スマホを探しています…」。USB → すでにつながっているもの → 同じ Wi-Fi（ペアリング済みのスマホ）の順につなぎに行く。予備の接続先（Tailscale など）には、アプリを開いたときだけつなぐ
- その後は 15 秒ごとに状態を見る（自分からはつなぎに行かない。アプリを開くとつなぎ直す）。2 回続けて見えなかったら「切れた」とする
- つながった・切れたの通知は、5 分に 1 回まで

