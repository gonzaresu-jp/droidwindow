# Security Policy

DroidWindow asks for sensitive access on the phone (USB / wireless debugging,
the WRITE_SECURE_SETTINGS permission, notification access). If you find a
security issue — for example a way for another app or a network peer to misuse
the helper or the PC app — please report it privately instead of opening a
public issue:

- Use GitHub's private vulnerability reporting:
  <https://github.com/gonzaresu-jp/droidwindow/security/advisories/new>

Please include what you found, how to reproduce it, and the versions of the
PC app and the phone helper. This is a small independent project, so replies
may take a few days.

## Scope notes

- DroidWindow has no servers and collects no data. Phone and PC talk
  directly (USB or your local network / VPN).
- The helper (0.9.21 and later) has no accessibility service. To paste and to
  open notifications, the PC briefly runs a tool from the helper APK as the
  adb shell user (`app_process`, `ShellTool`). Helpers up to 0.9.20 used an
  accessibility service while a PC session was active.
