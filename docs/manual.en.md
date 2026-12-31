# ByteHop – User manual

ByteHop sends files between PC and phone over your own Wi-Fi: encrypted, with no cloud and no cable. This
manual walks through the tasks in order, from the first start to the trash.

[Deutsche Fassung](manual.de.md)

## Contents

1. [Installing](#installing)
2. [Connecting](#connecting)
3. [Sharing folders](#sharing-folders)
4. [Downloading and uploading](#downloading-and-uploading)
5. [Deleting and delete mode](#deleting-and-delete-mode)
6. [Trash](#trash)
7. [Log](#log)
8. [Settings](#settings)
9. [Updates](#updates)
10. [Frequently asked questions](#frequently-asked-questions)

## Installing

Every version's files are on the [releases page](https://github.com/eternaltestsystem/ByteHop/releases).

- **Windows:** Run `…-win-x64-Setup.exe` (`win-x86` on older PCs, `win-arm64` on ARM devices). The wizard
  asks for language and folder; at the end you choose whether ByteHop starts right away and whether a
  shortcut goes on the desktop. ByteHop is then in the Start menu. If the firewall asks at the first start,
  allow **Private networks**. To uninstall: Windows Settings › **Apps**.
- **Linux:** Download `ByteHop-linux-x64.tar.gz` (`linux-arm64` on ARM devices), unpack it and run
  `sh install.sh` in the folder. The script asks for language, folder, desktop shortcut and start, and adds
  ByteHop to the application menu. To uninstall: `sh uninstall.sh` in the chosen folder. For 32-bit ARM there
  is `ByteHop-linux-arm`: make it executable (`chmod +x`) and start it.
- **Android (version 7 and later):** Open `ByteHop.apk` and allow the installation. At the first start ByteHop
  asks for **access to all files**; without it, it can neither show folders nor save anything.

## Connecting

Both devices must be on the same network with ByteHop open.

1. The other devices show up by themselves on the **Devices** page, usually within a fraction of a second.
2. Tap **Connect** next to the device and choose who sees the shares:
   - **Only I see the shares:** You see the other device's folders, it does not see yours.
   - **We see each other:** Both see each other's shares.
3. The other device shows a **six-digit code**. Enter it on yours.
4. Tap **Accept** on the other device. From now on the connection is encrypted.

If a device does not show up, for example in a hotspot, tap **Enter IP address** and type the other device's
address (it looks like `192.168.178.23`).

**Warning sign:** A yellow triangle means something does not fit the device you know: another device uses the
same or a very similar name, it proves itself with another key than last time, or another device answered at
the address. Only connect if you know for sure which device it is, for example because it was set up anew.
**Do not warn again** hides the warning for this device.

Whoever tries to connect more than six times in a minute or enters a wrong code three times has to wait a
moment.

**Disconnect** ends the connection; both devices can do that.

## Sharing folders

Other devices only see folders you share.

1. Open the **Shares** page and tap **Share folder …**.
2. Choose the folder. **Remove** takes a share back.

Hidden files and folders (such as `.ssh` or `AppData`), half-received files and ByteHop's own data are never
visible to another device, not even inside a shared folder. System folders can only be downloaded from;
nobody can put anything there or delete anything.

## Downloading and uploading

On the **Files** page your device is on the left, the other one on the right.

- **Download:** Select files or folders on the right, open the target folder on the left and tap
  **← Download**.
- **Upload:** Select on the left, open the target folder on the right and tap **Upload →**. The other device
  must have **Allow upload** turned on.

Without **Automatic mode**, the other device asks for every transfer ("… wants to download files"). If a file
already exists, choose **Overwrite**, **Keep both** or **Skip**; one answer can cover all files in the folder.

During a transfer **both** devices show progress and speed, and either one can cancel. The device that was
asked shows a notification once every file has been transferred. Every file is checked with SHA-256
afterwards.

**Interrupted?** If a transfer breaks off, for example because the Wi-Fi was gone, ByteHop offers **Resume**
or **Discard** the next time you connect. It resumes where it stopped.

**Thumbnails:** On the PC the file list shows small previews of photos (JPEG, PNG, GIF, BMP and WebP); you can
turn this off in the settings.

## Deleting and delete mode

Deleting on another device only works in **delete mode**, so nothing disappears by accident.

1. The other device must have **Allow delete** turned on.
2. On the **Files** page, tap **Turn on delete mode …**. Without automatic mode, the other device has to agree.
3. For the set time (default: 5 minutes) you can delete there. **End delete mode** turns it off earlier.

Deleted files stay in the trash of the device they belong to for 30 days. An overwritten file goes there too.

## Trash

The **Trash** page (on the phone under **Settings**) shows everything deleted or overwritten on this device,
with the device that deleted it.

- **Restore** puts the file back where it was. If another file is there by now, you can restore it under a
  new name.
- **Delete for good** removes it at once, **Empty trash** removes everything.
- After 30 days ByteHop deletes by itself; the date is shown next to each item.

The trash cannot be turned off.

## Log

The **Log** page shows every connection with everything that happened in it: downloads, uploads, deletions,
and declined requests as well.

- Choose a session on the left; above the list, filter by action, result, period, device or file name.
- **Tap an entry** to see all its details: full file name, size, who started the action, result and reason,
  and the device with its computer name, system and device ID.
- **Delete session** removes one session, **Clear log** removes everything.

ByteHop never deletes real sessions by itself. Of requests that never became a connection, the newest
1,000 are kept.

## Settings

**What others may do on this device:**

| Setting | Meaning |
|---|---|
| Allow upload | Others may put files on this device. |
| Allow delete | Others may delete files in delete mode. |
| Automatic mode | Others may download, upload and delete without asking. Only turn it on if you trust every device on the network. |
| Delete mode duration | How long a delete mode lasts (1 to 60 minutes). |

Downloading from your shares is always allowed once you have accepted a connection.

**This device:**

| Setting | Meaning |
|---|---|
| Display name | How others see your device. Leave it empty to keep the random name. |
| Language | German or English. |
| Number of devices in list | How many devices the "Devices" page shows at most (20 to 1,000, default 250). |
| Thumbnails in the file list | PC only. |

## Updates

ByteHop updates itself from the releases page, on computers and phones:

- The page **Updates** (on a phone: **Settings** › **Updates**) shows the installed version. **Check for
  updates** tells you whether there is a new one, but does
  not download it yet.
- **Update now** downloads it and ends a running connection. On a computer ByteHop then installs it and
  restarts. On a phone Android asks whether to install the new version; the first time you have to allow
  ByteHop to install apps and then tap again.
- **Update at start** (computers only, default: off) does this by itself at every start.

The Linux ARM32 file is updated by hand. Your settings are always kept.

## Frequently asked questions

**The other device does not show up.**
Both must be on the same Wi-Fi with ByteHop open. Some routers keep devices apart ("guest network",
"client isolation"); then only another network helps. On Windows the firewall must allow ByteHop for
**Private networks**. If all else fails, use **Enter IP address**.

**Does ByteHop work over a VPN, for example in a company network?**
Partly. Devices usually do not show up by themselves there, because VPNs do not pass on the search on the
network (multicast). **Enter IP address** works if
- the VPN hands out private addresses (10.x.x.x, 172.16.x.x to 172.31.x.x or 192.168.x.x),
- it allows connections from device to device (many company VPNs block this; then only IT can help), and
- the firewall lets TCP port 47813 through. On Windows a company VPN often counts as a domain network, not a
  private network.

VPNs with addresses from 100.64.0.0/10, such as Tailscale, are not supported: mobile carriers use this range
too, so ByteHop does not accept connections there.

**What does the yellow triangle mean?**
See [Warning sign](#connecting). If in doubt, do not connect.

**Can someone on the same Wi-Fi see my files?**
No. Without your code and your **Accept** there is no connection, and even then the other device sees only
your shares. Everything is encrypted.

**How fast is ByteHop?**
As fast as network and storage allow: about 110 MB/s on gigabit Ethernet, more with 2.5 Gbit/s, typically 5 to
100 MB/s over Wi-Fi. Many very small files go slower than one large file, because each file is requested on
its own.

**Where do downloaded files go?**
Into the folder you opened on the left. On the phone this needs access to all files.

**The transfer broke off.**
Connect again; ByteHop offers **Resume**. Half-received files are kept for 7 days for that.

**I deleted something by mistake.**
On the device the file belongs to, open the **Trash** and tap **Restore**.
