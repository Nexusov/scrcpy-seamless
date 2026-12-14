# Specification agent guide

Phase 6B `internalOnly` entries are native machine-bootstrap switches. Generate
their native declarations, but exclude them from Core, Desktop resources,
the legacy catalogue, public option reference and ordinary native help.
Preserve the historical Phase 3 fixtures and test these entries separately.

The Phase 6A Desktop/native source of truth is
desktop-native/PROTOCOL.md with independently authored golden payloads and
byte counts under desktop-native/golden/ and complete accepted/rejected cases
under desktop-native/conformance.tsv. Both codecs consume the same case file;
do not keep independent expected-result lists. It is separate from option metadata
and the Android device protocol. Do not generate expected vectors from one
codec and call that cross-language validation.
The `desktop-native/runtime-contract.json` build claim is copied into 6C DEV
runtime manifests; the Infrastructure parity test checks its product, version
and required capabilities against the managed protocol constants. Keep
`audio-mute-v1` optional except for start-muted requests. The claim
also declares a separate ConnectionPlanVersion for the bounded launch-plan
bootstrap and ShortcutBindingsVersion for focused semantic keyboard remapping,
without changing IPC v1. Missing older claims are incompatible with
the new Desktop host, not evidence of corrupt historical bytes. The claim does
not replace the actual native handshake.

`options/native-shortcuts.json` is the bounded semantic keyboard catalog.
SpecGen projects its identities, contexts, aliases and condition references to
native/Core definitions. Preserve native execution gates and reject conflicting
effective maps; do not hand-edit either generated action catalog. Native option
overrides use the existing mirroring configuration draft and schema.

The current native option source follows the 5.1 adaptation. Keep the
released 1.x launcher catalogue on the 4.0 option surface using the legacy
exclusion and enum/description projections. Verify the historical fixture
without regenerating its expected values from current output.

Scope: `spec/`.

The separate Android control-channel contract is `device-protocol/PROTOCOL.md`.
Its independent literal/boundary/UTF-8 goldens feed actual C/Java codecs through
`scripts/test-device-protocol.ps1`. Preserve unsigned bit patterns, strict
NUL-free text versus binary UHID data, and both actual interop directions.
Never regenerate expected bytes from a production serializer or equate this
control-codec lane with media/device/runtime validation.

Read the root `AGENTS.md` and [option development guide](../docs/development/options.md) before changing option metadata.

`options/options.yaml` is canonical static CLI and option data. The SpecGen typed contract/validator implements structural interpretation, and `options/options.schema.json` is a generated artifact. The spec version is independent of product and persisted-configuration versions. Change the spec, not its generated native, Core, legacy launcher, schema, or Desktop resource outputs; then regenerate and verify them with the pinned .NET SDK:

```powershell
$sdk = ./scripts/bootstrap-dotnet.ps1
& $sdk restore ./ScrcpySeamless.slnx --locked-mode
& $sdk run --project ./tools/ScrcpySeamless.SpecGen/ScrcpySeamless.SpecGen.csproj --configuration Release --no-restore -- generate
& $sdk run --project ./tools/ScrcpySeamless.SpecGen/ScrcpySeamless.SpecGen.csproj --configuration Release --no-restore -- verify
```

`verify` must be read-only and fail on generated drift. Keep stable semantic string option IDs and explicit classification, alias, argument, and resource semantics. Native `OPT_*` numbers are private compiler dispatch values, never persisted or used as IPC identity. Complex conditional behavior belongs to named typed `RuleId` validators in Core; do not encode a programming language in YAML. Preserve upstream help-text attribution and run native, Core, and legacy option tests after spec changes.
