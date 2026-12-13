# Windows native-client source build

Seamless 2.0 retains Meson/Ninja and the GCC/MinGW compiler family for the
scrcpy-derived C client. This Phase 2 path starts from a Git checkout and puts
downloaded tools and generated files under ignored `work/`; no global PATH or
personal portable installation is changed. The exact archive URLs and SHA-256
values are in [`scripts/native-toolchain.json`](../../scripts/native-toolchain.json).
The bootstrap checks every downloaded archive before extraction and verifies
the selected runtime DLLs against [`portable-runtime.json`](../../scripts/portable-runtime.json).

## Validated inputs

| Input | Exact version and origin | Use and licensing |
| --- | --- | --- |
| Python | 3.13.15 from an independently installed Python runtime | Runs the bootstrap; PSF license. The script checks the exact version but does not install or hash the interpreter. Python 3.12.14, used in the earlier local validation, has no official Windows installer or `setup-python` Windows artifact. |
| w64devkit | 2.9.1 official release; GCC 16.2.0, binutils 2.47.20260726, pkg-config 0.34.0 | Compiler, linker, assembler and resource tools; upstream GCC/binutils terms and runtime exception apply. |
| Meson | 1.12.0 wheel from PyPI | Build-system frontend; Apache-2.0. Installed offline from the verified wheel into `work/native-5.0.1/python`. |
| Ninja | 1.13.2 official release | Build executor; Apache-2.0. |
| SDL | 3.4.18 official MinGW development archive | Headers for the native client; zlib license. Runtime DLL is the reviewed scrcpy 5.0.1 binary. |
| FFmpeg | 9.0.2 source from ffmpeg.org | Configure generates matching public headers. It does **not** rebuild the packaged LGPL-2.1-or-later DLLs; those remain reviewed imports from scrcpy 5.0.1. |
| scrcpy runtime | Official Windows x64 v5.0.1 release archive | Reviewed SDL/FFmpeg DLLs and images. The 2.0 portable package uses a locally built client and Android server. |
| Android Platform Tools | 37.0.1 from Google | Reviewed ADB trio for package compatibility; Android notices apply. |

`-Dusb=false` disables direct libusb/AOA/OTG support, so libusb is not a
dependency of this Windows build. Ordinary mirroring over USB uses ADB and is
still supported. This baseline does not attest to a source build of SDL,
FFmpeg, ADB or the package's imported server, nor to bit-identical binaries.
See [third-party notices](../../THIRD_PARTY.md) and
[packaging provenance](../PACKAGING.md) before distributing anything.

## Bootstrap and build from a clean checkout

Install Python **3.13.15** from the official Python distribution first, or use
an existing trusted interpreter of exactly that version. The interpreter is
the one host prerequisite; the bootstrap refuses any other patch version.
Put that interpreter on `PATH`. From the repository root in PowerShell,
resolve the executable and check its exact patch version before bootstrap:

```powershell
$pythonExecutable = (Get-Command python.exe -CommandType Application -ErrorAction Stop).Source
$pythonVersion = & $pythonExecutable --version 2>&1
if ($LASTEXITCODE -ne 0 -or "$pythonVersion".Trim() -ne 'Python 3.13.15') {
    throw "Expected Python 3.13.15 on PATH; found $pythonVersion at $pythonExecutable"
}
& $pythonExecutable .\scripts\bootstrap-native.py
if ($LASTEXITCODE -ne 0) { throw 'Native bootstrap failed.' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 `
  -ConfigPath .\work\native-5.0.1\build.local.json `
  -BuildDirectory .\work\native-5.0.1\client-build `
  -RuntimeDirectory .\work\native-5.0.1\scrcpy-release\scrcpy-win64-v5.0.1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 `
  -ConfigPath .\work\native-5.0.1\build.local.json `
  -BuildDirectory .\work\native-5.0.1\test-build `
  -RuntimeDirectory .\work\native-5.0.1\scrcpy-release\scrcpy-win64-v5.0.1 `
  -NativeTests
```

The first build uses Meson `debugoptimized`, `compile_server=false`,
`portable=true`, `usb=false` and writes `dist/scrcpy.exe` plus its source/hash
sidecar. `-NativeTests` uses Meson `debug`, builds the native test targets and
runs `meson test`; it does not replace `dist/scrcpy.exe`. Distinct fresh build
directories make clean-build evidence explicit. Meson reconfigures an existing
directory on later invocations. The bootstrap is idempotent for verified
archives and extractions carrying its completion marker; it refuses mismatched
or partially extracted cache contents instead of silently repairing unknown
files. A marker does not attest that cached extracted tools remained unchanged
afterward. Use a fresh cache for independent build evidence.

For a 2.0 package, follow the [portable package guide](portable-packaging.md).
That process validates the source-built native client and Android server and
copies the pinned SDL, FFmpeg and ADB binaries into the new package. The
unchanged legacy `package.ps1` contract uses the 1.x checkout with its reviewed
v4.0 inputs. The 2.0 checkout refuses to build a mixed legacy archive.

The 37.0.1 ADB import uses libadbmdns, whose configuration no longer honors
`ADB_MDNS_OPENSCREEN`. The existing compatibility setting remains scoped to the
older ADB executable hash and is not set for this import. No build or offline
validation starts, stops or restarts a shared ADB server.

In a Git checkout, native provenance hashes tracked and nonignored untracked
paths under `src/scrcpy`, including modified working-tree content, using ordinal path
ordering and normalized UTF-8 line endings. Git-ignored Gradle/Meson output is
excluded. Packaging rejects an incomplete build, changed source, changed
executable or mismatched reviewed runtime input. Source/hash provenance does
not establish a reproducible compiler or dependency-build attestation.

## Phase 6A isolated Desktop/native contract check

The [protocol specification](../../spec/desktop-native/PROTOCOL.md), golden
payloads, [complete-message conformance cases](../../spec/desktop-native/conformance.tsv)
and C/C# codecs can be checked without starting scrcpy, connecting a
device or touching the shared ADB server. After restoring the pinned native
toolchain and .NET SDK above, run from the repository root:

```powershell
$sdk = .\scripts\bootstrap-dotnet.ps1
.\scripts\test-ipc-contract.ps1 `
  -CompilerPath .\work\native-5.0.1\w64devkit\bin\gcc.exe `
  -DotnetPath $sdk
```

The script compiles an isolated C harness, verifies nine independently authored
byte-exact golden payloads, shared accepted/rejected complete messages and
framing limits. It exchanges the actual C/C# encoded frames in both directions;
Unicode extension cases compare known semantics and native normalization,
because the encoders may spell equivalent JSON escapes differently. The native Meson debug test
target also runs the C harness. Phase 6A did not link the codec into the
shipped native executable or change the existing Desktop launch path.
Phase 6B links the accepted codec into the owned machine route. Phase 6C
selects that route for compatible explicit Desktop DEV runtimes. The
[runtime guide](desktop-native-runtime.md) records its bootstrap, ownership,
channel limits and lifecycle evidence.

## Phase 6B isolated process check

Build the native debug tests with `-NativeTests` as above. Then run the
real-process regression harness with the native test child and reviewed
runtime DLLs, without a device or shared ADB:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-ipc-runtime.ps1 `
  -NativeFixturePath .\work\native-5.0.1\test-build\app\test_machine_child.exe `
  -ProductionNativePath .\dist\scrcpy.exe `
  -RuntimeDirectory .\work\native-5.0.1\scrcpy-release\scrcpy-win64-v5.0.1 `
  -DotnetPath $sdk
```

The fixture links the production native machine modules; the managed harness
uses the production process host. Separate checks execute the ordinary
`dist/scrcpy.exe` entry point only on no-device CLI and pre-device rejection
paths. Together they cover real redirected pipes, handshake, Focus/Stop
correlation and exact-child cleanup on abnormal parent death. They do not
exercise Android media, the shared ADB server or Phase 6C Desktop composition.

## Native property and lifetime checks

The native debug suite includes three bounded, deterministic property checks.

- `test_connection_manager` checks 80 fake-clock traces that vary the attempt
  budget, selected candidate, fallback permission and the split between
  resolver and startup failures. The traces check effect ordering, stale
  completion rejection, backoff and the sticky exhaustion reason.
- `test_connection_plan` rotates all nine root fields in ordinary launch plans,
  with whitespace and an escaped serial. It checks the parsed values after
  clearing the input buffer.
- `test_ipc_contract` checks that three complete commands survive every fixed
  read width from a single byte to the entire stream, with their session,
  request IDs and command order preserved.

The pinned Windows GCC toolchain supports `-fanalyzer` on the ConnectionManager,
launch plan, IPC frame and IPC JSON translation units.
AddressSanitizer and reporting-mode UndefinedBehaviorSanitizer require
runtime libraries absent from this toolchain. The three focused test
executables can run with `-fsanitize=undefined -fsanitize-undefined-trap-on-error`
on both compile and link commands.

The coordinator's existing `--soak` case runs 100 replacements and checks
generation and resource settlement before admitting each replacement. Its
fake clock and external-effect doubles make it suitable for counting
tracked acquisitions, starts, joins and releases. Measuring the fixture's
wall time covers the local test run. Device reconnect latency, process
memory use and media performance require their own measurements.
