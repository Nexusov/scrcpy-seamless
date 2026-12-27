# Phase 3 desktop configuration and application boundaries

Phase 3 provides a headless C# foundation. The current WinForms/PowerShell
launcher and canonical 1.x package do not consume these classes yet; no user
configuration is migrated merely by building or testing the solution. Phase 5A
introduced the Avalonia shell and an explicitly simulated preview. Phase 5B
adds an opt-in normal settings composition with real local files. Phase 5C
adds device operations only for `--dev-data-dir=<absolute>` together with
`--device-runtime=<absolute>`. Preview still constructs no persistent, ADB,
activation or native adapters.

## Release metadata and updates

`IReleaseChecker` takes the actual current product SemVer and an explicit
Stable/Prerelease channel. Constructing its GitHub adapter performs no request.
The primary normal window checks once after opening, without delaying startup.
Changing the release channel clears the last offer until another check finishes.
Stable builds check stable releases by default. Prerelease builds also check
prereleases. Settings → Updates offers the channel and a manual check. Both
paths share one in-flight request to the fixed official repository endpoint.
The metadata request has no periodic poll, redirect, remote HTML display or
automatic retry. The adapter owns and disposes request, response, body and cancellation
timer; one call is bounded to ten seconds, 256 KiB, 30 entries and JSON depth 32.
Returned links are constructed under the official release-tag URL after
validation, rather than trusting remote `html_url`. NoNewerRelease describes
the checked 30-entry window. A newer release adds an **Update available** button
to the sidebar. In a portable installation it opens a local installation
confirmation. Approved installations use the same close-time save decision and
session shutdown as ordinary Close. Preview, secondary activation and
navigation do not check for releases. Normal close cancels and joins outstanding
checks, downloads and link operations before disposing the adapter. See
[portable updates](portable-packaging.md#update-a-portable-installation) for the
supported package and local rollback procedure.

## Desktop language and window controls

The main Desktop window draws its own caption and accessible minimize,
restore/maximize and close buttons. Closing still uses the normal save and
session-settlement guard. Native mirror windows have a separate lifetime.

The English UI and generated option resources ship in the Desktop assembly.
The embedded `lang/catalog.json` pins the locale, display name, exact byte
count and SHA-256 of each optional JSON pack. The package excludes the pack
files. The application reads only its current data root and never requests
translations at startup. Preview uses English without a persistent adapter.

Selecting a language in the sidebar or **Settings → Appearance** downloads a missing pack from
`Nexusov/scrcpy-seamless`, commit `18e0639120d2879a86f3315d1f42cde2563275a7`, under `lang/`. The
download has a 30-second budget and a 256 KiB cap. Redirects are disabled.
Locale, schema, complete key set, nonblank messages and formatting fields
must match before a separate temporary file replaces the destination.
The catalog and packs must be published together for the corresponding
build. A changed upstream file cannot replace an older pinned pack.
The pinned v1 translations predate scrcpy 5.1. Desktop supplies the three
`vd-name` strings for each supported locale from a small embedded resource
only when the entire triplet is absent. Installed RC4 and RC5 packs are
recognized by their pinned digests. Embedded supplements fill only complete
missing groups, including the RC6 toolbar, grid and app audio messages and
the `launchUi` group for launch choices and language search.
Partial groups fail. Downloads use only the current byte count and hash.
A new mirror receives a snapshot of the current toolbar labels at launch.
An open mirror retains its language until the next launch.

The portable cache and selection live under `data/translations/`. The
selection is independent of Apply/Cancel for appearance or mirroring drafts.
Switching to English or another valid installed language requires no network.
The sidebar opens a centered modal with the active language highlighted.
The dialog and Appearance list mark downloaded packs only after local validation.
English is built in. Searching the list filters the same rows without disk reads.
An outside press on the dimmed area dismisses the modal and consumes the click.
A successful choice closes the dialog. Errors leave it open for another choice.
Closing the dialog cancels a download started there and restores sidebar focus.
A missing or incompatible selected pack falls back to English and can be
downloaded again. Never remove English or the current selection. Close cancels
and awaits an outstanding download. Previously reported status messages and
external diagnostic identifiers can retain their original wording.

The sidebar theme button offers the opposite of the effective window theme,
including when Windows controls the current theme. It previews a change in
the existing appearance draft. Only saving the draft persists the choice.
Appearance retains all three options, with System as the initial default.

## Storage and authority

`ApplicationDataPaths.Resolve` takes explicit roots. Portable mode stores
`configuration.v2.json` at `<application>/data/`; installed mode stores it at
`%LOCALAPPDATA%/scrcpy-seamless/`. The path resolver does not probe for a
`portable.flag`; callers select a mode explicitly. Tests use synthetic roots
and isolated temporary directories, never the owner's portable installation.
Desktop normal startup defaults to portable. An explicit `--installed` or
`--dev-data-dir=<absolute directory>` selects a different root. The development override uses its exact
directory without appending `data`. Paths derive from the executable directory
or an explicit selected root, never the current working directory. A missing
document stays absent until Apply. Malformed or ambiguous launch arguments are
rejected. `--preview` accepts no storage selection and remains in memory even
when a real configuration exists nearby.

## Connection Doctor and mirroring settings

**Devices → Troubleshoot connection** opens Connection Doctor. It reads the current runtime result, latest device
and wireless discovery snapshots, last pairing and connection actions, and
the selected session entry. Opening it does no I/O. **Find devices** inside
Doctor only refreshes observations. An unavailable mDNS service is distinct from
an empty list. A nearby Wi-Fi service is never an implicit launch override.
A selection in open wireless setup must agree with the effective route.
An explicit manual address must also agree with the saved address. A port
refresh for one launch requires independent evidence from that scan.

Doctor and Mirror share the selection checks in `CaptureLaunchTarget` and
the profile, endpoint, option and reservation checks in `PrepareLaunch`.
Doctor evaluates the loaded profile and cannot certify connectivity, handshake
or recovery. Mirror captures the selection at click time, rechecks it after
reading the committed revision and reserves the profile before starting.

**Profiles → Connection mode** stores the existing v2 preference and
switching flag. New profiles use `Automatic` with `AllowFallback=true`.
`UsbOnly` and `NetworkOnly` require a matching identity, a matching
observed transport and `AllowFallback=false`. A strict selection keeps
the other address for later editing but excludes it from the launch plan.
Older builds cannot read these new enum values. Back up data before upgrading.

Legacy `Usb`, `Network` and `Automatic` profiles with switching disabled
keep the explicitly selected route even when the old preference differs.
The editor shows a manual placeholder until a new mode is chosen. Changing
an alias leaves these choices intact. Existing profiles permitting fallback
use automatic switching. The separate global Reconnect switch still applies. Unsupported option names
appear under Settings → Mirroring for individual removal from the draft.
**Save changes** saves the change and **Discard** restores the original values.

The unfiltered list starts with resolution, frame rate, playback sound,
clipboard sync and window visibility. Search matches the short label and hint,
the original catalogue text and the CLI name. **Details** exposes the exact
option, default and explicit override control. **Use default** removes the
override. An explicitly saved false or empty value can differ from absence.
The UI realizes a viewport of option editors. Recycled cards bind to row
drafts and disclosure state so scrolling cannot move edits between options.

The Desktop machine launch uses the generated default for
`clipboard-sync-on-copy` when absent. Explicit false and
`no-clipboard-autosync` suppress it. The CLI and legacy argument path remain
opt-in. After each binding, the first observed clipboard revision is a
baseline. New plain text may reach multiple active devices while unfocused.
Transient read or queue failures leave the same revision eligible until the
clipboard changes or the input binding is replaced.

## Phase 5C DEV device boundary

An explicit device runtime is validated against its separate DEV hash manifest
before ADB services or a native host are attached. An absent or invalid runtime,
including malformed or missing manifest fields, leaves normal settings editable
and blocks Mirror without rewriting the input files. After the primary window
opens with a validated runtime, Devices starts one cancellable search. The
main **Find devices** button repeats that search on demand. Preview, secondary
activation, configuration loading and navigation do not start a search.

The ready phone summary replaces the route list. Use **Switch phone** to
reopen the list when there are alternatives. The refresh icon repeats
**Find devices**. Connection details show fallback guidance and the optional
USB launch checkbox. One primary button switches between Start and Stop.
During mirroring the summary uses the acquired profile, with observed channel
details available on demand. A later discovery result cannot establish the
live transport after a handover.

An authoritative empty device list permits at most one connection attempt.
A saved service needs one unambiguous current connection advertisement.
Without a saved service, only a sole profile's exact connection address can
be tried. USB-only profiles, pairing ports, competing matches, pending edits
and an active setup flow exclude automatic connection. After a successful
command, a fresh device list must confirm the route. An unavailable phone
can be searched for again or reached through **Enter Wi-Fi address**.
There is no background pairing, recurring reconnect loop or automatic
mirror launch from this search.

**Set up Wi-Fi** takes one wireless discovery
snapshot. Choose **Search again** after
opening the phone's pairing-code dialog if that first snapshot was too early.
The interface distinguishes not searched, searching, empty, failed and cancelled
pairing discovery from USB transport observations. One fresh pairing service is
visibly preselected, multiple services require selection, and manual pairing
address entry is an explicit fallback. Pair eligibility and its visible reason
use the same validation. Changing or losing the selected pairing target clears
the code. The eye button hides or reveals the six digits, initially visible.
Closing Wi-Fi setup keeps the draft and visibility choice in memory. Reopening
refreshes discovery unless a QR operation is active. An unrelated service
disappearing does not invalidate a manual address.

An active QR invitation keeps its original two-minute discovery deadline
while collapsed. The owner can still cancel it from the Wi-Fi card. Reopening
does not start a second scan. Cancellation, expiry and leaving the Devices
view clear the invitation. Neither the invitation nor the code is saved to disk.
Pair never needs a connection endpoint and never connects automatically.
Refresh distinguishes a
failed/stale observation from an authoritative empty result; selecting a saved
profile does not select an ADB transport. Pairing and connection endpoints have
different purposes. An already paired endpoint can be connected manually when
mDNS discovery is unavailable. Pairing alone never saves a phone.
Starting a mirror remains a separate action.

Use either QR or a six-digit code. Pairing advances to the connection step.
Already paired phones can skip the first step. **Pair a different phone**
clears the previous target. A successful connect command needs a fresh
matching, available network observation before the UI reports readiness.

The main search can select one available phone and a uniquely matching
saved profile. Verified dual routes prefer USB in Automatic mode. Several
phones require a card selection. Ambiguous profiles require a manual choice.
A subsequent search can recompute its own selection but respects a manual
choice.

**Connect and save phone** can save the first profile after an explicit
Wi-Fi connection. The UI waits for publication of a fresh device list.
A single available route must match the requested address, with the same
selection, revision and setup context, and no other pending edits. A unique
existing profile can be selected without rewriting it. On success the wizard
closes. Ambiguity or a failed save leaves manual selection available.
**Save this phone** remains available for a first manual selection. Both
paths use the same association and revision-checked save. The device model
is optional display text only.
The profile is selected for a separate **Start mirroring** action. If ADB
lists a chosen service as a direct endpoint, first save can retain its
unique verified service name too. Discovery never rewrites an existing
profile. A current service selector mapping uniquely to a saved direct
address is valid for this launch only. Normal launch checks still apply.

**Enter details manually** opens a new
editor for the selected available device. It uses the same checks as
**Use selected device** in Profiles. The action copies a fresh, selected USB
serial into only the USB field, or a concrete network endpoint into only the
connection field. An opaque or unknown route remains manual; its display name
is never treated as identity. The action refuses to replace an unstaged editor
buffer. It neither pairs nor saves. **Keep as draft** stages an edit in memory.
**Save changes** stages any valid pending editor input and saves the shared
configuration against its loaded revision. The pairing endpoint remains
distinct from the connection endpoint.

Some ADB long listings omit the USB devpath. For an otherwise unknown row with
one valid `transport_id`, discovery asks the configured ADB server once for
`adb -d transport-id`: `-d` selects a USB transport, and the returned ID must
uniquely match that row in a stable second listing before it is labelled USB.
The probe is bounded and cancellable; failed, missing, duplicate, changed or
ambiguous evidence leaves the route unresolved. A transport ID is scoped to the
current ADB server and is never persisted as a device/profile identity. This
does not change the independently reported ADB authorization state or select a
row on the user's behalf. Multiple USB devices without explicit devpaths can
remain Unknown when ADB cannot select a unique USB transport.

Portable and installed startup validate the adjacent runtime using
`runtime/runtime-manifest.json`. Explicit DEV runtime selection uses
`runtime-dev-manifest.json`. Both require a compatible machine claim and
hashes for each runtime component. A hash-valid older DEV runtime without that claim is
reported as incompatible while Settings and stored configuration stay available.
No legacy child is launched as an automatic fallback. An explicit Mirror
still negotiates the actual child; preflight metadata alone is not proof of
runtime capability. Preview never constructs this validation path.

Mirror requires a selected saved profile, a fresh selected eligible
ADB transport and no pending profile/mirroring edits. It rereads the committed
v2 document and checks its byte revision against the loaded editor before
building an immutable native request. A fresh, uniquely associated connection
service or verified pair of USB and network observations can refresh an existing
route for this launch only. A changed port alone, model name or pairing service
cannot do this. An inconsistent manual target still blocks launch. No device
scan writes back to the profile or its draft.
Unknown or unsupported options block execution and retain their stored values.
Appearance edits do not block Mirror. The control center can own up to eight
session entries and reserves at most one live session per profile until cleanup
settles. Observed video presentation, audio and control have independent states.
For a selected USB transport, the machine launch plan includes a network
candidate only when the committed profile permits fallback. With reconnect
enabled this also permits [return to USB](../architecture/CONNECTION_MANAGER.md#returning-to-the-original-usb-route)
after stable network playback, including an initial Wi-Fi connection. A selected network transport may
retry its own saved endpoint even when cross-transport fallback is disabled.
Reconnect-specific option restrictions apply only when a reconnect target is
actually enabled; an unused saved endpoint does not block USB recording.

The machine adapter owns its exact native child, bounded lifecycle stream and
command channel. A shared ADB server remains outside that ownership. The old
named-event adapter is held by the historical test fixtures.
Same-user normal Desktop activation is scoped to the selected data root;
preview creates no activation endpoint. Accepted exit decisions cancel/settle
live work and stop the owned child. Superseded Pair/Connect operations remain
tracked through actual command cleanup even after cancellation or a rejected
replacement. A late native child remains owned if stopping it fails, and an
explicit Stop can retry. A failed native stop keeps the window and live device
actions available for a later Stop. If process exit was observed but the I/O
join timed out, disposal can rejoin the original tasks. The failed completion
stays failed and ownership is released only after cleanup settles. If native stop succeeds but ADB work has
not settled, the window stays open in a restricted state: device actions remain
disabled, drafts remain in memory, and Close can be retried after settlement.
Abnormal parent death is not yet a proven orphan-prevention mechanism.

## Phase 5B editing and Desktop preferences

`ConfigurationEditSession` loads the exact v2 byte revision and deep-clones the
baseline and working draft. A valid v2 file is authoritative; invalid or
inaccessible v2 remains an error, not an empty session or a migration trigger.
Apply validates the changed known options, captures an immutable candidate and
commits it against the loaded revision on a worker thread. A semantic no-op
does not rewrite JSON or rotate its backup. A conflict, busy writer, invalid
draft or I/O error leaves the draft for review; a failed reload blocks stale
edits and writes until a successful explicit retry. Cancel restores the latest
loaded or applied baseline without file I/O. Resetting an option removes only
that draft override. Unknown stored options and raw string spelling remain in
the complete dictionary, even when the visible editor is filtered.

Saved profiles share the configuration draft and keep stable `ProfileId` values.
The editor stages changes before Apply; a profile's displayed fields are saved
identities, not evidence of an available phone. Global mirroring options do
not become per-profile preferences. Start portable or installed Desktop with
`--import-legacy=<absolute app directory>` to offer a one-way import in Settings.
For example, use `ScrcpySeamless.Desktop.exe "--import-legacy=C:\Legacy copy\app" --page=settings`.
An isolated DEV root uses `--legacy-dev-dir=<absolute app directory>` instead.
The selection alone performs no import. The UI shows counts for a prepared
proposal and requires a separate confirmation. Migration uses
`LegacyMigrationCoordinator`, rechecks v1 snapshots under its established lock
order and reloads committed v2 before further editing. It never rewrites v1.
Preparation and confirmation both refuse an unstaged profile edit, including
invalid input. A prepared proposal remains available while that edit is
pending; after the edit is explicitly cancelled, confirmation may proceed.

The separate profile editor keeps unstaged input across page navigation and
blocks profile switching until that input is staged or cancelled. Cancelling
the current editor preserves staged profiles. **Undo all profile edits**
restores the saved profile list, while retaining pending reconnect and
mirroring option edits. **Save changes** on Profiles saves the shared group.
Saving from Settings cannot omit an unstaged profile edit. Reload is unavailable
while either the configuration draft or profile editor has pending changes.
After a failed authority reload, a clearly labelled "Discard edits and reload"
retry remains available so repaired files can be reopened. Apply or Cancel the
relevant edit before an ordinary reload. Closing the normal window
asks about both dirty save groups; a successful save advances each group's
baseline independently. If the second save fails, the first remains committed
and the failed draft stays open for review. Save and close owns editing across
both sequential writes: configuration, profile, preference and sidebar theme
edits stay unavailable until both writes settle. The window rechecks its dirty
and busy state before closing; a failed save releases edit ownership. Closing
the confirmation dialog with Escape or its title-bar close keeps the drafts.

Appearance and supported control-center shortcuts live in separate versioned
`desktop-preferences.json` in the selected data directory. Its read and atomic
write use a separate exact-byte revision and mutex. There is no cross-file
transaction. Missing preferences use in-memory defaults; invalid or future
versions keep their original bytes and render safe defaults until explicitly
reloaded. Appearance can preview before Apply and Cancel restores the committed
rendering; shortcut edits become active only after successful Apply. The
requested font remains saved even when the local font is unavailable and a
system font renders instead. Only implemented local command IDs can be bound;
disabled shortcuts have an explicit empty binding.

The mirror toolbar opens by default. Settings → Appearance stores
`HideMirrorToolsOnStart` only when the user turns this off. Desktop reads
the committed preference for each new child and sets `SC_PANEL_START_HIDDEN=1`
only for a hidden start. The native screen reads this once at initialization.
A reconnect retains the current visibility, including changes made with
the close button or the default Alt+F8 binding.

In Settings → Appearance, enter `#RRGGBB` colors for the accent,
window background, cards, and text. The swatches show the effective colors
in the active theme. Light and dark themes can adjust rendering for contrast
while saving the requested RGB values. A blank field uses its theme default.
Preference files written before the palette was added still load their
existing accent, theme, and other settings.

Settings → Shortcuts links to this existing Desktop editor and presents a
read-only, offline [native mirror shortcut reference](desktop-shortcuts.md).
The native modifier remains the generated `shortcut-mod` mirroring option;
the reference cannot change bindings or a running mirror.

The v2 document has `SchemaVersion: 2`, a list of `Profiles`, and global
`Mirroring` preferences (`Reconnect` and `Options`). A profile has a stable
`Id` that does not change when its USB serial, mDNS service, or network address
changes. `ProfileId` identifies a saved profile; optional `DeviceId` is an
application-assigned reference, not physical-device attestation. It is created
only when a caller explicitly sets it (for example with `DeviceId.New()`),
persists in v2 JSON and remains stable while that saved value is retained;
Phase 3 never derives it from ADB discovery or a hardware property. Two
profiles may describe the same handset. `UsbSerial` selects a USB ADB
transport, mDNS identifies an advertised service, and a network endpoint is a
host/port address that may change or be reused. USB identity, mDNS identity,
pairing endpoint, connection endpoint, alias and connection preference are
separate fields. IDs serialize as invariant GUID strings; endpoints serialize
as `host:port`, including bracketed IPv6.
Option values remain legacy booleans or strings; Phase 4 will define the
canonical option catalogue and rules. Unknown option names are preserved as
data rather than silently discarded.

`VersionedConfigurationStore` reads a validated snapshot and an opaque SHA-256
revision of the exact bytes. A save validates the new document, acquires a
short cross-process writer mutex, compares the expected revision, writes a
flushed temporary file in the same directory and atomically moves or replaces
it. Replacement writes `configuration.v2.json.bak` as the previous complete
v2 state. Invalid or unsupported v2 files are reported, not overwritten.
The store holds no lock across ADB, network, process launch or callbacks.

## One-way legacy migration

Configuration authority changes exactly once for the new 2.x architecture:
before a successful migration, v1 is the migration input; after a successful
migration, a valid v2 document is its only canonical configuration. The original
v1 files remain untouched for rollback/reference, but are never automatically
re-imported or synchronized with v2. A valid existing v2 always wins, including
when the legacy launcher subsequently edits v1. A corrupt v2 requires an
explicit recovery decision (`InvalidV2`); it never silently falls back to v1.
There are no two canonical writers and no bidirectional synchronization.

`LegacyConfigurationMigrator` is pure: it accepts the legacy
`app/phone.json` and `app/scrcpy-settings.json` contents and returns a v2
candidate or structured problems. It checks the actual 1.x phone shape,
including its serial/mDNS restrictions, and reports unknown fields or
unrepresentable values. A missing phone file does not create a profile;
missing optional phone mode is inferred by the legacy rule. Settings remain
independent of device setup. An initial profile ID is derived deterministically
from the v1 serial solely to make initial migration repeatable, not to prove
physical identity. After a v2 document is stored, that ID is saved and no
longer recomputed from transport data. A profile containing only `DeviceId` is
valid saved data but cannot form a `ConnectionPlan` until a USB or network
candidate is supplied.

`LegacyMigrationCoordinator` first checks for existing v2 authority, snapshots
both v1 files, computes/validates a proposal, then rechecks both exact byte
revisions under the legacy configuration mutex before the v2 atomic commit.
It reconstructs the candidate from locked source bytes at commit, so mutating
a preview cannot change the saved result. It never deletes or rewrites either
v1 file. Existing valid v2 wins on later runs; an invalid v2 file blocks
migration for explicit recovery. A leftover temporary file has no authority.

During migration commit the lock order is **legacy configuration mutex → v2
writer mutex**; the v2 lock is released before the legacy lock. Future code
requiring both must never acquire them in reverse order. Local file reads and
atomic replacement are part of this short critical section; ADB, network I/O,
process launch and UI callbacks are not. Contention returns `Busy`, and the v2
store still checks the expected byte revision before replacement.

The 1.x launcher remains a temporary compatibility path until Phase 11. When
the new Desktop becomes active, Phase 5 must isolate legacy compatibility so
simultaneous v1/v2 editing cannot silently diverge. An isolated generated
legacy view, unavailable legacy editing in the new flow, or another explicit
boundary may be considered there; Phase 3 chooses none of these mechanisms.
The `.bak` file backs up the previous v2 revision on replacement; the original
v1 files are the separate migration recovery source.

## ADB, activation and native process boundaries

Core defines semantic ADB results, discovery and pairing use cases. The
Infrastructure adapter executes ADB directly with `ArgumentList`, no shell,
owned cancellation/timeout and bounded output. Both redirected pipes keep
draining after their diagnostic capture caps, so additional output cannot
block the command on a full pipe. Cancellation or timeout terminates only the
invoked command process, then waits for it with a bounded cleanup deadline;
the persistent shared ADB daemon is not application-owned. A cancelled call
propagates cancellation while an internal timeout reports `TimedOut` through
the gateway. Device and mDNS text is parsed as untrusted input. The pairing
code is sent through redirected stdin, not a process command-line argument.
The generic runner accepts explicit child-environment settings but does not
select an ADB mDNS backend. The reviewed DEV runtime packages ADB Platform Tools
34.0.5-10900879. Its server selects the mDNS backend at server startup;
changing a later client environment does not change an already-running shared
server. A legacy runner explicitly selected Openscreen. During a subsequent
owner-run check with the phone pairing dialog open, `adb mdns services` returned
an empty list while `adb mdns check` returned `ERROR: mdns daemon unavailable`
with process exit zero. In [ADB 34.0.5's Bonjour implementation](https://android.googlesource.com/platform/packages/modules/adb/+/refs/tags/platform-tools-34.0.5/client/mdnsresponder_client.cpp),
that reply means the server's DNSService daemon query failed. The current
server is therefore on the Bonjour path at check time, but whether it selected
Bonjour initially or fell back from Openscreen is unknown. An empty service
list in this state is not evidence that the phone stopped advertising. The
gateway now checks mDNS health when the service list is empty and reports
unavailability separately from a healthy empty result. A controlled restart
with the exact same ADB binary hash and `ADB_MDNS_OPENSCREEN=1` selected
`Openscreen discovery 0.0.0`; with the phone's pairing-code screen open, the
Desktop displayed its pairing service immediately. This establishes that the
observed empty ADB result preceded UI parsing, and that Openscreen discovery
works in the tested setup. It does not establish why the earlier Bonjour
daemon query failed or whether a restart alone would have recovered it.
The validated runtime policy matches the reviewed ADB 34.0.5 executable by
SHA-256 and passes `ADB_MDNS_OPENSCREEN=1` to Desktop ADB children and the
legacy native child. The policy can select the backend only if one of these
children starts a server; it never changes or restarts an existing shared
server. Other ADB binaries inherit their normal environment.

Pairing codes are transient and absent from saved profiles, result/error
objects and diagnostics. After a network connection,
`adb -s <network-endpoint> shell getprop ro.serialno` reports an observed
device property, not a `UsbSerial` or proof that two transports reach the same
physical device.
A caller may compare it with an independently observed expected property as a
consistency check; a USB transport serial is never implicitly accepted as that
expectation. Pairing alone does not invent a connection endpoint.
The network endpoint used for pairing and the one used for connection remain
separate even when advertised by the same handset.

`ConnectionPlan` is an ordered description of preferred/fallback transport,
capabilities and bounded retry/failback policy. It does not run reconnection;
the native ConnectionManager belongs to Phase 8. Core also defines a
same-user, single-control-center activation contract and an owned native-host
start/stop/completion contract. Phase 5C wires the Windows same-user activation
channel and an isolated legacy native process adapter. Phase 6 still owns the
new Desktop/native machine protocol and crash-lifetime contract.
No Win32, named-pipe, HWND or legacy environment-variable detail enters Core.

### Wi-Fi mirroring when Wireless debugging is off

Android's Wireless debugging switch controls the paired TLS ADB route.
A saved pairing or connection endpoint does not start a listener when the
device disables that route. The Android 17 ADB Wi-Fi improvements apply to
trusted networks with Wireless debugging enabled.
[Android ADB documentation](https://developer.android.com/tools/adb#connect-to-a-device-over-wi-fi).

Classic ADB TCP/IP is a distinct route. On compatible devices, an authorized
USB debugging connection can enable it before the cable is removed. The
native CLI already supports this through `scrcpy --tcpip`. The Desktop
manual connection action can connect to an existing ADB TCP listener by
address. It does not enable that listener, and an endpoint saved for TLS
pairing is not interchangeable with the classic TCP/IP endpoint. Classic ADB
TCP/IP does not encrypt the mirroring traffic. Device policy, OEM behavior
and network isolation can prevent or end the route.
[scrcpy connection guide](https://github.com/Genymobile/scrcpy/blob/v5.1/doc/connection.md#tcpip-wireless).
[Android mirroring documentation](https://developer.android.com/studio/run/device#device-mirroring).

Without ADB, a companion Android app could capture the screen using
MediaProjection and send video to a desktop receiver over an authenticated,
encrypted connection. The Android user approves every projection session.
MediaProjection grants capture only. Playback audio needs a separate
capture API and is subject to the source app's capture policy. Clipboard and
remote input would need separate, permitted mechanisms. This would be a
separate product path with its own permissions, pairing and recovery behavior.
[Android MediaProjection guide](https://developer.android.com/media/grow/media-projection).
[Android audio playback capture guide](https://developer.android.com/media/platform/av-capture).

## Phone tools and session choices

The Devices page can query the selected transport for launchable packages.
Names and icons stay in memory. Up to 256 starred package names are kept in
`favorite-apps.txt` under the current data root. App, mode and audio choices
overlay a copy of the committed launch options. Acquisition captures their
summary per session and clears pending choices. The app and preset stay fixed.
The Audio button can change local playback for the selected session after
negotiation. A quick mute or Presentation preset starts the player muted
without suppressing capture or recording. An explicit saved no-audio or
no-playback setting still requires enabling audio before launch. The button
reports the requested mix state confirmed by the player, not audible output.
These controls never write the profile, settings or reconnect policy.
The optional USB watch runs only while Desktop stays open and disarms
on incompatible edits, selection changes or a launch. It requires a newly
observed USB absence and return for the chosen profile.

Image operations are explicit. Read text runs Windows OCR or packaged
Tesseract on Linux locally. Send
image writes a separate PNG under Android Download and removes its local
temporary copy. Neither action runs as a result of a clipboard notification.
The Windows Desktop uses the Windows 10 2004 SDK surface for OCR. Core and
the IPC libraries keep their platform-independent target.
