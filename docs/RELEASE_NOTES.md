## Downloads

- [Linux x64 archive](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.1.0/scrcpy-seamless-2.1.0-linux-x64.tar.gz) — extract the folder, open a terminal there and run `./ScrcpySeamless.Desktop`
- [Windows x64 ZIP](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.1.0/scrcpy-seamless-2.1.0-win-x64.zip) — extract the whole ZIP and run `ScrcpySeamless.Desktop.exe`

Both packages include ADB, the matching Android server, the native mirror and
the .NET runtime. Keep the files together in a folder you can write to

## What's new in 2.1

**scrcpy Seamless now runs on Linux x64.** Connect by USB or pair over Wi-Fi
from the same control center you use on Windows. The Linux client runs as
your regular user and exits if its control center disappears

## Features

- Save a phone once and start the next session from its card
- Use **Automatic** with both routes saved to switch between USB and Wi-Fi.
  Choose **Wi-Fi only** to keep using Wi-Fi while charging
- Pick an app or mirror the whole screen. Press **Audio** to mute or unmute
  the PC during a session
- Customize colors, shortcuts and language. Open **Troubleshoot connection**
  to check why a saved phone isn't ready

## Linux compatibility

Built and tested on Ubuntu 24.04 x64 with an X11 display. Wayland desktops
need XWayland for the control center. Check Android USB permissions if your
phone is missing. On Ubuntu, the udev rules are in `android-sdk-platform-tools-common`

The floating mirror toolbar, live window previews and clipboard image OCR
are Windows features. On Windows and X11, **Sync on copy** can send copied
text to every phone you're controlling. On native Wayland, paste with **Ctrl+V**

Automated checks cover startup, process ownership and the mirror protocol.
This release has no physical-device verification of Linux video, input, audio
or USB handover

## Updating

On Windows, choose **Update available → Install and restart app**.
On Linux, the update button opens the release page. For a manual update on
either system, close the app, extract the new archive separately and copy your
old `data/` folder next to the new executable

[Dependency sources](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.1.0/scrcpy-seamless-2.1.0-dependency-sources.zip) · [Component licenses](https://github.com/Nexusov/scrcpy-seamless/blob/v2.1.0/THIRD_PARTY.md) · [Report a problem](https://github.com/Nexusov/scrcpy-seamless/issues/new/choose)
