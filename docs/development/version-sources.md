# Build and version sources of truth

The native source track and the frozen 1.x release have separate version and
provenance inputs.

| Boundary | Canonical input | Current meaning |
| --- | --- | --- |
| Frozen 1.x version, imported native baseline and reviewed runtime hashes | [`release-manifest.json`](../../release-manifest.json) | `1.0.0`, build `20260915.3`, scrcpy 4.0 runtime. Building another 1.x archive requires matching historical source and runtime. |
| scrcpy-derived source protocol/version | Native [`meson.build`](../../src/scrcpy/meson.build) and Android [`build.gradle`](../../src/scrcpy/server/build.gradle) | 5.0.1 in both components. The [metadata check](../../scripts/check-build-metadata.ps1) requires agreement with the current native runtime archive pin. |
| Native development dependencies | [`native-toolchain.json`](../../scripts/native-toolchain.json) and [`portable-runtime.json`](../../scripts/portable-runtime.json) | Exact archive pins and the individual reviewed imports for the current 2.0 runtime. |
| Android build dependencies | [`server-toolchain.json`](../../scripts/server-toolchain.json), checked-in Gradle wrapper and Gradle files, [buildscript lock](../../src/scrcpy/buildscript-gradle.lockfile), [server lock](../../src/scrcpy/server/gradle.lockfile), and [verification metadata](../../src/scrcpy/gradle/verification-metadata.xml) | Fixed JDK and SDK-tool archive checksums, direct versions, strict resolved-version locks and SHA-256 checks for the approved Maven artifacts. The server build requires these inputs; [regeneration](server-build.md#maintaining-gradle-dependency-state) is a separate maintenance action. |
| Desktop SDK and direct packages | [`global.json`](../../global.json), [`Directory.Packages.props`](../../Directory.Packages.props) and project `packages.lock.json` files | Exact stable .NET 10 SDK, central NuGet package versions and locked transitive graphs. The local SDK bootstrap reads `global.json`. |
| 2.0 Desktop package version | [`ScrcpySeamless.Desktop.csproj`](../../src/desktop/ScrcpySeamless.Desktop/ScrcpySeamless.Desktop.csproj) and optional staging `-Version` | Staging verifies that the built assembly reports the chosen version and the source SHA. |
| Upstream integration | [Upstream baseline](../upstream/BASELINE.md) and [port decisions](../upstream/PORTS.md) | Records upstream source identity, ported behavior, local adaptations and scoped omissions. |
| Phase 2 development artifact identity | Git HEAD plus the `p02` identifier in the artifact name and SHA-256 sidecar | Traceability for a local artifact, not a product release version or Git tag. |

Run `scripts/check-build-metadata.ps1` when editing these boundaries. It checks
cross-file version agreement. Reproducibility and device behavior require
separate verification.
