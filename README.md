# scrcpy Seamless

Mirror and control your Android phone from Windows. Unplug the USB cable and
the mirror can reconnect over Wi-Fi in the same window. Plug it back in and
the app switches back to USB once the connection is stable.

[Downloads](https://github.com/Nexusov/scrcpy-seamless/releases) ·
[Connect a phone](#connect-a-phone) ·
[Switch between USB and Wi-Fi](#switch-between-usb-and-wi-fi) ·
[Build from source](docs/development/portable-packaging.md)

![Devices in scrcpy Seamless 2.0. A phone is connected over Wi-Fi and ready to mirror.](docs/images/devices.png)

## Get started on Windows x64

This page covers **Desktop 2.0**, currently a release candidate.
If your download contains `Start.vbs`, follow the
[1.0 guide](https://github.com/Nexusov/scrcpy-seamless/blob/v1.0.0/README.md).

1. From the [release assets](https://github.com/Nexusov/scrcpy-seamless/releases),
   pick the 2.0 ZIP ending in **`-win-x64.zip`**. The source archives are for developers.
2. Extract the **whole ZIP** to a new folder you can write to.
3. Open **`ScrcpySeamless.Desktop.exe`**. The folder includes ADB and the .NET runtime.

You need Android 5.0 or later for USB mirroring. Wireless debugging and audio
forwarding require Android 11 or later. You don't need root or a companion app.

> [!IMPORTANT]
> **Sync on copy** is on by default. Text you copy on the PC, including a
> password, can go to every phone you're controlling, even when its window is
> in the background. To turn this off before you start, open **Settings →
> Mirroring → Control**, clear **Sync on copy** and choose **Save changes**.

## Connect a phone

If **Devices** already shows your phone and **Start mirroring**, click it.
You can skip setup. The same button stops the session.

### USB

Enable **USB debugging** in the phone's **Developer options**. Connect a data
cable, unlock the phone and allow debugging for this PC. Select the phone in
**Devices**. If prompted, choose **Save this phone**.

If the phone doesn't appear, try **Find devices** after accepting the prompt.
Some cables only charge. Some phones need a USB driver from the manufacturer.

### Wi-Fi

Connect the phone and PC to the same network. On Android, open **Developer
options → Wireless debugging** and turn it on. In **Devices**, choose
**Set up Wi-Fi** or **Add phone**.

![Wi-Fi setup offers a QR code, a pairing code and a shortcut for an already paired phone.](docs/images/wifi-setup.png)

- For a **first connection**, choose **Show QR code** on the PC and **Pair device
  with QR code** on the phone. Scan the code. If you'd rather type the six
  digits, choose **Use a pairing code** instead.
- **Paired before?** Choose **Already paired? Connect instead** if the phone
  still lists this PC.

If the app asks for an address, close the pairing dialog on the phone.
Copy **IP address & port** from the main **Wireless debugging** screen.
The pairing dialog shows a different, temporary port.

Choose **Connect and save phone**. When the connection matches one phone,
the app can save the first profile and close setup. Choose **Start mirroring**.
If Android changes the port later, try **Find devices** and check
**Troubleshoot connection** before pairing again.

## Switch between USB and Wi-Fi

Save both connections in **one profile**. With the phone selected over USB,
open **Profiles** and choose the existing phone. Click **Use selected device**
to fill in the USB serial if it's missing. Check the Wi-Fi address, set
**Connection mode** to **Automatic (prefer USB)**, enable automatic reconnect
and choose **Save changes**. Keep Wireless debugging on.

Expect a short pause while the picture, sound and controls reconnect.
If you start on Wi-Fi, the app waits for a stable USB connection before
switching. An active toolbar recording postpones that switch.

Choose **Wi-Fi only** to keep streaming over Wi-Fi while charging.
Choose **USB only** if you want unplugging the cable to end the stream.

## During a session

- **Audio** mutes or restores playback on this PC. It leaves the phone volume
  and recording audio alone. If you disabled audio capture in Settings, enable
  it before starting a new session.
- **Record MP4** on the mirror toolbar saves a clip in your Windows Videos
  folder. Press it again to finish. A disconnect ends the clip.
- **Alt+F8** shows or hides the toolbar with the default shortcuts.
  To start with it hidden, clear **Show the toolbar when mirroring starts**
  in **Settings → Appearance** and save.
- **Sessions** lets you view multiple mirrors in a grid and pick a window.

## Picture and sound

Before starting, open **Entire screen** to pick an app, or **Standard** to
choose a preset. **Presentation** starts muted. **Gaming** allows up to 60 FPS.
These choices apply to one session.

For a slower Wi-Fi connection, try a lower bit rate. Open **Settings →
Mirroring**, press **Ctrl+F**, search for `video bit` and enter a value such
as `4M`. Choose **Save changes**. These settings apply to all profiles on
their next launch.

![Settings in the light theme with the search narrowed to Video bit rate.](docs/images/video-settings.png)

On Android 11, unlock the phone before starting if you want audio.
On Android 13 and later, you can request audio from just the selected app.
Some apps block capture.

## Updates and local data

Desktop checks for updates at startup. You can also use **Settings → Updates
→ Check for updates**. When an automatic update is available, choose
**Update available → Install and restart app**.

To update manually, close the app and extract the new ZIP to a fresh folder.
Copy the entire **`data/`** folder next to the new executable. It contains
your profiles, settings, colors and downloaded languages. Keep the old copy
until you've checked the new one. Earlier test builds labeled `2.0.0+…`
need a manual update.

Coming from 1.0? Keep that folder intact. You can set up the phone again or
[import your old settings](https://github.com/Nexusov/scrcpy-seamless/blob/9970d10aae79e2ad0600ef2f3bceaa4cda60c73e/docs/development/desktop-configuration.md#one-way-legacy-migration).

## About the project

scrcpy Seamless is an independent fork of
[Genymobile's scrcpy](https://github.com/Genymobile/scrcpy). Desktop 2.0 uses
[scrcpy 5.1](docs/upstream/BASELINE.md). The screenshots show the English
interface with a sample phone. Use the globe in the sidebar to download one
of 14 translations.

[Report a problem](https://github.com/Nexusov/scrcpy-seamless/issues) ·
[Contribute](https://github.com/Nexusov/scrcpy-seamless/blob/main/CONTRIBUTING.md) · [Documentation](docs/README.md) ·
[Changes from upstream](docs/CHANGES.md)

Licensed under [Apache 2.0](LICENSE).
[Third-party components](THIRD_PARTY.md) retain their own licenses.
The package uses FFmpeg under LGPL-2.1-or-later. Matching dependency sources
are in the `-dependency-sources.zip` asset on the same release.
