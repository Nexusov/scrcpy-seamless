## Downloads

- [Linux x64 archive](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.2.0/scrcpy-seamless-2.2.0-linux-x64.tar.gz) — extract the folder, open a terminal there and run `./ScrcpySeamless.Desktop`
- [Windows x64 ZIP](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.2.0/scrcpy-seamless-2.2.0-win-x64.zip) — extract the whole ZIP and run `ScrcpySeamless.Desktop.exe`

**Coming from Linux 2.1?** Close the app, extract 2.2 into a new folder and
copy your old `data/` folder next to the new executable. You only need to
do this once. Future updates install from inside the app

## What's new since [2.1.0](https://github.com/Nexusov/scrcpy-seamless/releases/tag/v2.1.0)

- **Record from the Linux mirror window.** Press **Alt+F8** to show or hide
  the toolbar. Take a screenshot, save a short GIF or start an MP4 recording
  without restarting the session
- **See which phone is which.** Open **Sessions** for live previews of your
  Linux mirrors, even when another window covers them
- **Read text from a picture.** Copy an image and choose **Read text**
  in **Clipboard**. The Linux archive includes Tesseract and its language
  files. It reads English and your interface language locally
- **Install the next update in the app.** Choose **Update available → Install
  and restart app**. The Linux installer verifies the download, carries over
  your profiles, settings and languages, and keeps the previous version as
  a backup. Give the app write access to its parent folder

## Features

- Connect a phone over USB or pair it over Wi-Fi. Save both connections in
  one profile to switch between them in the same window
- Mirror a single app or the whole screen. **Audio** mutes the PC without
  changing the recording
- Use **Troubleshoot connection** if a saved phone isn't ready

## Before you start

The Linux build targets Ubuntu 24.04 x64 with X11 or XWayland. Live previews
require the Composite, Render and X-Resource extensions. **Sync on copy** can send
new text to every phone you're controlling. If your desktop restricts
background clipboard access, paste with **Ctrl+V**

The automated checks use isolated windows and processes. Physical phone
video, audio, input and USB handover haven't been retested for this release

[Dependency sources](https://github.com/Nexusov/scrcpy-seamless/releases/download/v2.2.0/scrcpy-seamless-2.2.0-dependency-sources.zip) · [Component licenses](https://github.com/Nexusov/scrcpy-seamless/blob/v2.2.0/THIRD_PARTY.md) · [Report a problem](https://github.com/Nexusov/scrcpy-seamless/issues/new/choose)
