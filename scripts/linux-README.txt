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

To update, close the app and unpack the new archive in a fresh directory.
Copy the old data/ folder next to the new executable. Keep a backup.

See build-provenance.json and runtime/runtime-manifest.json for the source
revision and components. The FFmpeg libraries are LGPL-2.1-or-later.
The matching source ZIP and build scripts accompany this release at
https://github.com/Nexusov/scrcpy-seamless/releases
