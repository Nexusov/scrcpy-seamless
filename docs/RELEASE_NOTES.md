## Downloads

- [Windows x64 ZIP](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.0.0/scrcpy-seamless-2.0.0-win-x64.zip) — extract the whole ZIP and run `ScrcpySeamless.Desktop.exe`

Requires Windows 11 x64 or Windows 10 x64 (build 19041 or newer).
ADB and the .NET runtime are included

## Features

scrcpy Seamless 2.0 adds a Windows control center to [scrcpy 5.1](https://github.com/Genymobile/scrcpy/releases/tag/v5.1).
You can set up a phone, choose what to mirror and manage running sessions
without opening a terminal

- **Switch connections in the same window.** In automatic mode, unplug the
  cable to reconnect over Wi-Fi. Plug it back in and the app returns to USB
  once the connection is stable. Expect a short pause during each switch
- **Save a phone once.** Pair over Wi-Fi with a QR code or six-digit code.
  Keep both connections in one profile and choose which one to use
- **Diagnose connection problems.** Open **Troubleshoot connection** to see
  whether the selected Wi-Fi address matches the one saved in your profile
- **Launch a favorite app.** Pick an app or the entire screen, then choose
  a preset for this session. Try **Gaming** for up to 60 FPS or
  **Presentation** to start muted
- **Control sound while mirroring.** Click **Audio** to mute playback on
  your PC without changing the phone volume or muting a recording.
  On Android 13 and later, you can capture just the selected app's audio
  if the app allows it
- **Start recording mid-session.** Click **Record MP4** on the toolbar and
  click again to finish. Clips go to your Windows Videos folder.
  A disconnect ends the clip
- **Capture a screenshot or a short GIF.** Use the mirror toolbar to save
  a PNG, copy the picture or record a silent GIF of up to 15 seconds.
  Press **Alt+F8** to hide or show the toolbar
- **See several phones at once.** Open the grid in **Sessions** and click
  a tile to bring that phone's window forward
- **Share the clipboard.** With **Sync on copy** enabled, copying text on
  Windows also puts it on the phone's clipboard, even in the background
- **Personalize the interface.** Follow the Windows theme or choose your
  own colors. Download just the language you need
- **Update from the app.** When an update is available, choose
  **Install and restart app** to keep your profiles and settings

![The Devices page with a phone connected over Wi-Fi and controls for apps, presets and audio](https://raw.githubusercontent.com/Nexusov/scrcpy-seamless/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/docs/images/devices.png)

## Your first connection

USB mirroring requires Android 5.0 or later. Wireless debugging and audio
forwarding need Android 11 or later

> [!IMPORTANT]
> **Sync on copy** is on by default. Even a password you copy can reach
> every phone you're controlling. To turn this off before you start, clear
> **Settings → Mirroring → Control → Sync on copy** and save

- **USB** — Turn on USB debugging, connect the phone and accept the prompt on it
- **Wi-Fi** — Turn on Wireless debugging and choose **Set up Wi-Fi**.
  If the phone remembers this PC, skip pairing. For a manual connection,
  close the pairing dialog and use the IP and port on the main Wireless
  debugging screen

For automatic switching, save both connections in the same profile,
select **Automatic (prefer USB)** and enable reconnect. Keep Wireless
debugging on. Choose **Wi-Fi only** if you just want to charge the phone

In **Devices**, choose **Start mirroring**. Use the same button to stop

## Updating the app

Check **Settings → Updates** for a new version. To update manually,
close the app and copy the entire `data/` folder into the freshly extracted
version. Keep your backup until you've checked your profiles and settings

[Setup guide](https://github.com/Nexusov/scrcpy-seamless#connect-a-phone) ·
[Discussions](https://github.com/Nexusov/scrcpy-seamless/discussions) ·
[Report a problem](https://github.com/Nexusov/scrcpy-seamless/issues/new)

scrcpy Seamless is an independent fork of scrcpy under Apache 2.0.
The `.sha256` files let you check the downloads.
[`scrcpy-seamless-2.0.0-dependency-sources.zip`](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.0.0/scrcpy-seamless-2.0.0-dependency-sources.zip) contains the matching sources
for FFmpeg (LGPL-2.1-or-later) and other [bundled libraries](https://github.com/Nexusov/scrcpy-seamless/blob/v2.0.0/THIRD_PARTY.md)
