# Desktop scaffold agent guide

Build net10.0 for Linux x64 and net10.0-windows10.0.19041.0 for Windows.
Select the embedded runtime and updater asset for the host OS. Keep shared
toolbar, preview, OCR and update actions backed by the host adapters.
Linux activation uses a same-user socket per data root. Preserve the package
lease, explicit update authorization and backup when replacing a portable tree.
See ../../docs/development/linux-packaging.md.

Keep first-profile setup explicit. The Devices shortcut may save only the
first profile from a fresh selection with no other pending edits. It must
never launch the mirror as a side effect. Explicit Wi-Fi connect may save
the first phone only when the button names that action and fresh discovery
confirms the same unambiguous endpoint and selection. Reuse the selected-device association checks
and never replace unstaged input. Profiles can stage edits separately or stage
and save through the shared configuration owner. Keep the scope of each save
and discard action visible. Preserve catalogue and CLI search when shortening
option labels.

Settings → Shortcuts edits native keyboard overrides in the existing detached
mirroring option draft. Keep Apply/Cancel and committed launch snapshots; do
not create another preference store. Generate action/default/condition data
from `spec/options/native-shortcuts.json`. The separate control-center editor
retains its own focus scope. Native edits apply only at the next launch, never
through Desktop input injection. Hash-valid older runtime archives can remain
integrity-verifiable while incompatible with current host invocation claims.

Normal no-argument startup defaults to portable storage and validates only the
adjacent package runtime. Installed mode also uses that runtime; DEV keeps its
explicit opt-in runtime selection and isolated root. Preview never resolves
persistent adapters. Do not search the working directory/PATH for a runtime or
substitute the legacy host when the machine bundle is missing/incompatible.
Normal startup waits asynchronously for activation, runtime validation and the
initial configuration read before handing ownership to the visible shell. Keep
the waiting startup window cancellable. Normal close settles activation and
release checks and diagnostic export before disposing their adapters. Normal
primary window startup starts one bounded release check without waiting for it.
Settings → Updates can request the same check. Preview and navigation perform
no request. Portable installation requires separate user confirmation, GitHub's
immutable release asset digest, verified staging and normal close settlement.
The helper waits for the exact parent and the commit receipt before replacing
the package. Preserve the portable `data/` and the prior folder. Historical
managed launcher adapters are test fixtures only.

Keep English and the trusted language index embedded. For new UI keys, update
the matching `lang/*.json` packs and their catalog sizes and hashes. When
keeping published packs pinned, supply the whole new group for every locale
through `PresentationText.CompleteGroup`. Reject partial groups. Run
`LanguageSettingsTests` and `LanguagePackStoreTests`. Language selection acts
immediately and must not reload drafts, commit unrelated settings or start a
download on launch. Preview stays independent of network and saved language.
Keep sidebar language selection on the same adapter as Appearance. The sun
and moon toggle the appearance draft without committing other settings.
Use the committed appearance preference for the initial Mirror tools visibility.
Keep changes made in a running mirror local to that window across reconnects.
Load phone apps only on explicit picker open or refresh. Keep list navigation
separate from choosing an app and starting a mirror. Keep app, mode and audio
choices scoped to one launch. Keep app and preset fixed after acquisition.
Only update live PC playback after the same owned session acknowledges the
negotiated mute command. Never infer audible output from that acknowledgement.

Keep Connection Doctor read-only. Share CaptureLaunchTarget and PrepareLaunch
with Mirror, which must also check the click-time selection after reading the
committed revision and reserve the profile at acquisition. Keep process exit,
typed Stop faults and disposal separate through the Core native contracts.
Use the embedded scripts/portable-runtime.json catalog for production import
pins. Never load a replacement catalog from the installation directory.
Run one cancellable phone search after a validated primary opens. Only this
search and the main Find devices action may reconnect an unambiguous saved
route on an empty scan. Keep Doctor, wizard and USB-watch scans observational.
Preserve explicit choices and require fresh ADB confirmation before offering
Mirror. Never pair, save a profile or start mirroring as a search side effect.
Keep the phone summary tied to the owned session while mirroring. Never
project a later scan onto it or display unknown channels as measured.
For the Desktop clipboard default, keep
preflight and machine argument generation on EvaluateForDesktop. Preserve
explicit false, the global autosync opt-out and the standalone CLI default.

Phase 6A adds Infrastructure framing and JSON codecs. Phase 6B adds the
owned `MachineNativeHost` and typed Core interactive-session observations.
Phase 6C selects it for a compatible explicit device-enabled DEV runtime;
the separate legacy launcher/package stays available. One Desktop owner must
drain the bounded lifecycle stream regardless of the visible page.
The concurrent Sessions workspace retains at most eight independent child
entries. Selection and navigation never transfer ownership; keep one lifecycle
consumer per child and its profile reservation until exact cleanup settles.
Control-center shutdown settles every owned entry, including failed cleanup
and late acquisition. Diagnostics reads those owners' bounded snapshots only.
The explicit DEV evidence action reads an immutable allowlisted snapshot from
that owner; never add a second lifecycle reader or serialize live configuration,
exceptions or process objects. Retain typed completion/cleanup before release.
JSONL export uses a separate allowlist with export-local identity ordinals and
CreateNew semantics. Optional negotiated generation counters use the same
bounded lifecycle projection. A missing measurement stays unavailable.
Preview must remain side-effect free. Exact wire rules live in
../../spec/desktop-native/PROTOCOL.md and process policy in
../../docs/development/desktop-native-runtime.md.
User-requested machine Focus delegates Windows foreground permission only to
the retained live child before command publication; denial remains best effort.
Keep Win32 in Infrastructure and never infer foreground ownership from Applied.
Sidebar density is window-local. Keep navigation labels accessible and preserve
the current workspace and draft when it changes. Keep optional transitions
independent of device work and respect the OS animation preference.
Store requested palette colors in the existing appearance draft. Preserve
older preference files and compute effective contrast only in presentation.

Scope: `src/desktop/`.

Read the root `AGENTS.md`, the active Seamless 2.0 execution plan and the
[Desktop build guide](../../docs/development/desktop-build.md).

Phase 3 adds headless Core device/configuration/connection contracts and
Infrastructure filesystem/ADB adapters. Keep Core independent of Avalonia,
Win32, Process, concrete filesystem and IPC. Phase 5A provides reusable product
Views/ViewModels and explicit, side-effect-free preview composition. Phase 5B
may wire the existing Infrastructure configuration and migration adapters only
at the Desktop composition root: select one explicit data root, keep edits
detached, and use separate revision-checked configuration and Desktop-preference
documents. Preview must remain in-memory and must not construct real adapters.
Phase 5C attaches explicit DEV-only discovery, pairing/connection, committed-snapshot
launch and a replaceable legacy native adapter. Do not start ADB on page open,
infer USB/network physical identity, launch from dirty drafts, or report a
channel ready from process existence. Close settles owned ADB/native work
after the accepted save/discard decision; preview remains in-memory. Phase 6
machine events must not infer audio/control readiness from video events. Read the
[configuration and boundary guide](../../docs/development/desktop-configuration.md)
before changing v2 persistence, migration, ADB, activation or native-host APIs.
The validated ADB 34.0.5 DEV runtime selects Openscreen only through explicit
Desktop composition settings on child processes that may start the shared
server. Never reset a pre-existing shared ADB server as an automatic repair.

Collapsing Wi-Fi setup keeps a transient draft. Retain the original QR scan
and deadline with a visible cancel action. Keep manual and discovered targets
separate and never persist or log pairing codes or QR invitations.

Phase 4 option descriptors under Core are generated from
`spec/options/options.yaml`. Change the spec and run SpecGen; do not hand-edit
generated descriptors. Core owns stable option IDs and resource keys but must
not embed or load localized strings. Generated English option text belongs to
`ScrcpySeamless.Desktop/Resources/Options/` for presentation use. Keep
conditional option validators as named typed Core rules, and preserve unknown
v2 option values while reporting them as unsupported for execution.
For editable native scalar integers and bitrates, validate the parsed base-zero
value shared by ranges and conditional rules while preserving stored spelling.
Keep the legacy catalogue's projected regex fields unchanged.

Keep direct NuGet versions in `Directory.Packages.props`, the exact SDK in
`global.json`, and transitive dependency graphs in project lock files. Use
compiled bindings for typed Avalonia views. Verify locked restore, Release build
and all Core/Infrastructure/Avalonia headless tests after changing these projects.

Preserve both previous digests and complete RC5 and RC6 supplements for
offline language upgrades. Bind grid previews and focus to the exact live
session. Require matching runtime source for app-only audio. A refresh
must not silently turn a filtered launch into unrestricted capture.
Keep app enumeration, image transfer and OCR explicit.
Bind phone operations to the selected live transport and settle them on
close. Never persist QR secrets or commit one-session options to profiles.
