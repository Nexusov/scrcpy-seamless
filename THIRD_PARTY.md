# Third-party components

The original Genymobile scrcpy copyright notices and [Apache-2.0 license](LICENSE)
are retained. See the [current upstream baseline](docs/upstream/BASELINE.md) and
[change history](docs/CHANGES.md).

## Current 2.0 Windows x64 runtime

| Component | Version | License / notices |
| --- | --- | --- |
| Native client and source-built Android server | scrcpy 5.0.1 with Seamless changes | Apache-2.0, `LICENSE` |
| SDL | 3.4.18 | zlib license, `licenses/SDL-LICENSE.txt` |
| FFmpeg libraries | 9.0.2 | LGPL-2.1-or-later, `licenses/FFmpeg-LGPL-2.1.txt` and `licenses/FFmpeg-LICENSE.md` |
| dav1d, embedded in FFmpeg | 1.5.4 | BSD-2-Clause, `licenses/dav1d-COPYING.txt` |
| zlib, embedded in FFmpeg | 1.3.1 | zlib license, `licenses/zlib-LICENSE.txt` |
| Android Debug Bridge and Windows ADB libraries | 37.0.1 | Google Platform Tools 37.0.1 archive notice, `licenses/Android-Platform-Tools-NOTICE.txt` |

The [official scrcpy 5.0.1 Windows x64 archive](https://github.com/Genymobile/scrcpy/releases/tag/v5.0.1)
provides the reviewed SDL, FFmpeg and image files. The ADB binaries match
both that archive and Google's pinned Platform Tools archive. The [native build
guide](docs/development/native-build.md) identifies the current source and archive
provenance. The source-built native client and server carry their own build
provenance.

The reviewed FFmpeg DLL reports LGPL 2.1 or later and shared-library linkage.
The [5.0.1 dependency build scripts](https://github.com/Genymobile/scrcpy/tree/v5.0.1/app/deps)
identify the corresponding FFmpeg, dav1d, zlib and SDL sources and upstream
configuration. Public 2.0 packages require the matching corresponding sources.

## Frozen 1.x portable release

| Component | Version | License / notices |
| --- | --- | --- |
| scrcpy client and Android server | 4.0 with client reconnection changes | Apache-2.0, `LICENSE` |
| SDL | 3.4.8 | zlib license, `licenses/SDL-LICENSE.txt` |
| FFmpeg libraries | 8.1.1 | LGPL-2.1-or-later, `licenses/FFmpeg-LGPL-2.1.txt` and `licenses/FFmpeg-LICENSE.md` |
| dav1d, embedded in FFmpeg | 1.5.3 | BSD-2-Clause, `licenses/dav1d-COPYING.txt` |
| zlib, embedded in FFmpeg | 1.3.1 | zlib license, `licenses/zlib-LICENSE.txt` |
| Android Debug Bridge and Windows ADB libraries | 34.0.5-10900879 | Full upstream notices in `licenses/Android-Platform-Tools-NOTICE.txt` |
| GCC / MinGW runtime support | Compiler runtime components | Notices and GCC Runtime Library Exception in `licenses/` |

The third-party components retain their own licenses. They are not relicensed
under the scrcpy Apache-2.0 license. The GCC GPL text accompanies its runtime
exception; it does not change the stated scrcpy or FFmpeg license.

## Development tools

The native machine protocol and its isolated test target use yyjson 0.12.0,
commit 8b4a38dc994a110abaec8a400615567bd996105f, under MIT. Its
unmodified source, exact SHA-256 values and complete LICENSE are under
src/scrcpy/app/vendor/yyjson/. Phase 6B links it into the native executable
for explicitly activated Desktop-owned machine sessions.

| Component | Version | License / notices |
| --- | --- | --- |
| YamlDotNet, used only by the .NET option specification generator | 18.1.0 | MIT, `licenses/YamlDotNet-LICENSE.txt` |

The option specification imports static native CLI help from Genymobile/scrcpy
v4.0 (`9c0c299ea2628d858012f66371eb2fc70988ba07`) under Apache-2.0.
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
