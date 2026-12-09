# アーキテクチャ早見表（{{PROJECT_NAME}}）

> 「どこに何があるか」を 1 枚で把握するための文書。**構成を変えたら同じ PR で更新する**（AGENTS.md §12）。
> 詳細な設計判断は各 § の該当ファイルに書き、ここには地図だけを置く。
> ※ ローカルツール・デスクトップアプリ等で DB やサーバープロセスが無い場合は、該当セクションを削除してよい。

## 1. 全体像

{{ONE_PARAGRAPH_OVERVIEW}}

```
<!-- 主要な構成とデータの流れを図にする（テキストで十分） -->
<!-- Web サービス例: 利用者 → Frontend → API → DB / Worker → External -->
<!-- ローカル/デスクトップアプリ例: UI / CLI → Core Logic → OS API / ローカル設定ファイル -->
{{ARCHITECTURE_DIAGRAM}}
```

## 2. プロセス・ビルドターゲット

| 対象 / プロセス | 役割 | ポート / 出力物 | 起動・ビルド方法 |
|---|---|---|---|
| {{PROCESS_OR_TARGET}} | {{ROLE}} | {{PORT_OR_ARTIFACT}} | {{HOW_TO_START}} |

## 3. 主要なフロー

<!-- 例: 「起動から常駐監視まで」「入力ファイルを受け取って出力するまで」を番号付きで -->

1. {{STEP}}

## 4. ディレクトリ構成

| パス | 内容 |
|---|---|
| `{{DIR}}/` | {{DESCRIPTION}} |
| `site/` | 公開用の Web サイト（静的 HTML。導入ガイド・FAQ・プライバシーポリシー・ライセンス。Cloudflare Pages で公開（出力ディレクトリ `site`、ビルドなし、公開先 scrcpylauncher.honna-yuzuki.com）。公開の手順は `docs/SITE.md`） |
| `windows/scrcpy-bundle/` | 同梱する scrcpy（v5.0.1）に入っているライブラリのライセンス文・版とソースの入手先・照合用の SHA-256（`dotnet publish` が `scrcpy\` に入れる。`docs/STORE.md` §4-2） |
| `scripts/hooks/` | Git フック（pre-push） |
| `scripts/ops/` | 運用スクリプト（worktree 作成など） |
| `scripts/ci/` | CI とフックが共通で呼ぶ検査 |
| `scripts/build/` | Store 版に同梱する adb を AOSP のソースからビルドする（`build-adbwinapi.sh`・`build-adb.sh`・`patches/`（足すパッチ）・`licenses/`（パッケージに無いライセンス文）。GitHub Actions の `.github/workflows/build-adb.yml` が呼ぶ。`docs/STORE.md` §4） |
| `scripts/guard/` | エージェント用ガードの核・ルール・アダプタ（詳細は `docs/GUARD.md`） |
| `docs/agents/` | AGENTS.md の領域別の詳細 |

## 5. データ / 永続化（DB スキーマ・設定ファイル）

<!-- DB やローカル設定ファイルが無ければ削除可 -->

| テーブル / ファイル | 内容 | 主なキー / 形式 |
|---|---|---|
| {{TABLE_OR_CONFIG}} | {{DESCRIPTION}} | {{KEYS_OR_FORMAT}} |

## 6. 環境変数

<!-- 環境変数を使わないプロジェクトでは削除可 -->

| キー | 用途 | 必須 | 未設定時の挙動 |
|---|---|---|---|
| {{ENV_KEY}} | {{PURPOSE}} | {{REQUIRED}} | {{BEHAVIOR_WHEN_MISSING}} |

## 表示言語

- PC 版: `windows/ScrcpyLauncher/L.cs`。日本語・英語・簡体字中国語。文字列を足すときは 3 言語とも `L.T(...)` に書く
- ヘルパー: `android/app/src/main/res/values`（英語・既定）・`values-ja`・`values-zh`。文字列を足すときは 3 つとも足す
- ストアの掲載文: [STORE-LISTING.md](STORE-LISTING.md)
