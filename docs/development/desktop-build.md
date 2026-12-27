# Desktop build foundation

Phase 2 introduced the buildable .NET/Avalonia scaffold. Phase 3 adds the
headless [Core and Infrastructure foundation](desktop-configuration.md). It is
**not** the production launcher or a replacement for the 1.x portable package.

## Pinned inputs

| Input | Exact version | Source and role | License |
| --- | --- | --- | --- |
| .NET SDK | 10.0.401, Windows x64 | [Microsoft SDK release](https://dotnet.microsoft.com/en-us/download/dotnet/10.0); build/test/publish toolchain | [Windows .NET Library License](https://github.com/dotnet/core/blob/main/license-information.md) for this binary distribution; bundled notices are authoritative |
| .NET target | `net10.0` | Compile target; SDK and runtime versions are distinct | Same distribution terms apply to self-contained runtime payloads |
| Avalonia, Desktop, FluentTheme | 12.1.3 | [Avalonia packages](https://www.nuget.org/packages/Avalonia/12.1.3); desktop presentation only | MIT |
| Avalonia.Headless.XUnit | 12.1.3 | [NuGet](https://www.nuget.org/packages/Avalonia.Headless.XUnit/12.1.3); in-memory UI smoke test | MIT |
| xUnit v3 Microsoft Testing Platform v2 | 3.2.2 | [NuGet](https://www.nuget.org/packages/xunit.v3.mtp-v2/3.2.2); compatible with the pinned Avalonia headless test adapter | Apache-2.0 |

The official SDK ZIP URL is
`https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.401/dotnet-sdk-10.0.401-win-x64.zip`.
Its SHA-512 from [Microsoft release metadata](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json)
is:

```text
24b670ad3d923bfcf47df6c3b034152398b42f6dbc388e10d783aee1cfb5e5817d399fc0ae2a12cfa822a55e61d34830ccb15c50ef6efee437ab874bb7c79430
```

`global.json` requires that exact stable SDK and looks first in the ignored
`work/dotnet-sdk-10.0.401` directory, then in the installed SDKs. A .NET
runtime by itself cannot build the solution. To bootstrap a clean Windows
checkout without an administrator or machine-wide install, run the
[bootstrap script](../../scripts/bootstrap-dotnet.ps1) from the repository
root in PowerShell:

The script reads the exact SDK version from `global.json`; it does not keep
a second version constant. Its pinned SHA-512 must be reviewed and updated
with any future SDK change. A mismatched download is rejected.

```powershell
$sdk = powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./scripts/bootstrap-dotnet.ps1
& $sdk --version
```

The final command must print `10.0.401`. The script downloads the official ZIP
only when needed, checks SHA-512 before extraction, rechecks a cached ZIP and
prints the local `dotnet.exe` path. An existing exact SDK installed
elsewhere also works through the `global.json` host fallback. Build outputs,
NuGet caches and the downloaded SDK are local artifacts; do not commit them.

## Build and test

From the repository root, after bootstrapping:

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$sdk = powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./scripts/bootstrap-dotnet.ps1
& $sdk restore ./ScrcpySeamless.slnx --locked-mode
& $sdk build ./ScrcpySeamless.slnx --no-restore --configuration Release
& $sdk test ./ScrcpySeamless.slnx --no-restore --configuration Release
```

For a machine-wide exact SDK, replace `& $sdk` with `dotnet`. The solution
contains three projects under `src/desktop/`: Core (headless domain/application
policy), Infrastructure (ADB/filesystem effects, referencing Core), and Desktop
(Avalonia presentation). Phase 5B composes Infrastructure only for an explicit
normal data-root mode; preview remains a fixed in-memory scenario. `tests/desktop/`
contains Core, Infrastructure and Avalonia.Headless suites. These require no
Android device, ADB/native child, or personal configuration.

`Directory.Build.props` enables nullable analysis, SDK analyzers,
warnings-as-errors, deterministic compilation and package lock files.
`Directory.Packages.props` pins direct NuGet dependencies centrally; checked-in
`packages.lock.json` files lock their transitive graphs. CI should use
`restore --locked-mode`. Avalonia 12 enables compiled bindings by default; the
Phase 5A views and repeated-item templates provide `x:DataType` where the type
is known.

The currently newer xUnit v3 4.0.1 cannot be substituted alone: with
Avalonia.Headless.XUnit 12.1.3, test discovery failed with a
`MissingMethodException` in `AvaloniaFactDiscoverer`. The pinned xUnit v3
3.2.2 passes. Upgrade the headless adapter and xUnit together only after a
real compatibility check.

The Desktop project declares both Windows and Linux publish graphs.
Use [Linux packaging](linux-packaging.md) for the Linux build. Build a
reviewable Phase 5B DEV application from a committed source state with:

```powershell
$sourceSha = (git rev-parse --short=8 HEAD).Trim()
$developmentDirectory = "./dist/dev/scrcpy-seamless-desktop-p05b-g$sourceSha"
& $sdk publish ./src/desktop/ScrcpySeamless.Desktop/ScrcpySeamless.Desktop.csproj --configuration Release --framework net10.0-windows10.0.19041.0 --runtime win-x64 --self-contained true --no-restore --output $developmentDirectory
& "$developmentDirectory/ScrcpySeamless.Desktop.exe" --preview --scenario=fallback
```

The explicit `--preview` mode is visibly marked as simulated. Scenarios are
`empty`, `usb`, `fallback`, `unauthorized`, `offline`, `failure`, and `reconnect`;
select them in the UI or pass `--scenario=<id>`. The default theme choice is
System and follows Avalonia's system theme inheritance; `--theme=light` and
`--theme=dark` override it only in memory. `--details=expanded` opens the
synthetic device's Connection details. The preview-only `--ui-scale=1.5`
exercises shared typography and layout metrics without writing a preference;
supported values are `1`, `1.1`, `1.25`, and `1.5`. For a filtered Settings
example, use `--preview --page=settings --search=audio-output-buffer`. Settings
categories use a compact selector at narrow widths. Ctrl+F focuses option
search while Settings is active. Preview mode
does not discover or pair devices, start the native child, read/migrate user
configuration, or send activation to the personal installation.

Windows narrower than 780 logical pixels start with a compact navigation rail.
The sidebar remembers manual choices separately for narrow and wide layouts
within the window. Resizing keeps the current draft, search and session owners.
Settings section buttons stay visible above the editor. Compact mode accounts
for both height and text scale. Mirroring and Shortcuts share the configuration
toolbar. Appearance keeps its own **Save changes** and **Discard changes**
actions below the scrolling editor.
Navigation uses short opacity and press transitions when Windows client-area
animations are enabled at window creation.

The interaction reference was Filee 2.4.1. Its compact sidebar, prominent
first action and restrained motion informed this layout. Seamless uses its
own controls, colors, glyphs and application state. The reviewed
[Filee tag](https://github.com/KnifeLemon/Filee/tree/v2.4.1) and local
2.4.1 portable documentation were used for reference.

Normal settings mode requires exactly one explicit storage switch. For isolated
local validation use `--dev-data-dir=<absolute directory>` and optionally
`--legacy-dev-dir=<absolute legacy app directory>` for explicit migration
inspection. `--portable` writes under the executable's `data/`; `--installed`
uses the current user's local application data directory. No mode falls back
to another root after an I/O error. A selected DEV root can contain real saved
settings and is **not** a side-effect-free preview. For the Phase 5B test root:

```powershell
& "$developmentDirectory/ScrcpySeamless.Desktop.exe" '--dev-data-dir=D:\My Projects\scrcpy-seamless\.dev-data\p05b' --page=settings
```

The normal Desktop saves profiles and preferences on explicit save. It does not
discover a phone, run ADB, start native mirroring or infer online availability.
The self-contained directory is a local development artifact, not a release or
replacement for a legacy DEV package. Distribution-license review remains
later work.

### Phase 5C isolated device-enabled DEV bundle

Phase 5C selects `--device-runtime=<absolute directory>` only with an explicit
`--dev-data-dir=<absolute directory>`. Neither preview nor settings-only startup
contacts ADB; device-enabled startup attaches the validated bundle but does
not refresh, pair or mirror until an explicit action. The source-built native
client and Android server are combined with hash-checked reviewed imported
ADB/SDL/FFmpeg binaries and image resources. This DEV manifest does not
replace or modify the canonical 1.x release manifest. The staging script
copies only its exact dependency list, never the prior DEV app directory or
personal configuration.

After all source commits and validation, stage the exact HEAD once:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\stage-desktop-device-dev.ps1
$sourceSha = (git rev-parse --short=8 HEAD).Trim()
$package = (Resolve-Path ".\dist\dev\scrcpy-seamless-desktop-p05c-g$sourceSha").Path
& "$package\ScrcpySeamless.Desktop.exe" --preview --scenario=fallback
& "$package\ScrcpySeamless.Desktop.exe" '--dev-data-dir=D:\My Projects\scrcpy-seamless\.dev-data\p05c' --page=settings
& "$package\ScrcpySeamless.Desktop.exe" '--dev-data-dir=D:\My Projects\scrcpy-seamless\.dev-data\p05c' "--device-runtime=$package\runtime" --page=devices
```

The last command can affect the previously authorized shared ADB daemon only
after a user selects Refresh/Pair/Connect/Mirror. Keep one active mirror during the
initial hardware smoke. Session-scoped sanitized lifecycle JSONL is written
under `.dev-data/p05c/native-sessions/`; its timestamps are local receive
times, not native event-emission times. The later successful Phase 5C device
smoke is recorded against its exact earlier source/package in the
[device smoke report](phase5c-device-smoke.md), not against a Phase 5D build.

### Phase 5D acceptance bundle

Phase 5D stages a separate self-contained directory from a **clean committed
source tree** under `dist/dev/scrcpy-seamless-desktop-p05d-g<short SHA>`.
The reviewed native client and Android server are reused only when their
source fingerprints and artifact hashes still match. The staging step keeps
project and imported-runtime notices, and excludes publish PDBs that are not
needed for manual acceptance. The ZIP step writes a full per-file hash inventory
and a SHA-256 sidecar, then verifies extraction to a temporary path containing
spaces. These checks establish local consistency with the recorded manifest;
they are not a signature or a public distribution-license review.

After code and documentation commits, run the following from the repository
root. Neither script overwrites an existing package or archive:

```powershell
$sourceSha = (git rev-parse HEAD).Trim()
$shortSha = $sourceSha.Substring(0, 8)
$package = Join-Path (Resolve-Path '.\dist\dev').Path "scrcpy-seamless-desktop-p05d-g$shortSha"
$archive = "$package.zip"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\stage-desktop-device-dev.ps1 -PackageDirectory $package
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-desktop-device-dev.ps1 -PackageDirectory $package -SourceSha $sourceSha -ArchivePath $archive
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-desktop-device-dev.ps1 -SourceSha $sourceSha -ArchivePath $archive -VerifyOnly
```

For local Phase 5D use the separate root
`D:\My Projects\scrcpy-seamless\.dev-data\p05d`; create it only if absent,
never reseed it from earlier DEV or personal installations. The exact frozen
artifact commands and pending phone/cold-start checks are in the
[acceptance procedure](phase5d-manual-acceptance.md); results and limitations
are in the [acceptance matrix](phase5-acceptance.md). Preview remains entirely
in-memory; settings-only mode needs the data root but no device runtime;
device-enabled mode adds `--device-runtime=<package>\runtime` and still requires
an explicit user action before discovery, pairing, connection or mirroring.

### Phase 6C machine-route DEV bundle

Phase 6C stages a separate `p06c` bundle from a clean committed source tree.
The build must use the newly source-built machine-capable production native
executable; Android server and reviewed runtime imports may be reused only
after the staging script verifies their unchanged inputs and exact hashes.
The runtime manifest adds the machine contract from
[`runtime-contract.json`](../../spec/desktop-native/runtime-contract.json),
and the archive includes the yyjson MIT notice. The package verifier extracts
the ZIP into a temporary path containing spaces and checks its complete file
inventory. These are local consistency checks, not a signature or a public
distribution review.

After committing code and validation records, use a clean source tree and the
exact commit SHA from `git rev-parse HEAD`:

```powershell
$sourceSha = (git rev-parse HEAD).Trim()
$shortSha = $sourceSha.Substring(0, 8)
$package = Join-Path (Resolve-Path '.\dist\dev').Path "scrcpy-seamless-desktop-p06c-g$shortSha"
$archive = "$package.zip"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\stage-desktop-device-dev.ps1 -PackageDirectory $package
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-desktop-device-dev.ps1 -PackageDirectory $package -SourceSha $sourceSha -ArchivePath $archive
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-desktop-device-dev.ps1 -SourceSha $sourceSha -ArchivePath $archive -VerifyOnly
```

For local normal Desktop use `.dev-data/p06c`, creating it only if missing and
never copying personal or earlier DEV profiles into it automatically. Preview
still uses only in-memory state. Settings-only mode needs the selected data
root but no device runtime; device-enabled mode adds the explicit compatible
`--device-runtime=<package>\runtime` and still performs no discovery or Mirror
on startup. A phone-backed acceptance run is separate from package verification.
The exact local Phase 6C artifact and proposed manual checks are in the
[Phase 6C acceptance procedure](phase6c-manual-acceptance.md).
