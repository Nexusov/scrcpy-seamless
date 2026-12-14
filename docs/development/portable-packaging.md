# Windows x64 portable package

The 2.0 portable package starts at ScrcpySeamless.Desktop.exe with its
self-contained .NET runtime and bundled machine-capable native runtime. The
archive includes the source-built Android server. Build and stage from the
same clean Git commit. Device and interactive acceptance are separate checks.

## Update a portable installation

Choose **Update available**, then **Install and restart app**. The app stages and
verifies the complete new package. If there are unsaved edits, its usual close
dialog asks whether to save them. After active sessions settle and the original
Desktop process exits, a Windows helper copies `data/`, swaps the package into
the original path, and starts the new Desktop. The previous folder and its
original data remain in the update workspace beside the installation. The
operation requires a dedicated writable portable folder and free space for the
staged package and a second copy of `data/`. Close other Desktop instances from
that folder, including preview windows, before installing.

Automatic installation requires a newer immutable release in the official
GitHub repository, with the uploaded `scrcpy-seamless-{SemVer}-win-x64.zip` asset
and its exact GitHub SHA-256 digest and size. The helper also verifies the
portable inventory, release version and provenance consistency. It compares
the runtime entries and origins with the verified package files before
replacement. New archives carry `RuntimeRequirements` in build provenance.
Staging derives the source-built names and import hashes from
`scripts/portable-runtime.json` and the machine claim from
`spec/desktop-native/runtime-contract.json`. This list is independent of
directory enumeration. The installer uses the candidate's requirements so
a later release can change DLL versions. A previous installation can lack
the new field. The new Desktop checks the protocol and production import
hashes at startup using its own embedded catalog. DEV validation still checks
component bytes against its explicit manifest. This uses the
GitHub release API as its trust source. It does not independently verify an
artifact attestation. Settings → Updates retains a manual release link if an
older release format or a different installation cannot use the installer.

If an interrupted update leaves the original path absent, locate the sibling
`<installation>.update-<id>` folder, confirm the helper is no longer running,
and move its complete `backup` folder back to the original path. Keep the
backup's original `data/` with it when rolling back to avoid preferences from
a newer version.

### Manual update

1. Close scrcpy Seamless after applying any edits you want to keep.
2. Extract the complete new release ZIP to a fresh folder.
3. Copy the entire `data/` folder from the old installation, if present, to
   the new folder next to `ScrcpySeamless.Desktop.exe`. Keep the old folder as a
   backup. To keep the same installation path, rename the old folder first
   and extract the new package to the original path.
4. Start the new executable and confirm the profiles, mirroring settings and
   appearance were loaded.

The ZIP contains only application files. The `data/` folder holds the local
configuration, profiles, Desktop preferences and their backups. Keeping it
whole also preserves the saved color palette. For rollback, open the old
executable with its original `data/` folder. Earlier versions may reject
preference fields saved by a newer build.

## Build the inputs

Use the [native source-build procedure](native-build.md) and the
[Android server source-build procedure](server-build.md). Keep the native
executable and its build sidecar together. Keep the Android server and
server-build.json together. Both build sidecars must identify the commit
being staged. Staging recomputes both source fingerprints and artifact hashes.
Build provenance retains the selected Android tool origin, JDK release digest
and SDK revisions without recording local tool installation paths.
Build the native component with `scripts/build.ps1 -PortableRelease`. This
selects the Release configuration and strips symbols from the linked client.
The stage requires that build profile from the exact committed source.

The native bootstrap downloads two preapproved archives. Staging uses
[scripts/portable-runtime.json](../../scripts/portable-runtime.json) to select
only the enumerated ADB libraries, SDL, FFmpeg and image assets. It verifies
their individual hashes and the original archive pins in
[scripts/native-toolchain.json](../../scripts/native-toolchain.json).
The upstream client and server remain outside the 2.0 package.
The scrcpy 5.1 runtime ships `SDL3.dll` and FFmpeg libraries with ABIs
`avcodec-63`, `avformat-63`, `avutil-61` and `swresample-7`. The build verifies
the native executable's DLL imports against that set before portable staging.
The archive verifier also recognizes the exact historic v4 ABI and imports
for verify-only inspection. Current Desktop device startup requires the current
runtime. Keep historical applications with their own bundled runtimes.

## Stage and verify

Run these commands from the clean source checkout using Windows PowerShell 5.1.

~~~powershell
$source = (git rev-parse HEAD).Trim()
$stage = Join-Path $PWD "dist/portable/scrcpy-seamless-win-x64-g$($source.Substring(0, 8))"

.\scripts\stage-portable.ps1 -SourceSha $source -PackageDirectory $stage
$version = (Get-Content -LiteralPath "$stage/build-provenance.json" -Raw | ConvertFrom-Json).Version
$archive = Join-Path $PWD "dist/portable/scrcpy-seamless-$version-win-x64.zip"
.\scripts\package-portable.ps1 -SourceSha $source -PackageDirectory $stage -ArchivePath $archive
.\scripts\package-portable.ps1 -SourceSha $source -ArchivePath $archive -VerifyOnly
~~~

Staging uses the exact SDK in global.json, locked restore and a Release
self-contained win-x64 publish. It uses the Desktop project version unless
an explicit -Version is supplied. It checks the actual Desktop informational
version against the selected version and Git SHA. The optional
-DotnetPath selects a trusted local installation of the exact SDK.
-Offline requires a prepopulated SDK and NuGet cache, and restores exclusively
from local inputs. -NativeExecutablePath, -ServerArtifactDirectory and
-RuntimeArchiveDirectory can select existing build outputs and downloaded
ZIPs outside the checkout. The selected artifacts still pass the same gates.

The package stage contains a README, license notices, a CycloneDX 1.6 SBOM,
build provenance, the runtime manifest and the complete SHA-256 inventory.
The SBOM covers the RID-specific Desktop graph, its published runtime
assets and the bundled native files. Managed package notices come from the
restored NuGet archives. Static dependencies have separate upstream notices
and corresponding-source obligations. See [Third-party components](../../THIRD_PARTY.md)
before public distribution.

The ZIP writer fixes the entry order and timestamps, writes a SHA-256 sidecar
and verifies a new extraction in a directory with spaces. Staging and
verification admit the exact runtime and published dependency paths. The
check rejects reparse points, unsafe Windows path names, case-insensitive
duplicates, extra files and hash drift. Independent extraction checks local
integrity using the stream whose hash was verified. The verifier accepts at
most 1,024 entries, 512 MiB each for the archive and expanded contents, 128 MiB
per extracted file and 512 bytes for the checksum sidecar. Compiler output
reproducibility and public provenance attestation
are separate claims.

The [legacy 1.x and Desktop DEV procedures](../PACKAGING.md) remain available
for earlier packages. Run the offline fixture for the new archive path with:

~~~powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\portable-package.Tests.ps1
~~~
