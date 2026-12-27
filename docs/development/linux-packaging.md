# Linux x64 package

The Linux archive contains the Avalonia control center, a self-contained
.NET runtime, the native machine client, the Android server built from this
checkout and a private copy of ADB. Build on Ubuntu 24.04 x86-64. The app
needs X11 or XWayland, executable files on a writable filesystem, procfs and
`pidfd_open`. Other distributions and older glibc versions are unverified.

## Build and verify

Use a clean checkout, the SDK in [global.json](../../global.json), JDK 17,
Android platform 36 and build tools 36.0.0. Set `JAVA_HOME` and
`ANDROID_HOME` to those toolchains. Install the apt dependencies in the
Linux job of [the workflow](../../.github/workflows/test.yml). From the
repository root run

```sh
bash scripts/package-linux.sh
```

[Packaging](../../scripts/package-linux.sh) creates an isolated build
directory in `work/` and writes the verified tarball and SHA-256 file under
`dist/portable/`. The script requires a free destination. Use a fresh checkout
for a second build. Archive extraction must preserve executable modes.
The top-level executable is `ScrcpySeamless.Desktop`. The app stores profiles
and settings under its own `data/` and never runs the Windows updater.

## Inputs and ownership

- The [dependency build](../../scripts/build-linux-deps.sh) verifies SDL,
  FFmpeg and dav1d source archives before compilation. The bundled FFmpeg
  libraries use a position-independent static dav1d and system zlib.
  For an offline rebuild of those libraries, put the three matching source
  archives from the release companion into a fresh directory, then pass that
  directory to the dependency script
- Meson builds the native client in portable mode. USB mirroring uses ADB.
  AOA, OTG and V4L2 are disabled. The Linux client and its shared libraries
  locate each other via `$ORIGIN`
- The server comes from the same checkout using Gradle dependency verification.
  [The catalog](../../scripts/portable-runtime-linux-x64.json) pins the Linux
  Platform-Tools archive, ADB, its notice and the two images. Staging copies
  named artifacts into a new directory without user profiles or keys
- The Linux manifest records SHA-256 hashes of runtime files. Its two source
  fingerprints hash NUL-delimited recursive Git tree listings selected by
  [staging](../../scripts/stage-linux.py). The manifest checks consistency.
  Authenticate downloaded archives separately with GitHub artifact attestations
- To use a compatible modified FFmpeg library, rebuild from the corresponding
  sources, replace the relevant shared library and update that source-built
  entry in the local runtime manifest. The modified package will differ from
  the published digest

## Validation and limits

The debug suite includes real Linux child processes, IPC, parent death,
session retirement, controlled transport changes and dummy audio. The release
check extracts into a path with spaces, compares files and modes, tests the
actual runtime with the managed validator, and runs an owned synthetic session
through the production host. Xvfb exercises an isolated preview window and
normal close. The Windows job keeps the PowerShell and named-event fixtures.

These checks do not measure USB permissions on a particular workstation,
phone media, audible output or physical handover. On Ubuntu, see
[Android's USB setup instructions](https://developer.android.com/studio/run/device).
The Windows mirror toolbar, live DWM previews, Windows OCR and in-place
updater are unavailable. Native Wayland uses manual paste because a new
selection offer alone does not establish a fresh copy. X11 background sync
depends on clipboard change notifications. See [process ownership](desktop-native-runtime.md).
