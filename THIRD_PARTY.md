# Third-party components

The original Genymobile scrcpy copyright notices and [Apache-2.0 license](LICENSE)
are retained. See the [current upstream baseline](docs/upstream/BASELINE.md) and
[change history](docs/CHANGES.md).

## Linux x64 runtime

Linux ships the same scrcpy fork, yyjson and Android server under the terms
listed below. [The build](docs/development/linux-packaging.md) uses upstream
SDL 3.4.22 and FFmpeg 9.1 shared libraries built from source, with dav1d 1.5.5
in FFmpeg. zlib comes from the distribution. The archive includes the Linux
Platform-Tools 37.0.4 notice, the native licenses, the .NET runtime notices
and available NuGet license files. See the Desktop dependency graph in
`ScrcpySeamless.Desktop.deps.json` in the archive.

The Linux OCR executable links [Tesseract 5.5.6](https://github.com/tesseract-ocr/tesseract/tree/fd17c671c51d6f752f5497345b8cd789297042a6)
(Apache-2.0) and [Leptonica 1.87.0](https://github.com/DanBloomberg/leptonica/releases/tag/1.87.0)
(BSD-2-Clause). Models come from [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast/tree/87416418657359cb625c412a48b6e1d6d41c29bd)
(Apache-2.0). See [model hashes](https://github.com/Nexusov/scrcpy-seamless/blob/main/scripts/portable-ocr-linux-x64.json) and the
three license files under `licenses/` in the package. The toolbar uses the
system [Cairo](https://www.cairographics.org/) and [Pango](https://pango.gnome.org/) libraries.
Session previews include the [XCB](https://xcb.freedesktop.org/) Composite and
Res libraries from Ubuntu 24.04 (1.15-1ubuntu2). Their copyright and license
terms are in `licenses/libxcb-COPYRIGHT.txt`.

## Current 2.0 Windows x64 runtime

| Component | Version | License / notices |
| --- | --- | --- |
| Native client and source-built Android server | scrcpy 5.1 with Seamless changes | Apache-2.0, [`LICENSE`](LICENSE) |
| [SDL](https://github.com/libsdl-org/SDL) | 3.4.22 | zlib license, [`licenses/SDL-LICENSE.txt`](licenses/SDL-LICENSE.txt) |
| [FFmpeg](https://ffmpeg.org/) libraries | [9.1](https://github.com/FFmpeg/FFmpeg/blob/n9.1/LICENSE.md) | LGPL-2.1-or-later, [`licenses/FFmpeg-LGPL-2.1.txt`](licenses/FFmpeg-LGPL-2.1.txt) and [`licenses/FFmpeg-LICENSE.md`](licenses/FFmpeg-LICENSE.md) |
| [dav1d](https://code.videolan.org/videolan/dav1d), embedded in [FFmpeg](https://ffmpeg.org/) | 1.5.5 | BSD-2-Clause, [`licenses/dav1d-COPYING.txt`](licenses/dav1d-COPYING.txt) |
| [zlib](https://zlib.net/), embedded in [FFmpeg](https://ffmpeg.org/) | 1.3.1 | zlib license, [`licenses/zlib-LICENSE.txt`](licenses/zlib-LICENSE.txt) |
| [Android Debug Bridge](https://developer.android.com/tools/adb) and Windows ADB libraries | 37.0.4 | Google Platform Tools 37.0.4 archive notice, [`licenses/Android-Platform-Tools-NOTICE.txt`](licenses/Android-Platform-Tools-NOTICE.txt) |

The [official scrcpy 5.1 Windows x64 archive](https://github.com/Genymobile/scrcpy/releases/tag/v5.1)
provides the reviewed SDL, FFmpeg and image files. The ADB binaries match
both that archive and Google's pinned Platform Tools archive. The [native build
guide](docs/development/native-build.md) identifies the current source and archive
provenance. The source-built native client and server carry their own build
provenance.

The reviewed FFmpeg DLL reports LGPL 2.1 or later and shared-library linkage.
The [5.1 dependency build scripts](https://github.com/Genymobile/scrcpy/tree/v5.1/app/deps)
identify the corresponding FFmpeg, dav1d, zlib and SDL sources and upstream
configuration. Public 2.0 packages require the matching corresponding sources.

## Frozen 1.x portable release

| Component | Version | License / notices |
| --- | --- | --- |
| [scrcpy](https://github.com/Genymobile/scrcpy) client and Android server | 4.0 with client reconnection changes | Apache-2.0, [`LICENSE`](LICENSE) |
| [SDL](https://github.com/libsdl-org/SDL) | 3.4.8 | zlib license, [`licenses/SDL-LICENSE.txt`](licenses/SDL-LICENSE.txt) |
| [FFmpeg](https://ffmpeg.org/) libraries | 8.1.1 | LGPL-2.1-or-later, [`licenses/FFmpeg-LGPL-2.1.txt`](licenses/FFmpeg-LGPL-2.1.txt) and [upstream 8.1.1 notice](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/LICENSE.md) |
| [dav1d](https://code.videolan.org/videolan/dav1d), embedded in [FFmpeg](https://ffmpeg.org/) | 1.5.3 | BSD-2-Clause, [`licenses/dav1d-COPYING.txt`](licenses/dav1d-COPYING.txt) |
| [zlib](https://zlib.net/), embedded in [FFmpeg](https://ffmpeg.org/) | 1.3.1 | zlib license, [`licenses/zlib-LICENSE.txt`](licenses/zlib-LICENSE.txt) |
| [Android Debug Bridge](https://developer.android.com/tools/adb) and Windows ADB libraries | 34.0.5-10900879 | Full upstream notices in [`licenses/Android-Platform-Tools-NOTICE.txt`](licenses/Android-Platform-Tools-NOTICE.txt) |
| [GCC](https://gcc.gnu.org/) / [MinGW](https://www.mingw-w64.org/) runtime support | Compiler runtime components | [MinGW notices](licenses/MinGW-w64-COPYING.txt), [runtime notices](licenses/MinGW-w64-runtime-COPYING.txt), [GCC GPL](licenses/GCC-GPL-3.0.txt) and [GCC Runtime Library Exception](licenses/GCC-RUNTIME-EXCEPTION.txt) |

The third-party components retain their own licenses. They are not relicensed
under the scrcpy Apache-2.0 license. The GCC GPL text accompanies its runtime
exception; it does not change the stated scrcpy or FFmpeg license.

## Development tools

The native machine protocol and its isolated test target use [yyjson](https://github.com/ibireme/yyjson) 0.12.0,
commit [8b4a38dc994a110abaec8a400615567bd996105f](https://github.com/ibireme/yyjson/commit/8b4a38dc994a110abaec8a400615567bd996105f), under MIT. Its
unmodified source, exact SHA-256 values and complete [LICENSE](https://github.com/Nexusov/scrcpy-seamless/blob/5f905295ca3a1bf72e2ec08f509bb5f55e9c3f39/src/scrcpy/app/vendor/yyjson/LICENSE) are under
[`src/scrcpy/app/vendor/yyjson/`](https://github.com/Nexusov/scrcpy-seamless/tree/5f905295ca3a1bf72e2ec08f509bb5f55e9c3f39/src/scrcpy/app/vendor/yyjson). Phase 6B links it into the native executable
for explicitly activated Desktop-owned machine sessions.

| Component | Version | License / notices |
| --- | --- | --- |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet), used only by the .NET option specification generator | 18.1.2 | MIT, [`licenses/YamlDotNet-LICENSE.txt`](licenses/YamlDotNet-LICENSE.txt) |

The option specification imports static native CLI help from Genymobile/scrcpy
[v4.0](https://github.com/Genymobile/scrcpy/tree/v4.0) (tag [`9c0c299ea2628d858012f66371eb2fc70988ba07`](https://api.github.com/repos/Genymobile/scrcpy/git/tags/9c0c299ea2628d858012f66371eb2fc70988ba07)) under Apache-2.0.
The generator preserves that attribution; the imported text is not claimed as
original Seamless authorship.

## Frozen 1.x binary provenance

The SDL and FFmpeg DLLs and Android server were verified byte-for-byte against
[the official scrcpy 4.0 Windows x64 package](https://github.com/Genymobile/scrcpy/releases/tag/v4.0).
The three ADB binaries were verified against Google's
[Platform Tools 34.0.5 Windows package](https://dl.google.com/android/repository/platform-tools_r34.0.5-windows.zip).
The scrcpy client is locally rebuilt with the changes in this repository.

The FFmpeg DLLs report version 8.1.1 and LGPL-2.1-or-later at runtime. Their
configuration uses shared libraries and does not enable GPL or nonfree features.
SDL, FFmpeg, and dav1d source archive hashes match the versions pinned by the
upstream scrcpy dependency scripts. Embedded zlib version strings identify 1.3.1.

## Frozen 1.x corresponding sources

This software uses libraries from the FFmpeg project under LGPL-2.1-or-later.
Download `scrcpy-seamless-dependency-sources.zip` from the
[same release as the portable package](https://github.com/Nexusov/scrcpy-seamless/releases/latest).
It contains unmodified FFmpeg 8.1.1, dav1d 1.5.3, zlib 1.3.1, and SDL 3.4.8
source archives, source checksums, upstream dependency build scripts, and the
configuration reported by the shipped FFmpeg DLL. No local changes were made
to those dependency sources or binaries.

The application dynamically links to the FFmpeg DLLs. Compatible modified DLLs
can replace them in the application directory. This project adds no restriction
on reverse engineering for debugging modifications to LGPL-covered libraries.

Publish the source companion alongside every portable release. The repository
does not include compiler installations or SDKs. Exact upstream compiler package
revisions have not been reconstructed, and bit-identical rebuilding is not claimed.
