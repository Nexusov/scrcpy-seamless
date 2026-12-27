# Native scrcpy-derived tree agent guide

Phase 6B links vendored MIT yyjson and the IPC codecs into the native client.
Only explicit `--seamless-machine` activation uses framed binary stdio;
ordinary CLI uses its usual selectors and one attempt. The private legacy
launcher Stop and reconnect adapters live in `app/tests/legacy/` only. Native
machine-mode ownership and event boundaries are documented in
../../docs/development/desktop-native-runtime.md; exact wire rules live in
../../spec/desktop-native/PROTOCOL.md.

Scope: `src/scrcpy/`.

Focused native keyboard actions use the generated catalog from
`spec/options/native-shortcuts.json`. Change that source and run SpecGen rather
than editing `shortcut_actions.generated.inc`. `shortcut-bindings` is a bounded
immutable invocation override; the input manager owns semantic dispatch and
the existing mode/readiness gates. Captured DOWN/UP state contains generation
values only. Detach and focus loss must consume old releases/repeats without
resolving a replacement endpoint. Do not add global input hooks or another
input/IPC architecture for remapping.

This tree currently contains the scrcpy-derived desktop client and Android
server baseline used by Seamless 1.x. Preserve upstream copyright and
Apache-2.0 attribution.

Read:

- `/AGENTS.md`
- `/docs/CHANGES.md`
- `/docs/BUILD.md`
- `/docs/PACKAGING.md`
- `/docs/development/debugging.md`
- upstream scrcpy developer/build documentation when relevant.

## Current fork-specific concerns

The current Seamless 1.x native fork adds:

- USB-to-Wi-Fi reconnection orchestration;
- persistent window/last-frame behavior;
- controller/input rebinding;
- reconnect-specific server/address handling;
- graceful launcher-stop integration.

These behaviors are characterization requirements during the 2.0 rewrite even
when their implementation is replaced.

## Native engineering invariants

P7.1 receiver clipboard/UHID work uses `app/src/dispatcher.h`, owned by `main`
after SDL initialization. Begin/bind/revoke and draining are main-thread-only
and reject callback reentry. Admission transfers an owned payload only on
`SC_DISPATCHER_ACCEPTED`; rejection keeps the producer owner. Capture generation
values, never session-target pointers in queued payloads. Revoke before release,
join producers, release completion callers, then remove exact-instance wakeups
and destroy. Quiesce all threads using a completion handle before releasing its
sole caller reference; cancellation does not release executing payload storage.
Machine Stop/Focus remains on its application-scoped SDL path.
Negotiated `audio-mute-v1` controls local playback only. Each player borrows
the invocation's atomic mute flag through stream close. Drain the regulator
before silencing PCM and keep recording, capture and reconnect independent.
P7.3 shipping orchestration uses the stable `app/src/session.h` owner. Detach
input and close notification admission, revoke, request stop/unblock, join all
borrowers/publishers, then destroy. In particular join receiver and AOA before
ACK destruction; decoder/delay sink-close cascades keep their single owner.
Application presentation/dispatcher/options outlive each owner. P7.4 reserves
one parked `session_retirement` worker before graph acquisition. Main prepares
retirement (input detach, notification/dispatcher revoke); worker requests
module stop, joins borrowers and releases external destinations. Main consumes
the release/acquire receipt before notification filtering and owner free.
Presentation helper joins use the same worker; SDL destruction stays on main.
Pump only application/window work while input is detached. Preserve an already
selected terminal failure when a later Quit cancels pending retry. Persistent
worker shutdown must observe actual SDL_THREAD_COMPLETE before reaping; neither
a timeout nor cancellation authorizes freeing live storage. The synchronous
owner APIs remain for direct module tests; normal mirroring uses worker stages.
Do not relocate live synchronization storage.
Read generation counters only after joining their publishers and after the
SDL stream has settled its audio callback. Export only through the negotiated
best-effort machine observation. Absent counters stay absent. Keep this data
separate from readiness, termination and memory-bound assertions.
Phase 8 machine launches carry the immutable, bounded connection plan described
in `../../spec/desktop-native/CONNECTION_PLAN.md`; never reconstruct it from
Status text or private reconnect environment values. The pure connection manager
owns finite attempts/backoff/deadline and emits effects once. The resolver owns
its interruptible worker and exact query children until real settlement; cancel
is not join. Keep initial selected network identity separate from retry discovery.
See `../../docs/architecture/CONNECTION_MANAGER.md` for generation/recording,
capability and effect bounds. Recorders publish output readiness before sinks
borrow the context; segment numbering follows joined actual-open receipts.

P7.5 application orchestration lives in `app/src/app.c`; `scrcpy.c` is only an
entry shim. The recovery adapter captures invocation inputs once and passes
explicit selectors/connect intent to server parameters. The server must not
read reconnect policy from environment. Keep one scoped event source and one
current owner; no second reconnect loop or cross-generation restart label.
`session_notifications.h` retains at most connected plus first terminal without
allocation. Its exact application/generation SDL wakes preserve ordinary FIFO
against Quit; only observed wakes or settled failed wakes may be consumed.
Evaluate outcomes outside the dispatcher drain lease and before another wait;
retain the bounded failed-wake poll and sticky Stop gate before replacement.
After publisher joins remove only exact-instance wake values, never broad-flush
user events. Screen disconnection helper latches are application-owned and are
joined before their icon/context release. Audio stream destruction, not pause
alone, supplies callback exclusion; preserve the pinned SDL source/runtime
provenance distinction and isolated dummy-backend tests.
P7.2 presentation uses `app/src/video_ingress.h` and a generation-owned sink
bridge. The single dispatcher binding is `sc_generation_targets` for both
presentation and receiver UHID resolution. Input borrowing lives only in
`sc_input_binding`; detach before destination stop. Visual input requires a
new current frame successfully presented. Move replaced video refs under the
ingress mutex, then unref outside it; buffer release callbacks may reenter.
Revocation does not settle failure-thread destructors: join controller/receiver
posters and video/delay producers before ingress destruction. Remove the SDL
watch before releasing its context; foreign-thread watches resolve no context.
See the lifetime plan's P7.2 contract for independent video reference bounds.
Buffered bridge frame/metadata delivery belongs to the single delay worker FIFO;
ASAP skips timing delay, never preceding metadata. Open precedes worker start;
join precedes downstream close and queue release. The upstream owner must still
serialize publication and close. Preserve real delay-to-ingress composition tests.
See `../../docs/architecture/PHASE_7_NATIVE_LIFETIME_PLAN.md#p71-authorized-implementation-contract`
for limits, waiters, wakeup failure and remaining legacy/ACK containment. Native
debug targets link production dispatcher and receiver adapters with controlled
external-effect doubles; they must not read/write a real clipboard or use ADB.

- Application lifetime and connection-session lifetime are distinct concepts in
  the 2.0 target.
- A session must not retain access to resources after its lifetime ends.
- Producers must stop and be joined before resources they may access are
  destroyed.
- Old-session callbacks must never mutate a replacement session.
- Input must never target a stale controller.
- Persistent presentation/window state must not own session controller state.
- Reconnect waiting must not block the main SDL event loop.
- Frame-buffer internals should be accessed through explicit APIs, not leaked
  across module boundaries.
- Avoid holding locks across blocking I/O or callbacks unless the ownership
  model explicitly requires it and is documented.

Local `goto cleanup` patterns are acceptable C. A cross-session restart label
is not the desired long-term lifecycle architecture.

Keep the shared IPC state machine independent of the platform adapters.
Linux uses /proc start ticks, a parent pidfd and close-on-exec protocol pipes.
Exercise test_machine_linux and the Unix spawn regression on Linux and the
existing native machine fixtures on Windows. Do not forward background
clipboard selections from a native Wayland session.

## Debugging native failures

Follow `/docs/development/debugging.md`.

For lifetime/concurrency bugs explicitly inspect:

- owner;
- producing thread/task;
- consuming thread/task;
- cancellation owner;
- stop/join/destroy order;
- session/generation identity;
- queued stale work;
- handle/socket/FFmpeg/SDL lifetime.

Do not "fix" races with arbitrary sleeps.

Use deterministic synchronization and sanitizers where the current Phase makes
them available.

## Upstream ports

The current Windows x64 client and Android server use the paired 5.1 launch
version. Keep the Desktop IPC and portable preference versions distinct.
D3D11VA downloads compatible frames into the existing CPU frame ingress;
the decoder owns its video context per stream session. Keep the demuxer's
stable video parameters alive through sink close and leave audio context
ownership with the demuxer. Preserve the
packet receive instant across decoding and frame transfer. Interrupt the
delay buffer's capacity wait before joining the upstream producer, and
release synchronization only after the join.

Do not wholesale-merge upstream architecture into Seamless merely for
convenience.

For later upstream ports record:

- upstream release and commit/PR;
- reason for the port;
- affected Seamless modules;
- attribution/license requirements;
- tests proving the port.

Critical correctness/security fixes may be ported earlier when the active Phase
allows it.

## Build system

Seamless 2.0 keeps Meson/Ninja for the native tree. Do not migrate to CMake as
part of the 2.0 architecture rewrite unless a concrete blocker prevents 2.0
from shipping and the owner approves the change.

`spec/options/options.yaml` owns native static CLI declarations through
`app/src/cli_options.generated.inc`. Do not edit the generated include. Change
the spec, run SpecGen `generate` and `verify` using the pinned .NET SDK as
documented in `docs/development/options.md`, then run native CLI tests. Keep
the parser and runtime semantic handlers in `app/src/cli.c` hand-written.

A post-2.0 Meson-vs-CMake review is planned separately.

## Validation

Use the build/test commands documented by the current Phase and `/docs/BUILD.md`.

Do not claim physical USB/Wi-Fi recovery, audio recovery, or device-specific
behavior is validated unless a real device test actually exercised it.

When this tree is split into future `src/native/` and `src/server/` locations,
move/split these instructions with the code and remove this obsolete file.

On Windows and Linux, keep mirror tools local to their exact screen. Discard pending
actions on generation change, gate phone input through the input manager
and join export work before releasing its owner. The optional desktop
app-catalog response must not change the ordinary list-apps format.

For machine sessions, capture `SC_AUDIO_PACKAGE` once per invocation.
Require playback and mandatory audio. Send the app as part of the server
source value (`audio_source=playback:<package>`) so an older server rejects
it. Resolve an exclusive local application UID on Android for each capture.
Never retry an unavailable UID filter as unfiltered playback.
