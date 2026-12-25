# アーキテクチャ早見表（DroidWindow）

> 「どこに何があるか」を 1 枚で把握するための文書。**構成を変えたら同じ PR で更新する**。
> 詳細な設計判断は各 § の該当ファイルに書き、ここには地図だけを置く。
> ※ ローカルツール・デスクトップアプリ等で DB やサーバープロセスが無い場合は、該当セクションを削除してよい。

## 1. 全体像

PC 版（Windows のトレイ常駐アプリ）が adb でスマホとつながり、scrcpy をアプリごとの仮想ディスプレイで起動して、スマホのアプリを PC のウィンドウとして開く。スマホのヘルパー（Android アプリ）は、貼り付け・画面のオン/オフ・信頼する Wi-Fi でのワイヤレス デバッグ・通知の転送・「PC にコピー」を受け持つ。インターネットとは通信しない（PC とスマホの間だけ）。

```
スタートメニュー / トレイ / メイン画面（DroidWindow.exe）
   │  コマンド（app <pkg> など）はトレイのプロセスに WM_COPYDATA で渡す
   ▼
トレイ（Tray.cs）── adb（USB / Wi-Fi のワイヤレス デバッグ）──▶ スマホ
   │                     ├ scrcpy（仮想ディスプレイでアプリを開く）
   │                     └ am broadcast / content write / app_process（ShellTool）──▶ ヘルパー（InfoReceiver・ImageProvider・ShellTool）
   │◀── 通り道（Channel：adb reverse の TCP）── ヘルパー（通知・PC にコピー）
   ▼
設定ファイル config.json（個人版: %APPDATA%\scrcpy-launcher\、Store 版: パッケージの LocalState\。§5）
```

## 2. プロセス・ビルドターゲット

| 対象 / プロセス | 役割 | ポート / 出力物 | 起動・ビルド方法 |
|---|---|---|---|
| DroidWindow.exe（トレイ） | 常駐・接続の見張り・アプリを開く・キーの横取り（Ctrl+V など）・通知 | なし（ローカルの adb サーバーは 5037） | `DroidWindow tray`（ログイン時はスタートアップ） |
| DroidWindow.exe（コマンド） | ショートカットから。トレイに渡すか、自分で開く | — | `DroidWindow open` / `app <pkg>` / `settings` など（docs/USAGE.md） |
| PC 版のビルド | exe | `dotnet publish` の出力 | `windows/ScrcpyLauncher` で `dotnet publish -c Release` |
| インストーラー | `DroidWindow-Setup.exe` | `build/installer/` | `scripts/build/build-installer.sh` |
| Microsoft Store 用の MSIX | `DroidWindow-<版>.msix`（署名しない。Store が署名する） | `build/msix/` | `scripts/build/build-msix.sh`（`docs/MSIX.md`） |
| ヘルパー | APK | `android/app/build/outputs/apk/release/` | `android` で `./gradlew :app:assembleRelease -PrequireReleaseKey` |
| 同梱の adb | adb.exe（mDNS 対応） | GitHub Actions の成果物 `adb-selfbuilt` | `.github/workflows/build-adb.yml`（`scripts/build/build-adb.sh`） |

## 3. 主要なフロー


1. ショートカットから `DroidWindow app <pkg>` が起動し、トレイが動いていればトレイに渡す（無ければ起動する）
2. トレイが adb でスマホを探す（USB → すでにつながっている Wi-Fi → ワイヤレス デバッグを mDNS で探す → 設定の「見つからないときに試す接続先」。最後のものは、トレイの起動直後の確認では試さない）
3. scrcpy を `--new-display` でアプリごとの仮想ディスプレイに起動し、ウィンドウの位置と大きさを戻す（WindowMemory）
4. ヘルパーの KeepAwakeService が、使っている間だけスマホを起こしておく（閉じたら SESSION_END の判定で必要なら PC が KEYCODE_SLEEP で画面を消す）。貼り付けと通知から開く処理は adb shell の app_process（ShellTool）が担当し、ヘルパーはユーザー補助サービスを持たない
5. 接続が切れたら、つなぎ直して開き直す（設定でオフにできる）

## 4. ディレクトリ構成

| パス | 内容 |
|---|---|
| `android/` | スマホのヘルパー（Java。画面は `MainActivity`、PC からの指示は `InfoReceiver`・`ImageProvider`・`ShellTool`（`app_process` で動く貼り付け・通知オープン補助）、常駐は `KeepAwakeService`（PC で使用中）と `WifiWatchService`（信頼する Wi-Fi の自動切替がオンのとき）、通知は `NotifyService`（電話の着信の見分け方は `CallGate`）、信頼する Wi-Fi は `Restorer`） |
| `windows/installer/` | 個人版のインストーラー（Inno Setup。`scripts/build/build-installer.sh` が作る） |
| `windows/msix/` | Microsoft Store 用の MSIX のマニフェストとアイコン（`docs/MSIX.md`） |
| `windows/ScrcpyLauncher/` | PC 版（C# NativeAOT・Win32 直呼び）。画面は `MainWindow.cs` の 1 枚（左のタブ＋右の中身）。タブの中身は各クラスが子パネル（`Win32.Panel`・WS_EX_CONTROLPARENT）として作る: ホーム＝`MainWindow`（接続状態・アプリのボタン）＋`StatusWindow`（ヘルパーの状態）、アプリを選ぶ＝`Picker`、設定＝`SettingsWindow`、はじめに＝`WelcomeWindow`。`PairWindow` だけは別のダイアログ。2 台以上のスマホ（使うスマホの選択・切る・つなぐ・一覧から外す）は `Phones.cs`、トレイの接続の見張りは `TrayStatus.cs`。Microsoft Store 版の体験版（Store のライセンスを読み、期限が来たらアプリを開かない・通知と「PC にコピー」を受け取らない）は `License.cs`（Store を通さない版は制限なし。試すときは環境変数 `DROIDWINDOW_LICENSE_SIM` に `trial:3` か `expired`。Store 版では `expired` だけが効く）。Tab/Enter は `MainWindow.DialogWindow` を `RunLoop` に渡して処理。トレイは `Tray.cs`（左クリックでメイン画面）、電話の着信を鳴っている間だけ知らせるのは `Ringer.cs`。ダークテーマ（色・フォント・自前で描くボタン/スイッチ/タブ/カード）は `Theme.cs`: `Win32.Child` が作るときに自動で合わせ、各ウィンドウプロシージャは最初に `Theme.Handle` を呼ぶ |
| `windows/ScrcpyLauncher.Tests/` | PC 版のテスト（外部のパッケージなしのコンソール。`dotnet run --project windows/ScrcpyLauncher.Tests`） |
| `windows/scrcpy-bundle/` | 同梱する scrcpy（v5.1）に入っているライブラリのライセンス文・版とソースの入手先・照合用の SHA-256（`dotnet publish` が `scrcpy\` に入れる。STORE.md（非公開の内部文書） §4-2） |
| `scripts/hooks/` | Git フック（pre-push） |
| `scripts/ops/` | 運用スクリプト（worktree 作成など） |
| `scripts/ci/` | CI とフックが共通で呼ぶ検査 |
| `scripts/build/` | 配るもののビルド。インストーラー（`build-installer.sh`）・MSIX（`build-msix.sh`）と、同梱する adb を AOSP のソースからビルドする手順（`build-adbwinapi.sh`・`build-adb.sh`・`patches/`（足すパッチ）・`licenses/`（パッケージに無いライセンス文）。adb は GitHub Actions の `.github/workflows/build-adb.yml` が呼ぶ。STORE.md（非公開の内部文書） §4） |

## 5. データ / 永続化（DB スキーマ・設定ファイル）


| テーブル / ファイル | 内容 | 主なキー / 形式 |
|---|---|---|
| `%APPDATA%\scrcpy-launcher\config.json` | 個人版の設定（選んだアプリ・ウィンドウの位置・言語など）。アンインストールしても残す。壊れていたら `config.json.broken` に移して既定で起動 | JSON（`Config.cs`） |
| `%LOCALAPPDATA%\Packages\Yuzuki17.DroidWindow_kn0j6kbt5hdxj\LocalState\` | Store（MSIX）版の設定 `config.json`（中身は個人版と同じ形）・アイコン `icons\`・個人版の設定を写した印 `config.imported`。初めての起動で、個人版の設定があれば 1 回だけ写す（`Config.ImportPersonal`）。アンインストールで Windows が消す（`docs/MSIX.md`） | JSON（`Config.cs`） |
| `%LOCALAPPDATA%\scrcpy-launcher\` | 個人版のインストール先（exe・ヘルパーの APK・`licenses\`・`scrcpy\`） | — |
| スマホの SharedPreferences | ヘルパーの設定（信頼する Wi-Fi・言語） | Android の SharedPreferences |

## 6. 環境変数


| キー | 用途 | 必須 | 未設定時の挙動 |
|---|---|---|---|
| `DROIDWINDOW_LANG` | テスト用: 画面の言語（ja / en / zh） | いいえ | 設定の言語、なければ Windows の表示言語 |
| `DROIDWINDOW_TEST_WORKH` | テスト用: 作業領域の高さを小さく見せる（メイン画面のスクロールを確かめる） | いいえ | 実際の作業領域 |
| `DROIDWINDOW_LICENSE_SIM` | テスト用: Store 版の体験版の状態を試す（`trial:3`＝体験中・残り 3 日（1〜30）、`expired`＝体験期間が終わった）。Store 版では `expired` だけが効く（`License.cs`） | いいえ | 本当のライセンス（Store を通さない版は制限なし） |
| `ADB_BUNDLE_DIR` / `SCRCPY_BUNDLE_DIR` | インストーラー・MSIX に同梱する adb（`build-adb.sh` の出力）/ scrcpy のフォルダー（`build-installer.sh`・`build-msix.sh`） | いいえ | `D:/gtmp/adb-mdns-built` / `D:/tools/scrcpy-win64-v5.1` |
| `ISCC` | Inno Setup 6 の `ISCC.exe` の場所（`build-installer.sh`） | いいえ | `C:\Program Files (x86)\Inno Setup 6\ISCC.exe` |
| `MAKEAPPX` | Windows SDK の `makeappx.exe` の場所（`build-msix.sh`） | いいえ | Windows Kits 10 の最新の版の `x64\makeappx.exe` |

## 表示言語

- PC 版: `windows/ScrcpyLauncher/L.cs`。日本語・英語・簡体字中国語。文字列を足すときは 3 言語とも `L.T(...)` に書く
- ヘルパー: `android/app/src/main/res/values`（英語・既定）・`values-ja`・`values-zh`。文字列を足すときは 3 つとも足す。選んだ言語は `Lang.java`（Android 13 以降は LocaleManager と `res/xml/locales_config.xml`。言語を足すときはここにも足す。Android 12 までは画面・サービスの attachBaseContext で `Lang.wrap`）
- ヘルパーのアイコン: `res/drawable/ic_launcher_foreground.xml`・`ic_launcher_monochrome.xml`（アダプティブアイコン。`res/mipmap-anydpi/ic_launcher*.xml` から参照）、`ic_stat_droidwindow.xml`（通知の小さいアイコン）。元は DroidWindow の SVG
- ストアの掲載文: STORE-LISTING.md（非公開の内部文書）
