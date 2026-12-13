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
  as if it were a PC app.

A small helper app on the phone (installed automatically during setup) keeps the
connection recoverable, so the setup stays a one-time thing.

## Who it is for

- People whose phones are not fully served by Microsoft Phone Link's app feature
  (including many **Xperia, Pixel and AQUOS** devices).
- scrcpy users who are tired of the manual connection steps before a single app opens.

## Requirements

- Windows 10 or 11
- Android 11 or later
- USB cable for the first setup, or the same Wi-Fi network for both devices

## Status

A paid Microsoft Store release (with a 7-day free trial) is in preparation.
The source code stays open here under the MIT License: you are free to build and use it
yourself. Buying it from the Store supports development and gives you signed builds and
automatic updates.

## Honest limitations

- First-time setup asks you to enable Wireless debugging on the phone (guided, one-time).
- Apps that protect their content (FLAG_SECURE — many banking and DRM video apps)
  show a black window. This is an Android restriction no tool can bypass.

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
- Website: https://droidwindow.honna-yuzuki.com/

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
- ダブルクリックで、そのアプリだけが PC のウィンドウとして開きます

詳しくは [docs/USAGE.md](docs/USAGE.md) と公式サイト https://droidwindow.honna-yuzuki.com/ を参照してください。

Microsoft Store で有料（7 日間の無料体験つき）で出す準備をしています。ソースコードは MIT ライセンスでここに公開したままにするので、自分でビルドして使うこともできます。

**名前とアイコンについて**: MIT ライセンスが許しているのはコードの利用で、名前とアイコンは含みません。「DroidWindow」の名前とアイコンは公式のアプリを示すものです。改造したものを配るときは、別の名前とアイコンにして、DroidWindow と誤解されないようにしてください。
