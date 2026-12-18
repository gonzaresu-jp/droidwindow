# Microsoft Store（MSIX）版の検証結果

Store で売る計画の前提「MSIX の中からショートカットを作れるか」を確かめた記録。
2026-12-05、Windows 11（10.0.26300）、開発者モードでの登録（`Add-AppxPackage -Register windows/msix/AppxManifest.xml`）で実測。

## Store に出す MSIX の作り方（2026-12-13）

```bash
# 先に android で正式な鍵の assembleRelease を済ませておく（ヘルパーの APK を同梱するため）
bash scripts/build/build-msix.sh   # -> build/msix/DroidWindow-<版>.msix
```

- `windows/msix/AppxManifest.xml` の Identity（`Yuzuki17.DroidWindow`、`CN=CD663CE6-D8AF-4E09-A09B-F322006FC8B4`）と PublisherDisplayName（`Yuzuki17`）は Partner Center で予約した値（Store ID `9NC0GJDDTRMT`）。変えると Store に出せない
- 版はヘルパーの versionName（`android/app/build.gradle`）に 4 つ目の `0` を足したもの。Store には前に出した版より大きい版しか出せない
- 同梱する scrcpy と adb の場所は `SCRCPY_BUNDLE_DIR`・`ADB_BUNDLE_DIR` で変えられる（adb は mDNS 入りの自前ビルド）
- 作るたびに `build/msix/` を消して作り直す。makeappx の場所は `MAKEAPPX` で変えられる（既定は Windows SDK の一番新しい版）
- 版がヘルパーの `Helper.cs` の `BundledVersion` と違うときは止まる
- 署名はしない（Store が署名する）。手元で確かめるときは `build/msix/app` を別の場所に写し、その `AppxManifest.xml` を `Add-AppxPackage -Register`（開発者モード）で登録する。終わったら `Remove-AppxPackage` で外す（Store から入れるときに同じ名前のパッケージが残っていると邪魔になる。登録が残っていると build-msix.sh は止まる）
- 提出のとき: 制限付きの機能 `unvirtualizedResources` の理由を書く（個人版と設定を共有するため、`%APPDATA%\scrcpy-launcher` にだけ書く）。マニフェストに ja-JP・en-US・zh-CN があるので、Store の掲載情報は 3 言語ぶん要る（既定は日本語）。マニフェストの `uap:VisualElements` の `Description` は日本語の 1 つだけ（言語ごとに変えるには resources.pri（`ms-resource:`）を作る手順が要るため、今はしていない。Store の掲載文は Partner Center で言語ごとに書く）
- 同梱するヘルパーの APK は、署名の記録（`app-release.signing.txt`）の版が versionName と同じものに限る（csproj が `-p:HelperVersion` で確かめる。versionName を上げたら APK を作り直す）

## 結果

| 項目 | 結果 | 区分 |
|---|---|---|
| 既存フォルダー（スタートメニュー「Phone」・デスクトップ・スタートアップ）へのショートカット作成 | 本物の場所に出る | 実測 |
| アプリ本体が AppData に新しく作ったフォルダー | **仮想化される**（本物の場所に現れない） | 実測 |
| PowerShell（子プロセス）でフォルダーごと作る | 本物の場所に出る | 実測 |
| 設定 `%APPDATA%\scrcpy-launcher\config.json` | **仮想化される**。パッケージ内では別のコピーが見え、本物のファイルは更新されない | 実測 |
| ショートカットのリンク先を実行エイリアス（`%LOCALAPPDATA%\Microsoft\WindowsApps\phonelaunch.exe`）にする | エイリアスは登録され、パッケージとして起動できた | 実測 |
| ショートカットの削除を PowerShell で行う | 本物の場所から消える | 実測（署名済み） |
| アプリのアイコンを LocalState に置いて、エクスプローラーに表示されるか | 本物の場所に置かれ、ショートカットにアプリのアイコンが出る | 実測（署名済み） |
| StartupTask による自動起動 | 未確認（マニフェストに宣言のみ。有効化には WinRT の StartupTask API が要る） | — |

判定：**Store 版でもスタートメニューにショートカットを作れる**（作成・フォルダー作成とも PowerShell 側で行う前提）。
なぜ子プロセスの PowerShell が仮想化されないかの仕組みは未確認。Windows の更新で挙動が変わるリスクは残る。

## 署名済み MSIX での再確認（2026-12-05）

`makeappx pack` で作り、テスト用の自己署名証明書（`CN=gonzaresu-dev`、確認後に削除済み）で `signtool` 署名して `Add-AppxPackage` で通常インストール（`C:\Program Files\WindowsApps\` 配下）。

- スタートメニュー「Phone」・デスクトップ・スタートアップ・新規フォルダーの 4 か所すべてで、ショートカットが本物の場所に作られた（パッケージ外から確認）
- PowerShell での削除も本物の場所に反映された
- アイコンは `LocalState\icons` に実体があり、リンク先は実行エイリアス、表示されるアイコンはアプリ本来のもの
- `config.json` は開発者登録と同じく仮想化された（本物のファイルは更新されない）
- StartupTask の有効化と、作ったショートカットからの実起動は未確認

判定：開発者登録の結果は署名済みパッケージでも変わらない。Store 版でショートカットを作る方式はこのまま進めてよい。

## コードへの反映

- `Shortcut`：MSIX 版ではリンク先を実行エイリアスにする。フォルダー作成・削除も PowerShell 側で行う
- `Helper.IconFile`：MSIX 版ではアイコンをパッケージの `LocalState\icons` に置く（本物の場所で、エクスプローラーから見える）
- `AppPackage`：MSIX として動いているかを `GetCurrentPackageFamilyName` で判定（開発者登録ではパスに `WindowsApps` を含まないため、パスでは判定できない）

## 2026-12-08 のやり直し（設定の置き場所・起動時の常駐）

**前提の訂正**: 上の 2026-12-05 の確認は、Claude デスクトップアプリ（それ自体が MSIX）の中のシェルから行っていた。そのシェルからの `%APPDATA%` / `%LOCALAPPDATA%` は Claude のパッケージの領域に仮想化されていて、「本物の場所」を見ていなかった（`docs/agents/INCIDENTS.md` 2026-12-08）。「config.json は仮想化される／PowerShell の書き込みは本物側に届く」という食い違いもこれで説明がつく。スタートメニューのフォルダーは Claude 側でも仮想化されないので、ショートカットの結果はそのまま有効。

**確かめ方**: マニフェストで `FileSystemWriteVirtualization` を切った検証用パッケージを開発者登録し、`Invoke-CommandInDesktopPackage` でその中から本物の場所を見た。

| 項目 | 結果 | 区分 |
|---|---|---|
| `desktop6:FileSystemWriteVirtualization` を `disabled`（`rescap:unvirtualizedResources` 付き）にしたとき、パッケージから `%APPDATA%\scrcpy-launcher\config.json` への書き込み | 本物の場所に書かれた（同じく仮想化を切った別パッケージから見えた。Claude の中からは見えない） | 実測（開発者登録） |
| 同じ設定で、個人版の設定（本物の `%APPDATA%\scrcpy-launcher\config.json`）を Store 版の設定画面で開く | 個人版の値（scrcpy のフォルダー・アプリ一覧）がそのまま出た＝**移行の作業は要らない** | 実測（開発者登録、画面） |
| `desktop:StartupTask` に `uap10:Parameters="tray"` を付ける | 登録は通った（マニフェストとして受け付けられた） | 実測 |
| StartupTask でサインイン時にトレイとして起動するか（`tray` が渡るか） | **未確認**（Windows の設定でオンにしてからサインインし直す必要がある。`uap10:Parameters` を startupTask に付けられることの公式ドキュメント上の根拠も未確認） | — |
| Store 版の設定画面の「Windows の起動時に常駐するかを設定する…」 | 押すと Windows の設定（`ms-settings:startupapps`）を開く。設定のウィンドウはあったが、スタートアップの画面が出たかは目で確かめられていない | 一部実測 |

**決めたこと**
- 設定は個人版と同じ `%APPDATA%\scrcpy-launcher\config.json` に置く（AppData の書き込みの仮想化を切る）。個人版から移っても設定がそのまま使え、「設定ファイルを開く」の場所にも実体がある。代わりに、アプリを消しても設定は残る（個人版と同じ）
  - `rescap:unvirtualizedResources` は制限付きの機能なので、Store への提出時に理由の説明が要る（「個人版と設定を共有するため、アプリ自身のフォルダー `%APPDATA%\scrcpy-launcher` にだけ書く」）
- 起動時の常駐は、Store 版ではスタートアップフォルダーではなく StartupTask（引数 `tray`）にする。既定はオフ（`Enabled="false"`。利用者が選ばないうちに常駐させない。Store の審査でも説明しやすい）で、利用者が Windows の設定のスタートアップ アプリでオンにする。トレイのメニューと設定画面からは、その画面を開く。アプリを消すと StartupTask も消える

## 残る課題

- ~~設定ファイルの場所・個人版からの引き継ぎ~~ → 2026-12-08 に解決（上）
- ~~StartupTask の起動を見分ける仕組み~~ → `uap10:Parameters="tray"` で引数を渡す（上）。サインイン時の実際の起動は未確認
- 署名済み（Store 署名）のパッケージで、上の 2026-12-08 の結果をもう一度確かめる（署名の準備ができてから）
- 個人版でスタートアップフォルダーに作ったショートカットは、Store 版に移っても残る（両方入れていると二重に起動しうる。トレイは 1 つしか動かないので害は小さい）
- Store 版が PowerShell（子プロセス）で作ったスタートメニューのショートカット（`%APPDATA%\Microsoft\Windows\Start Menu\Programs\DroidWindow\*.lnk`）は、パッケージの外の本物の場所にあるので、アンインストールしても Windows は消さない（リンク先の実行エイリアスが無くなり、開けないショートカットが残る）。MSIX にはアンインストール時に処理を動かす仕組みが無いので、プライバシーポリシー（`site/*/privacy.html` の「情報の削除」）で、不要ならフォルダーを消すよう案内している。アプリ内で消す導線は未実装
