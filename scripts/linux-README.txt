scrcpy Seamless for Linux x64

Extract the entire archive into a writable folder. Open a terminal there
and run ./ScrcpySeamless.Desktop as your normal user. The app needs an X11
display or XWayland. Keep runtime/ and the shared libraries with the app.

USB: Enable USB debugging, connect the phone and accept its prompt.
If the phone is missing, check your distribution's Android USB udev rules.
Wi-Fi: On Android 11 or later, enable Wireless debugging. Choose Set up Wi-Fi
and pair once. For a connection address use the main Wireless debugging page.

Sync on copy can share newly copied text with every connected, controllable
phone while you work in other apps on X11. To disable it, clear Sync on copy
in Settings > Mirroring > Control and save before starting a mirror.

Press Alt+F8 in a mirror to show or hide its toolbar. Keep ocr/ with
the app to recognize text locally from an image in Clipboard.

Choose Update available > Install and restart app to install a new version.
The app needs write access to the parent folder and space for a backup.
For a manual update, close the app, unpack a fresh copy and copy data/
next to the new executable. Keep the old copy until you check the new one.

See build-provenance.json and runtime/runtime-manifest.json for the source
revision and components. The FFmpeg libraries are LGPL-2.1-or-later.
The matching source ZIP and build scripts accompany this release at
https://github.com/Nexusov/scrcpy-seamless/releases
