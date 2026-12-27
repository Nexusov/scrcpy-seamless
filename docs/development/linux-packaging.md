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

- [OCR build](../../scripts/build-linux-ocr.sh) checks both source archives
  and builds the PNG reader with static Leptonica. Staging verifies model
  digests against the [OCR catalog](../../scripts/portable-ocr-linux-x64.json)
  and records the executable hash in the package provenance
- The control center uses the X11 backend under X11 and XWayland. Native
  toolbar events stay on their own XCB connection. Capture uses the mirror's
  current frame. The session grid samples the owned window via Composite
  and checks X-Resource 1.2 client ownership before returning an image.
  Staging pins the Ubuntu 24.04 XCB Composite and Res libraries with their
  license notice. XCB Render, Cairo, Pango and libpng come from the system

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

## Updating in place

The 2.1 client opens Releases. After a manual upgrade to 2.2, the release
checker selects the exact immutable Linux asset and validates size and SHA-256.
The installer rejects links, duplicate paths, unexpected prefixes and oversized
entries. It verifies both inventories, the runtime and the source revision.
Local changes outside `data/` may require a manual upgrade.

The current executable starts the helper with a private sibling directory.
The helper observes the exact owner through a pidfd and waits for commit and
exit before exclusive access. It rechecks both trees, copies the final
`data/` and swaps directories with `renameat2(RENAME_EXCHANGE)`. The old
installation remains under `<installation>.update-<id>/backup`. A failure
before exchange leaves the installation in place. The helper restarts the
verified original with a failure notice. Use manual installation on filesystems
without atomic exchange or where the parent directory is read-only.

## Validation and limits

The debug suite includes real Linux child processes, IPC, parent death,
session retirement, controlled transport changes and dummy audio. The release
check extracts into a path with spaces, compares files and modes, tests the
actual runtime with the managed validator, and runs an owned synthetic session
through the production host. Xvfb exercises an isolated preview window and
normal close, toolbar interactions and covered window previews. The package
lane also tests recognition of a synthetic image, extraction through the
updater and separate disposable installations with a real helper process.
The Windows job keeps the PowerShell and named-event fixtures.

These checks do not measure USB permissions on a particular workstation,
phone media, audible output or physical handover. On Ubuntu, see
[Android's USB setup instructions](https://developer.android.com/studio/run/device).
Standalone native Wayland uses manual paste because a new
selection offer alone does not establish a fresh copy. X11 background sync
depends on clipboard change notifications. See [process ownership](desktop-native-runtime.md).
