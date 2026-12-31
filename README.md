# ByteHop

<img src="ByteHop.Android/Resources/mipmap-xxxhdpi/ic_launcher.png" alt="" width="96" align="right">

ByteHop transfers files between PC and phone over the local network: encrypted, with no cloud and no cable.
Runs on Windows, Linux and Android; the iPhone comes later.

## Features

- **Find devices:** Devices on the same Wi-Fi show up by themselves. If that fails, for example in a
  hotspot, connect by IP address.
- **Pair securely:** A connection needs a six-digit code shown on the other device, and someone there
  has to accept it. After that, everything is encrypted, and every device proves itself with its own key.
- **Exchange files:** Download and upload files and whole folders. Interrupted transfers can be
  resumed, and every file is checked with SHA-256 after the transfer. Both devices show progress and
  speed, either one can cancel, and the other device gets a notification once every file has arrived.
- **Stay in control:** Each device decides which folders it shares and whether others may upload or
  delete. Without "Automatic mode", every request has to be confirmed.
- **Delete safely:** Deleting only works in a time-limited delete mode that the other device has to
  allow. Deleted and overwritten files stay in the trash for 30 days.
- **Private stays private:** Hidden files and folders (such as `.ssh` or `AppData`) and ByteHop's own
  settings are never visible to other devices, not even inside a shared folder.
- **Keep track:** The log shows every session with all its transfers; click an entry for its details.

## Platforms

| System | Processors | File in the release |
|---|---|---|
| Windows | x64, x86, ARM64 | Installer `…-win-x64-Setup.exe` (or `win-x86`, `win-arm64`) |
| Linux | x64, ARM64 | `ByteHop-linux-x64.tar.gz` or `ByteHop-linux-arm64.tar.gz` (AppImage with install script) |
| Linux | ARM32 | `ByteHop-linux-arm`, one file without updates |
| Android 7 and later | ARM32, ARM64, x86, x64 | `ByteHop.apk` |

None of them needs an installed .NET. On Windows the installer asks for language and folder and offers
at the end to launch ByteHop and to put a shortcut on the desktop; ByteHop is then in the Start menu (and
so in the Windows search), and it is uninstalled under Settings › Apps. Allow the firewall for "Private
network" at the first start. On Linux, unpack the `.tar.gz` and run `sh install.sh` in it: it asks the same
questions, adds ByteHop to the application menu and puts `uninstall.sh` into the chosen folder.

**Updates:** Windows, Linux and Android update themselves from the GitHub releases. On the page **Updates**
(on a phone under **Settings** › **Updates**), **Check for updates** (Nach Updates suchen) finds a new version, and **Update now**
(Jetzt aktualisieren) installs it: on a computer ByteHop restarts by itself, on Android the system asks
first. With **Update at start** (Beim Start aktualisieren), off by default, a computer does this by itself
at every start. The ARM32 file is updated by hand.

## Usage

The [user manual](docs/manual.en.md) ([Handbuch auf Deutsch](docs/manual.de.md)) covers every task. In short:
the interface is in German or English (Settings › Language); the German labels are given in brackets.

1. Open ByteHop on both devices, both on the same network.
2. Under **Devices** (Geräte), tap **Connect** (Verbinden) next to the other device and choose who sees
   the shares.
3. Enter the code the other device shows, and accept (Annehmen) on the other device.
4. Under **Files** (Dateien), your device is on the left and the other one on the right: select, then
   download or upload.

Choose the folders others can see under **Shares** (Freigaben); everything else is under
**Settings** (Einstellungen).

## Building

Requirements: .NET 10 SDK, and for Android the Android workload with the Android SDK (for example
through Rider). For releases also the Velopack tool: `dotnet tool install -g vpk --version 1.2.161`. The
Inno Setup compiler for the Windows installer comes from NuGet by itself and needs no installation.

```powershell
dotnet test --project ByteHop.Core.Tests\ByteHop.Core.Tests.csproj   # tests
dotnet run --project ByteHop.Desktop                                  # run on the PC
powershell -ExecutionPolicy Bypass -File .\publish.ps1 1.2.0         # release 1.2.0 into releases\
```

`publish.ps1` builds every target with the given version. For trying out, it also puts every Windows and
Linux target as one file without installer into `releases\test\Debug` and `releases\test\Release`; these
start from anywhere and do not update. Single targets work too, for example
`.\publish.ps1 1.2.0 win-x64 android`. With `-Upload` it also puts the Windows and Linux packages into the
GitHub release `v1.2.0`; it needs a GitHub token with "contents: write" in `GITHUB_TOKEN`. The APK, the
Linux `.tar.gz` files and the ARM32 file from `releases\files` are attached to the release by hand; the
APK keeps the name `ByteHop.apk`, because the app looks for exactly that file when it updates itself. On the first run .NET downloads the
runtime packs for each target once.

## Structure

| Project | Contents |
|---|---|
| `ByteHop.Core` | Everything without UI: discovery, pairing, transfers, trash, log |
| `ByteHop.Core.Tests` | Tests for the core |
| `ByteHop` | Shared UI with Avalonia 12 |
| `ByteHop.Desktop` | Entry point for Windows and Linux |
| `ByteHop.Android` | Entry point for Android |

How it works inside is described in [CLAUDE.md](CLAUDE.md) (in German).

## License

ByteHop is licensed under the [MIT License](LICENSE). The components it builds on and their licenses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); what changed in each version is in [CHANGELOG.md](CHANGELOG.md).
