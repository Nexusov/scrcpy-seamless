# Building scrcpy Seamless

For Linux x64, follow [Build and test on Ubuntu](development/linux-packaging.md).

## Windows x64

For the 2.0 product archive and source-build requirements, see the
[Windows x64 portable package guide](development/portable-packaging.md).

The portable 1.x application does not require a compiler. This guide covers
development and rebuilding the modified client. The Phase 2 source-build paths
are documented separately:

- [Native Windows client bootstrap and tests](development/native-build.md)
- [Android server source build](development/server-build.md)
- [.NET 10 / Avalonia Desktop scaffold](development/desktop-build.md)
- [Version and dependency sources of truth](development/version-sources.md)

These foundations are additive. The current portable launcher still uses the
reviewed runtime hashes in `release-manifest.json`. A source-built server is
not substituted into that package merely because its build succeeds.

## Dependencies

Install a C11-capable GCC toolchain, binutils (`ar`, `windres`), pkg-config, Meson,
Ninja, and the SDL3 and FFmpeg development headers and libraries. The pinned 2.0
build used GCC from w64devkit 2.9.1, Meson 1.12.0, Ninja 1.13.2, SDL 3.4.22, and
FFmpeg 9.1. Build tools are installed separately and are not tracked in Git.

An MSYS2 MinGW64 environment can also provide the required tools through
`mingw-w64-x86_64-gcc`, `mingw-w64-x86_64-pkg-config`,
`mingw-w64-x86_64-meson`, `mingw-w64-x86_64-ninja`,
`mingw-w64-x86_64-sdl3`, and `mingw-w64-x86_64-ffmpeg`.
Use matching headers, import libraries, and runtime DLLs for the same architecture.
See the [upstream build instructions](https://github.com/Genymobile/scrcpy/blob/v5.1/doc/build.md).

## Build the client

If the tools are available on `PATH`, run this command from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

For tools installed in separate locations, copy `scripts/build.example.json` to
`scripts/build.local.json`. Set absolute paths to the executables and the SDL3 and
FFmpeg `lib/pkgconfig` directories, then run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -ConfigPath .\scripts\build.local.json
```

`compilerBinDirectory` is optional. For w64devkit, it supplies the `-B` prefix that
allows GCC to locate the assembler and linker. The local configuration is excluded
from Git.

The resulting executable is written to `dist/scrcpy.exe`, with a matching
`dist/scrcpy.exe.manifest.json` containing its hash and native source fingerprint.
Intermediate files are stored in `.build/`. The application in `outputs/` is not replaced automatically.
Start with an empty `.build/` directory when changing compilers.

The script automates the build commands but does not guarantee byte-identical
output across different compiler and dependency versions.

## Create a portable package

Use the [2.0 source-build package procedure](development/portable-packaging.md) from the current checkout.
The following historical instructions apply only to a matching 1.x source checkout.

The 1.x client executable needs compatible runtime DLLs, ADB, and the
**scrcpy v4.0** Android server. Use a separate, validated runtime directory.
Download the [v4.0 Android server](https://github.com/Genymobile/scrcpy/releases/download/v4.0/scrcpy-server-v4.0).

Server SHA-256:
`84924bd564a1eb6089c872c7521f968058977f91f5ff02514a8c74aff3210f3a`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package.ps1 -RuntimeDirectory "C:\path\to\tested-runtime"
```

Without this parameter, the script uses `outputs/scrcpy-seamless`.
It produces `dist/scrcpy-seamless-win64.zip` and a SHA-256 checksum file.

The runtime directory may also be an extracted package containing `app/`.
Packaging selects the freshly built executable and verifies its sidecar against
current sources. If neither build output exists, launcher-only changes may reuse
the reviewed imported native baseline. Incomplete builds, changed native sources,
or mismatched runtime hashes stop packaging. See [PACKAGING.md](PACKAGING.md) for
the exact provenance rules; a source fingerprint does not guarantee a reproducible build.

The archive includes `phone.example.json` and excludes personal `phone.json`
settings, logs, and build tools. Before distributing a package publicly, include
the license notices and source information for the specific dependency binaries
in that package.

After validating the build, you can remove `.build/` and downloaded build tools.

## Validate the package

Run all source tests and validate the exact archive intended for distribution:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test.ps1 -ArchivePath .\dist\scrcpy-seamless-win64.zip
```

The ordinary test command without `-ArchivePath` uses a synthetic runtime and
requires no native build or downloaded package. An explicit archive path must
exist and have its matching `.sha256` file. Archive tests check layout, checksums,
documentation links, privacy, wrappers, and shortcut behavior; they do not connect
to a phone. Complete the real-device checks in [ARCHITECTURE.md](ARCHITECTURE.md)
before distributing a changed launcher or native client.
