# Build, package, and release tooling agent guide

The Phase 6A cross-language check is scripts/test-ipc-contract.ps1 with the
pinned GCC and .NET paths. It compiles a pure C harness and tests both codec
directions using golden bytes and shared complete-message conformance cases,
without ADB or a device.
Phase 6B's scripts/test-ipc-runtime.ps1 runs a real-process fixture against
production channel and native machine modules, plus the ordinary `scrcpy.exe`
entry point on pre-device rejection and non-machine help/version paths. Both
executables, reviewed runtime DLLs and project-local scratch are required.
Never complete a production handshake that could reach ADB or a device.

Scope: `scripts/`.

For Desktop 2.0 use the staged provenance version for the updater's ZIP name.
See [portable packaging](../docs/development/portable-packaging.md#stage-and-verify).

Build/release code is security- and provenance-sensitive. Read:

- `/AGENTS.md`
- `/docs/BUILD.md`
- `/docs/development/version-sources.md`
- `/docs/PACKAGING.md`
- `/docs/development/git-workflow.md`
- `/docs/development/release-process.md`
- `/docs/development/debugging.md`

For Linux x64 run `bash scripts/package-linux.sh` on a clean checkout.
Keep Linux runtime and OCR catalogs, source pins, notices and companion sources
aligned. Verify a fresh extraction and both application and child lifetimes.
See [Linux packaging](../docs/development/linux-packaging.md).

## Safety

Never push, merge, create/push a release tag, publish a GitHub Release, or
force-push without explicit user authorization.

The 1.x publisher rejects existing release tags and pushes a new tag with
`main` atomically. Keep publication tests on disposable local remotes; do not
use this legacy publisher as the official 2.0 release pipeline.

Published tags are immutable.

## Package privacy

A package must never include:

- `phone.json` or migrated personal device profiles;
- pairing codes;
- ADB private keys;
- local build configuration;
- logs containing personal/secrets data;
- developer-only temporary files.

Keep package-content tests explicit.

The Phase 5C Desktop DEV staging script admits only exact hashed runtime
components and a self-contained Desktop publish under `dist/dev`. Its manifest
is not the canonical 1.x release manifest; never copy a whole prior DEV `app/`
directory because it may contain personal configuration or logs.
Phase 5D staging requires a clean committed tree. The separate Desktop DEV ZIP
check keeps a complete file-hash inventory, fixed archive entry ordering and
timestamps, a SHA-256 sidecar, and an independent extraction check in a path
with spaces. These are development artifacts, not official release packages;
the bundled notices do not replace the later Desktop dependency-license review.
Phase 6C staging reads `spec/desktop-native/runtime-contract.json` for its
machine compatibility claim, requires a source-built machine native client and
includes the yyjson MIT notice. A new archive requires that claim; read-only
verification of an older archive still checks its old schema and hashes.
ConnectionPlanVersion separately guards the new launch-plan bootstrap. New
archives require it; read-only verification preserves older machine claims that
predate it without treating their unchanged artifacts as current-host compatible.

For 2.0, use stage-portable.ps1 and package-portable.ps1 with the
[Windows x64 portable package guide](../docs/development/portable-packaging.md).
Run tests/portable-package.Tests.ps1 for the offline archive regressions.
Verify and extract the same archive stream using bounded entries/files. Record
reviewed tool identities in provenance without copying local paths or logs.
Derive RuntimeRequirements from the reviewed build catalog and the machine
contract, independently of the files found during staging. Verify the same
synthetic archive through package verification and updater Prepare. Existing
installations may predate these requirements, new candidates must carry them.
The embedded portable update helper prepares a verified sibling tree and
requires the exact Desktop owner to exit with a commit marker before swapping.
Keep the original folder as a backup and validate the updater with
tests/portable-update.Tests.ps1 using synthetic directories and owned processes.

## Provenance

Do not bypass a provenance/hash failure by merely updating expected hashes.

A dependency/runtime hash change requires understanding why the bytes changed,
updating licensing/provenance, and validating the resulting package.

Official 2.0 releases must be built from the exact tagged source through the
release pipeline. Imported baseline binaries are a 1.x compatibility mechanism,
not the final 2.0 release model.

## Build changes

Keep dependency/compiler/build-system upgrades separate from unrelated native
lifecycle refactors whenever possible. This keeps regressions diagnosable.

Meson/Ninja remains the canonical native build system for 2.0. The current
Windows inputs and commands live in `docs/development/native-build.md` and
`scripts/native-toolchain.json`. Keep `scripts/portable-runtime.json` aligned
with the exact archive inputs, including the Google notices, and the linked
native ABI. The frozen 1.x release manifest and historical v4 archive catalogue
retain their original hashes. Keep source fingerprint exclusions aligned with
the documented build.

Android server lockfiles and Gradle verification metadata are checked-in build
inputs. Normal build and CI paths verify them; regenerate them only during a
reviewed dependency update described in `docs/development/server-build.md`.

Windows CI combines the runner's versioned Android packages with pinned
Platform-Tools in a job-local SDK. Preserve the hash and revision checks
for both the wire contract and source-built server. The local default uses the pinned
bootstrap. Keep SDK license review outside unattended builds.

## Tests

Run the applicable build/package/publication tests. For a 1.x package:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test.ps1 -ArchivePath .\dist\scrcpy-seamless-win64.zip
```

Publication tests must use disposable/local remotes unless the user explicitly
authorizes real remote operations.
