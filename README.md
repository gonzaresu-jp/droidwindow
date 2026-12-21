# DroidWindow

**Your Android apps, in Windows windows.**

[![CI](https://github.com/gonzaresu-jp/droidwindow/actions/workflows/ci.yml/badge.svg)](https://github.com/gonzaresu-jp/droidwindow/actions/workflows/ci.yml) [![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

![A phone next to a laptop running DroidWindow, with the phone screen in its own window](site/img/hero-devices-1200.webp)

DroidWindow is a launcher for Windows that opens individual apps from your Android
phone in their own windows on your PC. It is built on [scrcpy](https://github.com/Genymobile/scrcpy),
but removes the connect-and-type ritual around it:

- Connect your phone once (USB or Wi-Fi). After that, DroidWindow finds it by itself —
  no IP addresses, no port numbers, no re-pairing after a reboot.
- Create shortcuts for your phone apps on the desktop, in the Start menu, or in Startup.
- Double-click a shortcut, and that app opens in its own resizable window,
  as if it were a PC app. Window position and size are remembered per app.

A small helper app on the phone (installed automatically during setup) keeps the
connection recoverable, so the setup stays a one-time thing.

## Features

- **Per-app windows** — each phone app gets its own virtual display, plus full
  mirroring when you want the whole phone screen.
- **Notifications on the PC** — phone notifications appear in Windows with the
  app icon; clicking one opens that app (off by default).
- **Clipboard both ways for images** — paste an image from the PC into a phone
  app, or send one from the phone's share menu to the PC clipboard. Text pasted
  on the PC is typed into the phone, even while it is locked.
- **Japanese / Chinese / Korean input** from your PC keyboard into the phone's IME.
- **Screenshots and recording** — Ctrl+Shift+S saves a screenshot to Pictures
  and the clipboard; sessions can be recorded to MP4 with audio.
- **Lightweight** — a single NativeAOT binary (~2.8 MB) and a ~13 KB phone
  helper. Measured idle use is about 0.1% of one CPU core and 52 MB on the PC;
  see the [comparison and measurements](https://droidwindow.app/)
  on the website.

## Who it is for

- People whose phones are not fully served by Microsoft Phone Link's app feature
  (including many **Xperia, Pixel and AQUOS** devices).
- scrcpy users who are tired of the manual connection steps before a single app opens.

## Requirements

- Windows 10 version 2004 or later, or Windows 11
- Android 11 or later
- USB cable for the first setup, or the same Wi-Fi network for both devices

## Status

Available on the [Microsoft Store](https://apps.microsoft.com/detail/9NC0GJDDTRMT) (¥820, with a 7-day free trial).
The source code stays open here under the MIT License: you are free to build and use it
yourself. Buying it from the Store supports development and gives you signed builds and
automatic updates.

## Honest limitations

- First-time setup asks you to enable Wireless debugging on the phone (guided, one-time).
- Apps that protect their content (FLAG_SECURE — many banking and DRM video apps)
  show a black window. This is an Android restriction no tool can bypass.
- On Android 12 and earlier, apps cannot be shown while the phone is locked.

## Building it yourself

You need the .NET SDK (for the Windows app, published as a single NativeAOT
binary) and JDK 21 + the Android SDK (for the phone helper). The exact
commands, including how the bundled scrcpy/adb are assembled, are in the
build section of [docs/USAGE.md](docs/USAGE.md) (Japanese).

## Support

Bug reports and questions: [GitHub Issues](https://github.com/gonzaresu-jp/droidwindow/issues).
Please include your phone model, Android version, and how the phone is
connected (USB or Wi-Fi). For security issues, see [SECURITY.md](SECURITY.md).

## Documentation

- Usage guide: [docs/USAGE.md](docs/USAGE.md)
- Architecture: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- MSIX packaging: [docs/MSIX.md](docs/MSIX.md)
- Website: https://droidwindow.app/

## License

DroidWindow itself is released under the MIT License (see [LICENSE](LICENSE)).
It builds on scrcpy (Apache License 2.0) and includes components under their own
licenses; see `windows/scrcpy-bundle/licenses/` and the website's license page.

### Name and icon

The MIT License covers the code, not the name or the icon. "DroidWindow" and the
DroidWindow icon identify the official app. If you distribute a modified version,
please give it a different name and icon, and do not present it as DroidWindow.

DroidWindow is an independent project and is not affiliated with Genymobile or the
scrcpy project. Android is a trademark of Google LLC. Windows is a trademark of the
Microsoft group of companies.

---

## 日本語

DroidWindow は、Android スマホのアプリを Windows の個別ウィンドウで開くランチャーです。
scrcpy を土台に、「接続の儀式」と「アプリを開く手間」を消すことに絞っています。

- 接続は初回だけ。あとは自動で端末を見つけ、再起動のあともつながります
- スマホのアプリのショートカットをデスクトップ／スタートメニュー／スタートアップに置けます
- ダブルクリックで、そのアプリだけが PC のウィンドウとして開きます。位置と大きさはアプリごとに覚えます

### できること

- **アプリごとのウィンドウ** — スマホの画面全体のミラーリングもできます
- **通知を PC に転送** — アプリのアイコン付きで Windows に表示され、クリックでそのアプリが開きます（既定はオフ）。電話の着信は、鳴っている間だけ PC でも着信音で知らせます（ヘルパー 0.9.20 以降）
- **画像のクリップボード連携** — PC からスマホのアプリへ画像を貼り付け、スマホの共有メニューから PC のクリップボードへ送れます。PC で貼り付けたテキストは、ロック中でもスマホに入力されます
- **PC のキーボードで日本語入力** — スマホの IME にそのまま入力できます
- **スクリーンショットと録画** — Ctrl+Shift+S でピクチャとクリップボードに保存、音声付き MP4 録画もできます
- **軽さ** — PC 版は単一の NativeAOT バイナリ（約 2.8 MB）、スマホ側ヘルパーは約 13 KB。待機時の実測は CPU 1 コアの約 0.1%、メモリ 52 MB です。比較表と実測値は[公式サイト](https://droidwindow.app/)にあります

### 対象と動作環境

- Phone Link のアプリ表示が使えない機種（**Xperia、Pixel、AQUOS** など）の人、scrcpy の手作業に疲れた人向けです
- Windows 10 バージョン 2004 以降、または Windows 11
- Android 11 以降
- 初回設定用の USB ケーブル、または PC とスマホが同じ Wi-Fi ネットワーク

### 状態と制限

[Microsoft Store](https://apps.microsoft.com/detail/9NC0GJDDTRMT) で有料（¥820、7 日間の無料体験つき）で出しています。ソースコードは MIT ライセンスでここに公開したままにするので、自分でビルドして使うこともできます。Store で買うと、署名済みビルドと自動更新が付きます。

- 初回設定では、スマホの「ワイヤレスデバッグ」を有効にする必要があります（案内付き、一度だけ）
- 画面保護のあるアプリ（銀行や DRM 動画など、FLAG_SECURE）は黒い画面になります。Android の制限で、どのツールでも回避できません
- Android 12 以前では、スマホのロック中にアプリを表示できません

詳しくは [docs/USAGE.md](docs/USAGE.md) と公式サイト https://droidwindow.app/ を参照してください。不具合や質問は [GitHub Issues](https://github.com/gonzaresu-jp/droidwindow/issues) へ（機種、Android バージョン、接続方法を添えてください）。

**名前とアイコンについて**: MIT ライセンスが許しているのはコードの利用で、名前とアイコンは含みません。「DroidWindow」の名前とアイコンは公式のアプリを示すものです。改造したものを配るときは、別の名前とアイコンにして、DroidWindow と誤解されないようにしてください。
