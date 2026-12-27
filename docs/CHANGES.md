# Changes from scrcpy 4.0

## Linux mirror tools and updates — 2.2

Linux gains the floating toolbar, PNG, GIF and MP4 export, live session
previews and offline image text recognition. The Linux installer stages a
verified archive and replaces the application after explicit confirmation.
Windows and Linux share the same capture and recording logic.

## Linux x64 and Windows x64 2.1

The control center and machine host now run on Linux. Shared command,
reconnection and lifecycle logic uses platform-specific process adapters.
See [Linux packaging](development/linux-packaging.md) for compatibility limits.

## Portable 2.0.0 candidate

- **Profiles → Connection mode** offers Automatic, USB only and Wi-Fi only.
  Automatic prefers a stable saved USB device even after a Wi-Fi start.
  Enable reconnect and save both routes for switching. A toolbar recording
  delays a voluntary switch. Older profiles with switching disabled still
  honor the selected route until edited. Back up data before downgrading,
  as older builds cannot read the new strict modes.
- Reconnecting on an existing display no longer repeats a fully written
  app launch command. A new virtual display still launches its requested app.
- **Find devices** can refresh a saved Wi-Fi route for one launch. The
  connection check and the launch share the same identity and freshness
  checks. Manual mismatches still block. No profile is silently rewritten.
- Settings creates option cards as they approach the viewport. The editing
  state belongs to the underlying row while the view recycles cards.
- The 14 optional language packs use a pinned Git commit with the same
  content hashes as RC6. Previously installed compatible packs work offline.

The automated checks and [device acceptance procedure](development/portable-rc-acceptance.md)
cover different parts of this build. A local package does not establish a
public release or a physical-device result.

## Portable 2.0 RC6

- In **Sessions**, open the grid to see the running mirrors. Windows DWM
  draws the client areas of existing windows. Click a tile to request focus
  for its session. Esc returns to details. A minimized or unavailable window
  retains its tile without a live image.
- In **Devices**, load the phone's apps, select one and enable audio from
  that app only. This one-launch filter requires Android 13+, playback capture
  and a matching full package. Shared app identities and unsupported filters
  fail closed. Apps may opt out or produce silence. Reset the selection to
  restore normal audio. The muted Presentation preset conflicts with the filter.
- **Record MP4** on the mirror toolbar writes to the Windows Videos folder
  without re-encoding. Recording waits for a new keyframe. Press again to
  cancel while waiting or finish while recording. A stream change or disconnect
  ends that clip. Use a video codec other than VP8. Audio is included only
  when AAC or Opus is ready at the start. Check the mute indicator.
- Toolbar messages follow the selected Desktop language on each new mirror.
  All 14 optional language packs include the controls and recording states.
- Compatible NV12 frames stay on the GPU between D3D11VA decode and SDL3
  Direct3D 11 presentation. One GPU texture copy remains. The CPU path
  handles incompatible frames, renderers and surface pressure. This adapts
  the shared-device approach in Genymobile/scrcpy v5.1 (Apache-2.0,
  3d624f8bab1295f3e8afc104296024128f62189a, hwdec.c and interop_d3d11va.c).

## Portable 2.0 RC5

- Devices groups a USB connection with its verified Wi-Fi route. The
  connection check compares addresses without writing to the profile.
  A saved USB phone can be armed for one launch on its next reconnection.
- Pair via the Wireless debugging QR scanner or enter the six-digit code.
  The QR invitation is local to the open pairing step and expires after
  two minutes. Both methods require Android wireless debugging.
- Use Ctrl+K inside the control center to find pages, options, devices and
  loaded apps. A user-assigned command on that key takes precedence.
- Load phone apps on demand, mark favorites and choose a virtual display.
  Gaming, Presentation and Max quality apply to one launch. Work uses
  saved settings. The existing preflight still checks incompatible options.
- Copy a picture, or select a region with Win+Shift+S, then request local
  Windows OCR or explicitly save the PNG in the phone's Downloads folder.
  OCR uses installed recognition languages. There is no background image sync.
- The Windows mirror has a per-window tool strip. Use the × in its header
  to hide the tools while mirroring continues. ALT+F8 toggles the strip
  with the default shortcuts. It supports navigation, volume, screen power, a local freeze,
  compact mode, pinning, FPS, PNG to Pictures, clipboard image copy and
  silent GIF clips to Videos (up to 15 seconds at 5 fps). Customize and
  Dock affect that window. The RC5 strip used English labels.
- On x64, the D3D11VA download path splits NV12 chroma with SSE2 and
  copies contiguous luma in one pass. RC5 rendering used system memory.

## Windows x64 development source

The client/server pair now targets [scrcpy 5.1](upstream/PORTS.md#scrcpy-51-for-windows-x64).
It adds named virtual displays, Android 17 launch handling, physical-pixel
sizing and stream-specific decoder selection. This does not update the
published portable 1.x release or previously built 2.0 packages.

## Autonomous bounded connection recovery

One application-owned connection manager now executes finite candidate/retry
policy through an interruptible resolver and sequential generation retirement.
The committed Desktop plan is transported explicitly; a separate bootstrap
version rejects older native runtimes without changing framed IPC v1. The
selected initial network route is retained; later mDNS resolution can refresh
its endpoint. USB requires positive ADB evidence, not serial spelling.

Headless recovery, one invocation-wide deadline (zero disables it), optional
channel degradation and exclusive part01/part02 recording replace the earlier
compatibility restrictions. Recorder publication, packet-reference cleanup and
joined finalization outcomes are checked independently of user Stop intent and
notification revocation. Local, protocol and real recording failures are not
retried as transport loss. See the [connection contract](architecture/CONNECTION_MANAGER.md)
for bounds, source-derived corrections and validation limits. No changed source
or future package inherits a historical hardware pass.

## Autonomous P7.5 coordinator and consolidated owner checks

One application coordinator now owns connecting, streaming, retiring, waiting
and stopped states. The entry shim delegates to it; the server receives explicit
resolved target inputs from an invocation-captured recovery adapter. This step
preserves characterized retry behavior while Phase 8 replaces policy. Production-
linked checks cover list-route wiring, scoped notification consumption and
101 real generation owners under one dispatcher; the latter is not 100 network
reconnects or hardware evidence.

## Autonomous P7.4 retirement migration

Normal mirroring reserves one bounded persistent retirement worker before any
generation is acquired. The main thread detaches/revokes, then keeps pumping
application and window events while the worker signals stop, joins borrowers
and releases external resources. Notification filtering, owner free and SDL
presentation destruction remain on main after settlement; presentation helper
joins also run in the worker. Actual SDL thread completion precedes final reap.
No timeout frees live state and no replacement overlaps retirement. A late Quit
cannot rewrite an earlier terminal failure. This is not final Phase 7 or 2.0
acceptance; later coordinator/reconnect/product/hardening work remains open.

## Phase 7 P7.3 connection-generation graph

The native application retains presentation/input routing and one current
`sc_session` pointer. Stable generation storage owns the actual server, control,
media, recorder/deadline and conditional USB/V4L2 graph. Shipping orchestration
uses create/start/request-stop/join/destroy with successful-acquisition flags;
sink-open rollback and downstream close remain module-owned. Retirement remains
sequential with synchronous joins, not the later asynchronous coordinator.

Remaining server/media/control/deadline/AOA/OTG outcomes now carry generation
values through a fixed two-slot handoff and exact SDL FIFO wakes. Late values
are rejected before target resolution; critical results survive wake failure
without a growable queue. Screen disconnection helpers belong to the persistent
screen and retain their icon/timeout without queued owner pointers or broad
event flushing. Application Stop/Focus/quit and the existing transport policy
remain separate. ACK release now follows both direct receiver and AOA joins.
Deadline callback publication, file-pusher queue release and the locally owned
SDL joystick-list release have deterministic regressions. Existing SDL stream
destruction already settles audio callbacks; production audio close is retained.
See the [P7.3 contract](architecture/PHASE_7_NATIVE_LIFETIME_PLAN.md#p73-implementation-contract-recorded-before-production-changes)
for the source/runtime proof, test boundaries and remaining platform limits.
No frozen DEV package is rebuilt or gains these source changes.

## Phase 7 P7.2 presentation and input ownership

The persistent screen now owns presentation and an application video ingress;
a captured-generation sink bridge owns producer metadata/open state. Mailbox
publication/take APIs keep frame metadata and references consistent and release
replaced buffers outside the ingress lock. A typed dispatcher bundle preserves
UHID and presentation resolution after generation validation. One explicit input
binding detaches controller/processors/file-pusher before destination stop and
gates visual input on successful new-frame presentation. The native
[lifetime contract and test boundaries](architecture/PHASE_7_NATIVE_LIFETIME_PLAN.md#p72-implemented-source-checkpoint-and-review-boundary)
retain legacy status-event containment and open ACK/audio/retirement work.
No frozen package or previous hardware result acquires these source changes.
The bounded follow-up sends buffered metadata and the first ASAP frame through
one worker FIFO. ASAP skips timing wait without overtaking predecessors; later
frame deadlines remain. Initialized frame admission and post-join queue release
are covered by the real delay-to-ingress composition test. See the
[ordering correction](architecture/PHASE_7_NATIVE_LIFETIME_PLAN.md#p72-delayed-first-frame-ordering-correction)
for red/green evidence and remaining limits.

## Selective upstream correctness ports during Phase 2

The client retains its scrcpy 4.0 protocol and imported 1.x server/runtime.
The [early upstream audit](upstream/PORTS.md) tracks individual v4.1 fixes.
The initial-window size now crosses from the decoder thread to the SDL main
thread through an owned event payload, adapted from upstream #6911. The native
demuxer rejects zero-size session metadata, and pending payloads are released
after event producers stop during normal teardown or Seamless reconnect.
The audio callback buffer now rejects a sample-count multiplication overflow
before allocation, following the separate upstream v4.1 correction.
These changes do not implement the planned 2.0 lifecycle architecture.

Reconnection is enabled by the `SCRCPY_RECONNECT_SERIAL` environment variable,
which contains the ADB Wi-Fi device name of a previously paired phone.

## Implementation

Paths below are relative to `src/scrcpy/`.

- `app/src/scrcpy.c`: adds the reconnection loop and session cleanup while retaining
  the window; handles window closure while waiting for a connection.
- `app/src/screen.c` and `app/src/screen.h`: preserve the window, texture, and last
  frame; rebind device controls; block input until the first new frame; update the
  aspect ratio and restore mouse capture.
- `app/src/events.c` and `app/src/events.h`: resume processing main-thread tasks
  after the previous event producers have stopped.
- `app/src/server.c`: resolve the persistent mDNS name through ADB again before
  connecting over Wi-Fi.

## Validation

The following native baseline checks were completed before the launcher refactor:

- Windows x64 client build.
- Recovery after forcibly terminating the server for a test session.
- Preservation of the process ID and SDL window handle (HWND) across reconnection.
- Repeated reconnection.
- Window closure while the device address is unavailable.
- Launch without a console window.

Recovery after physically disconnecting USB was also manually confirmed on a POCO
phone running Android 16. Detailed local logs and device identifiers are excluded
from Git.

## First-run setup wizard

- `Settings.vbs` opens `launcher/setup.ps1`, which composes the settings session,
  runtime adapter, and Windows Forms view. Older `setup.vbs` entry points remain compatible.
- `launcher/launcher-core.ps1` handles service discovery, device identity, and pairing.
  Shared `adb-process.ps1` and `configuration-store.ps1` own process execution and
  persistence. Pairing codes are not saved.
- `launcher/launch.ps1` composes the connection controller and waiting window;
  `connection-core.ps1` preserves USB priority and selected connection mode.
- `scripts/package.ps1`: includes the wizard and shared helpers in portable ZIPs.

See [ARCHITECTURE.md](ARCHITECTURE.md) for current module boundaries, cancellation,
Retry generations, saved-state conflicts, and reset behavior.

Automated checks cover authorized/unauthorized devices, emulator/network device
exclusion, incorrect pairing, wrong-device discovery and identity, manual fallback,
legacy launch, USB priority, Wi-Fi launch, USB-only mode, cancellation, and ADB
process timeouts. Run them on Windows PowerShell 5.1:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test.ps1
```

These tests use disposable fake ADB/client executables. They do not replace a
physical USB-disconnection test on an Android phone. The native reconnection
client and its runtime DLLs are unchanged by the wizard update.

## Wi-Fi-only onboarding

The setup wizard can now pair without a USB device. It reads the phone serial
through the paired Wi-Fi connection and retains USB priority for future launches.
Automatic pairing requires an unambiguous advertisement; manual pairing and
connection endpoints must share the phone IP and use different ports. Regression
tests cover Wi-Fi-only discovery, manual setup, configuration persistence,
ambiguous advertisements, and accidental reuse of the pairing port.

## Connection modes and simpler startup

- Setup offers USB, Wi-Fi, and USB + Wi-Fi (recommended) as separate modes.
- USB mode hides pairing controls; Wi-Fi mode does not require a USB phone.
  Combined mode verifies both connections and keeps automatic fallback.
- Manual address fields are collapsed until requested.
- `ConnectionMode` is saved in `phone.json` and respected on every launch.
  Legacy settings infer automatic fallback when Wi-Fi was configured, or USB
  otherwise. Existing settings do not need to be edited or recreated.
- `Start.vbs` is the user-facing entry point. `launch.vbs` remains compatible
  with existing shortcuts; neither file installs the application.
