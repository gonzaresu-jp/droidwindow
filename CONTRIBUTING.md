# Contributing

Thanks for your interest in DroidWindow. This is a small independent
project, so please keep expectations accordingly: issues and pull requests
are read, but replies may take a few days.

## Reporting bugs

Use the [bug report template](https://github.com/gonzaresu-jp/droidwindow/issues/new/choose).
Phone model, Android version, connection type (USB or Wi-Fi), and the
DroidWindow version make a report actionable. For security issues, see
[SECURITY.md](SECURITY.md) instead of opening a public issue.

## Building

You need the .NET SDK (Windows app, published as a single NativeAOT binary)
and JDK 21 + the Android SDK (phone helper). Exact commands are in the build
section of [docs/USAGE.md](docs/USAGE.md) (Japanese). A real Android phone
(Android 11+) is needed to test most changes; there is no emulator setup.

## Pull requests

- Keep changes small and focused; one topic per PR.
- Say how you verified the change (which phone, Android version, USB/Wi-Fi).
- Update the docs in the same PR when behaviour changes.
- By contributing, you agree your contribution is licensed under the MIT
  License, the same as the project.

## Name and icon

The code is MIT, but the DroidWindow name and icon are not part of the
license. Forks are welcome; please ship them under a different name.
