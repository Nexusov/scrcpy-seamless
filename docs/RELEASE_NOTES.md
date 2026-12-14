## scrcpy Seamless 2.0 for Windows x64

You can now start a mirror over Wi-Fi, plug in a USB cable for a game,
then unplug it and keep using the same window. In 1.0, switching back to
USB meant restarting the mirror.

**Download `scrcpy-seamless-2.0.0-win-x64.zip`** under Assets. Extract the
whole ZIP to a new folder and open **`ScrcpySeamless.Desktop.exe`**.
The app includes ADB and the .NET runtime.

![The new Devices page with a phone connected over Wi-Fi and the app, preset and audio controls below Start mirroring.](https://raw.githubusercontent.com/Nexusov/scrcpy-seamless/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/docs/images/devices.png)

### Your first connection

- **Over USB**, turn on USB debugging, connect the phone and accept the prompt on it.
- **Over Wi-Fi**, turn on Wireless debugging and choose **Set up Wi-Fi**. Pair by QR
  code or six-digit code. If the phone remembers this PC, skip pairing. For a
  manual connection, use the IP and port on the main Wireless debugging screen
  after closing the pairing dialog.

For automatic switching, save both connections in the same profile, select
**Automatic (prefer USB)** and enable reconnect. Keep Wireless debugging on.
Expect a brief pause during the switch. Choose **Wi-Fi only** if you just
want to charge the phone.

### What else changed

**Devices** replaces the launcher. Pick an app or mirror the whole screen.
Start and stop from the same button. Use **Audio** during a session to mute
the PC without muting a recording or changing the phone volume.

**Record MP4** saves a clip to your Windows Videos folder. A disconnect ends
the clip. Press **Alt+F8** to hide or show the toolbar. You can also start
with it hidden in **Settings → Appearance**.

If you use more than one phone, open **Sessions** to see the mirrors in a
grid. Click a tile to bring that window forward.

Desktop follows your Windows theme. The globe in the sidebar opens the
language list. English is included and 14 other languages are available
to download.

> [!IMPORTANT]
> **Sync on copy** starts enabled. Copied text can reach every phone you're
> controlling, even in the background. To opt out, clear **Settings →
> Mirroring → Control → Sync on copy** and save before starting a session.

### Upgrading

**Upgrading from 1.0?** Keep the old folder. Set up your phone in Desktop or follow
the [one-time import guide](https://github.com/Nexusov/scrcpy-seamless/blob/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/docs/development/desktop-configuration.md#one-way-legacy-migration).
The old launcher still works from its original folder.

**Using a 2.0 candidate?** Check **Settings → Updates**. For a manual update,
close Desktop and copy the entire `data/` folder into the freshly extracted
version. Keep your backup until you've checked your profiles and settings.

USB mirroring requires Android 5.0 or later. Wireless debugging and audio
forwarding need Android 11 or later. Capturing audio from one app requires
Android 13 or later and the app must allow capture.

[Setup guide](https://github.com/Nexusov/scrcpy-seamless/blob/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/README.md#connect-a-phone) ·
[Report a problem](https://github.com/Nexusov/scrcpy-seamless/issues)

scrcpy Seamless is an independent fork of [scrcpy 5.1](https://github.com/Genymobile/scrcpy/releases/tag/v5.1)
under Apache 2.0. The `.sha256` files let you check the downloads.
`scrcpy-seamless-2.0.0-dependency-sources.zip` contains the matching sources
for FFmpeg (LGPL-2.1-or-later) and other [bundled libraries](https://github.com/Nexusov/scrcpy-seamless/blob/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/THIRD_PARTY.md).
