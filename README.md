# scrcpy Seamless

Mirror and control your Android phone from Windows or Linux. Unplug the USB cable and
the mirror can reconnect over Wi-Fi in the same window. Plug it back in and
the app switches back to USB once the connection is stable

**[Download for Windows and Linux](https://github.com/Nexusov/scrcpy-seamless/releases/latest)** · [Discussions](https://github.com/Nexusov/scrcpy-seamless/discussions) · [New issue](https://github.com/Nexusov/scrcpy-seamless/issues/new/choose) · [Report a bug][bug-report] · [Build from source](docs/BUILD.md)

[bug-report]: https://github.com/Nexusov/scrcpy-seamless/issues/new?template=bug_report.yml

## Table of contents

| Getting started | Mirroring | Help and updates |
| :--- | :--- | :--- |
| [Features](#features) · [Requirements](#requirements) | [Switch between USB and Wi-Fi](#switch-between-usb-and-wi-fi) | [Troubleshooting](#troubleshooting) |
| [Download and run](#download-and-run) | [Session controls](#session-controls) | [Updates and local data](#updates-and-local-data) |
| [Connect a phone](#connect-a-phone) · [USB](#usb) · [Wi-Fi](#wi-fi) | [Picture and sound](#picture-and-sound) | [About the project](#about-the-project) |

![A phone connected over Wi-Fi and ready to mirror](docs/images/devices.png)

## Features

- **Keep the same mirror window** when you [switch between USB and Wi-Fi](#switch-between-usb-and-wi-fi). The picture pauses briefly while the phone reconnects
- **Save each phone in a profile.** Pair by QR code or six-digit code, then choose USB, Wi-Fi or automatic switching
- **Mirror one app or the whole screen.** Pick a favorite app and a preset for this session without changing your saved settings
- **Control what you hear.** Mute playback on the PC while keeping the recording's audio. On Android 13 and later, you can request sound from one app
- **Capture a moment from the mirror toolbar.** Start an MP4 recording mid-session, save a screenshot or make a short GIF
- **Control several phones.** Use the live previews in **Sessions** to pick a mirror
- **Copy words from an image.** Open **Clipboard** and choose **Read text** to recognize text on this computer
- **Share text with your phone.** With **Sync on copy** enabled, new text you copy on Windows or X11 can reach every phone you're controlling
- **Customize the interface.** Choose colors, edit shortcuts and download just the language you need

## Requirements

- **Windows x64** — Windows 11 or Windows 10 (build 19041 or newer)
- **Linux x64** — Ubuntu 24.04 is the build and test environment. Use an X11 session or enable XWayland. Other distributions with compatible system libraries may work
- **Android** — Android 5.0 or later for USB mirroring. Wireless debugging and audio forwarding require Android 11 or later

## Download and run

Choose your archive under **Assets** on the [latest release](https://github.com/Nexusov/scrcpy-seamless/releases/latest)

**Windows** — Extract the whole **`-win-x64.zip`** to a new folder you can write to.
Open **`ScrcpySeamless.Desktop.exe`** in that folder

**Linux** — Extract the **`-linux-x64.tar.gz`** with your archive manager.
Open a terminal in the extracted folder and run

```sh
./ScrcpySeamless.Desktop
```

Run it as your usual user. If USB discovery fails, check your distribution's Android
[USB permissions](https://developer.android.com/studio/run/device). Ubuntu provides the udev rules in `android-sdk-platform-tools-common`

The app is portable. ADB and the .NET runtime are included. You don't need
root or a companion app on your phone

> [!IMPORTANT]
> **Sync on copy** is on by default. Text you copy on the PC, including a
> password, can go to every phone you're controlling, even when its window is
> in the background. To turn this off before you start, open **Settings →
> Mirroring → Control**, clear **Sync on copy** and choose **Save changes**

## Connect a phone

If your phone is already connected, go to **Devices** and choose
**Start mirroring**. The same button stops the session

### USB

Enable **USB debugging** in the phone's **Developer options**. Connect a data
cable, unlock the phone and allow debugging for this PC. Select the phone in
**Devices**. If prompted, choose **Save this phone**

### Wi-Fi

Connect the phone and PC to the same network. On Android, open **Developer
options → Wireless debugging** and turn it on. In **Devices**, choose
**Set up Wi-Fi** or **Add phone**

![Wi-Fi setup with QR, pairing code and an option for an already paired phone](docs/images/wifi-setup.png)

- For a **first connection**, choose **Show QR code** on the PC and **Pair device
  with QR code** on the phone. Scan the code. If you'd rather type the six
  digits, choose **Use a pairing code** instead
- **Paired before?** Choose **Already paired? Connect instead** if the phone
  still lists this PC

If the app asks for an address, close the pairing dialog on the phone.
Copy **IP address & port** from the main **Wireless debugging** screen.
The pairing dialog shows a different, temporary port

Choose **Connect and save phone**. When the connection matches one phone,
the app can save the first profile and close setup. Choose **Start mirroring**

## Switch between USB and Wi-Fi

Save both connections in **one profile**. With the phone selected over USB,
open **Profiles** and choose the existing phone. Click **Use selected device**
to fill in the USB serial if it's missing. Check the Wi-Fi address, set
**Connection mode** to **Automatic (prefer USB)**, enable automatic reconnect
and choose **Save changes**. Keep Wireless debugging on

Expect a short pause while the picture, sound and controls reconnect.
If you start on Wi-Fi, the app waits for a stable USB connection before
switching. An active toolbar recording postpones that switch

Choose **Wi-Fi only** to keep streaming over Wi-Fi while charging.
Choose **USB only** if you want unplugging the cable to end the stream

## Session controls

- **Audio** mutes or restores playback on this PC. It leaves the phone volume
  and recording audio alone. If you disabled audio capture in Settings, enable
  it before starting a new session
- **Record MP4** on the mirror toolbar saves a clip in your Videos folder.
  Press it again to finish. A disconnect ends the clip
- **Alt+F8** shows or hides the toolbar with the default shortcuts.
  To start with it hidden, clear **Show the toolbar when mirroring starts**
  in **Settings → Appearance** and save
- **Sessions** lets you view multiple mirrors in a grid and pick a window

On Linux, the control center opens mirrors through X11 or XWayland. Live
previews need the Composite, Render and X-Resource extensions. If the desktop limits
background clipboard access, focus the mirror and paste with **Ctrl+V**

## Picture and sound

Before starting, open **Entire screen** to pick an app, or **Standard** to
choose a preset. **Presentation** starts muted. **Gaming** allows up to 60 FPS.
These choices apply to one session

For a slower Wi-Fi connection, try a lower bit rate. Open **Settings →
Mirroring**, press **Ctrl+F**, search for `video bit` and enter a value such
as `4M`. Choose **Save changes**. These settings apply to all profiles on
their next launch

![Video bit rate in Settings with the dark theme enabled](docs/images/video-settings.png)

On Android 11, unlock the phone before starting if you want audio.
On Android 13 and later, you can request audio from just the selected app.
Some apps block capture

## Troubleshooting

- **Phone missing over USB?** Unlock it, accept the debugging prompt and
  choose **Find devices**. Try a data cable. Some cables only charge, and
  some phones need a USB driver from the manufacturer
- **Wi-Fi stopped working?** Android may have changed the connection port.
  Choose **Find devices** and check **Troubleshoot connection** before
  pairing again

## Updates and local data

The app checks for updates at startup. You can also use **Settings → Updates
→ Check for updates**. Choose **Update available → Install and restart app**.
The app verifies the download, closes active mirrors and restarts with your
settings. It keeps a backup of the previous version

**Upgrading from Linux 2.1?** Use the manual steps below once. You can install
future updates from inside the app

To update manually, close the app and extract the new archive to a fresh folder.
Copy the entire **`data/`** folder next to the new executable. It contains
your profiles, settings, colors and downloaded languages. Keep the old copy
until you've checked the new one

## About the project

scrcpy Seamless is an independent fork of
[Genymobile's scrcpy](https://github.com/Genymobile/scrcpy).
See [upstream compatibility](docs/upstream/BASELINE.md) for the version
used in this build

[Browse issues](https://github.com/Nexusov/scrcpy-seamless/issues) ·
[Report a vulnerability privately](https://github.com/Nexusov/scrcpy-seamless/security/advisories/new) ·
[Contribute](https://github.com/Nexusov/scrcpy-seamless/blob/main/CONTRIBUTING.md) · [Documentation](docs/README.md) ·
[Changes from upstream](docs/CHANGES.md)

Licensed under [Apache 2.0](LICENSE).
[Third-party components](THIRD_PARTY.md) retain their own licenses.
The package uses [FFmpeg](licenses/FFmpeg-LICENSE.md)
under [LGPL-2.1-or-later](licenses/FFmpeg-LGPL-2.1.txt). Matching dependency sources
are in the `-dependency-sources.zip` asset on the same release
