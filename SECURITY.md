# Security Policy

DroidWindow asks for sensitive permissions on the phone (wireless debugging,
an accessibility service for paste and locking the screen, notification
access). If you find a security issue — for example a way for another app or
a network peer to misuse the helper or the PC app — please report it
privately instead of opening a public issue:

- Use GitHub's private vulnerability reporting:
  <https://github.com/gonzaresu-jp/droidwindow/security/advisories/new>

Please include what you found, how to reproduce it, and the versions of the
PC app and the phone helper. This is a small independent project, so replies
may take a few days.

## Scope notes

- DroidWindow has no servers and collects no data. Phone and PC talk
  directly (USB or your local network / VPN).
- The accessibility service is enabled only while a PC session is active and
  is turned off when the session ends.
