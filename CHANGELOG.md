# Changelog

All notable changes to ByteHop. Versions follow [Semantic Versioning](https://semver.org/).

## [1.0.0] - 2026-12-31

The first release, for Windows (x64, x86, ARM64), Linux (x64, ARM64, ARM32) and Android 7 and later.

- Find devices on the same network by themselves (mDNS), or connect by IP address.
- Pair with a six-digit code and the other device's consent; afterwards everything is encrypted and every
  device proves itself with its own key. A warning shows when a device uses a known or look-alike name,
  another key or another device's address.
- Download and upload files and whole folders, as fast as the network allows. Interrupted
  transfers can be resumed, every file is checked with SHA-256, both devices show progress and speed, either
  one can cancel, and the device that was asked shows a notification when everything has arrived.
- Shares, upload and delete permissions per device; without automatic mode every request is confirmed.
- Delete only in a time-limited delete mode the other device allows; deleted and overwritten files stay in
  the trash for 30 days.
- Hidden files, half-received files and ByteHop's own data are never visible to other devices.
- Log of every session with details for each action.
- Installer wizard for Windows (language, folder, then launch and desktop shortcut) and install and uninstall
  scripts for Linux.
- Windows, Linux and Android update themselves from the GitHub releases.
- Interface in German and English; user manual in both languages.

[1.0.0]: https://github.com/eternaltestsystem/ByteHop/releases/tag/v1.0.0
