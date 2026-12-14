# Native connection policy and effect ownership

This document records the autonomous Phase 8 implementation contract. Source
validation and final device acceptance remain separate. The application owns one
native process, persistent presentation and last frame; it admits at most one
connection-generation graph, after the previous graph has actually retired.

## Immutable plan and authority

Desktop captures the committed profile, explicit observed route and option
snapshot once. The bounded [connection-plan carrier](../../spec/desktop-native/CONNECTION_PLAN.md)
transports its ordered candidates and retry policy explicitly. It is separate
from the framed Desktop/native v1 channel. The native parser rejects malformed,
oversized, duplicate and unknown fields before device work. Native never edits
a profile or reads a later Desktop draft. The first attempt retains the selected
network selector; a retry may resolve the same saved service to a changed endpoint.

`connection_manager` is application-thread policy with supplied monotonic time,
copied values and no session pointers, allocation or I/O. `transport_resolver`
owns one worker, interrupt context and bounded result. `app` executes effects;
`session` owns one generation; `session_retirement` settles its joins and external
release off the SDL thread. Desktop does not run a competing reconnect loop.

SessionId, ConnectionAttemptId, manager attempt token, dispatcher generation,
stream metadata, server scid and process/window identities remain distinct.
No manager token validates a stale owner pointer. Server parameters borrow
resolved strings only while the exact resolver result remains live through
server join. A shallow parameter copy does not acquire string ownership.

## Policy and settlement

The plan has at most two candidates. Explicit selection starts first; fallback
permission controls switching, while an explicitly selected network may retry
with switching disabled. Default maximum attempts is three per recovery episode,
including its first attempt; default backoff is one second, doubled and capped
at eight seconds. All additions saturate. Eight uninterrupted active seconds
reset the episode budget; a fleeting successful connection does not. The original
USB route can be reclaimed after a stable network fallback
as described below.

Actions are Resolve, Start, Retire, WaitUntil and Finish. Each effect action is
emitted once. Resolver failure can enter bounded waiting without acquiring a
graph. Once Start is admitted, replacement requires the matching retirement
receipt. Duplicate or old results cannot admit another graph. Callback outcomes
are evaluated outside dispatcher drain; no callback revokes its own execution
lease. A new attempt number is not proof that SDL was initialized: video, audio
and gamepad initialization have independent application-lifetime stage flags.

Stop is sticky and independently sampled even when an SDL wake fails. Intent,
the first terminal failure and cleanup settlement remain separate. A later Quit
must not turn an already selected fatal outcome into success. Cancellation does
not mean a resolver or owner has joined. Resolver completion requires its actual
thread to finish before reaping; graph retirement retains live contexts until
all borrowers settle. No deadline authorizes freeing live state.

Only typed transport loss and positively classified transient connection effects
may retry. Configuration, protocol, decoder/controller and recording failures
remain distinguishable and are not retried as a generic disconnect. Unknown
server push/launch/handshake failures remain conservative server-start failures;
an error string is not reachability evidence.

## Returning to the original USB route

Desktop sends the optional USB timing pair when reconnect and automatic
switching are enabled with two eligible routes. The explicit selection is
the first attempt. The manager identifies the USB candidate by transport
kind, independent of array position. During Wi-Fi playback one asynchronous
probe checks the saved USB selector, including on a Wi-Fi-first launch.
A strict single-route profile has no alternate candidate or probe.
The probe uses the same positive USB and device-state checks as resolution.
It never connects to a network address or consumes an attempt.

The default first probe is due six seconds after network activation. Subsequent
checks are due two seconds after the last result, with a two-second probe
timeout. Require consecutive fresh positive observations spanning at least two
seconds, eight seconds of stable network service and a replenished budget for
two attempts. An absent, late or cancelled probe breaks the streak. A pending
or active toolbar MP4 recording defers a voluntary switch. Stop, deadline and
an already published terminal outcome take precedence. Retirement cancels any
outstanding probe and joins its worker before reuse.

A switch keeps the user's current app on an existing display. After joining
the controller, the owner suppresses another startup app request only if the
sender wrote the entire command. This is a local write observation, not an
Android acknowledgement. Partial writes permit a retry. Each newly created
virtual display still needs its own startup request.

The coordinator schedules a replacement with the live attempt ID and no
transport loss. Desktop accepts a planned switch from observed video only
for that attempt. It waits for the replacement's own first frame to report
video, with audio and control still independently observed. The old generation
retires before a fresh USB resolution. Transport loss or a transient connection
failure can return to Wi-Fi within the normal budget. The window stays owned
by the application across an expected short pause in presentation.

## Resolver effects and bounds

Queries use discrete argv entries, no shell. Output is bounded to 64 KiB; overflow
terminates and reaps only the owned query child before returning rejection.
Already cancelled work creates no child. The application observes an eight-second
resolution deadline and interrupts that exact operation while continuing its SDL
pump. It still waits for actual settlement before releasing the context. Server startup
has a separate named 30-second attempt bound; expiry requests typed transient
retirement rather than blocking the SDL loop or freeing a live server.

USB selection requires positive ADB evidence, not serial spelling. An exact
`get-devpath` result can identify the selected USB transport with several attached
phones. Legacy backends lacking a path may use the USB-scoped single-device query
and exact serial comparison; ambiguity remains a safe rejection. Device state is
checked separately. The source audit of the reviewed ADB implementation and the
synthetic multi-device/cancellation tests are not a physical USB validation.

Network resolution matches only connection services, with exact instance/type
comparison after trailing-dot normalization. Pairing services never supply a
connection endpoint. Ambiguous matches reject; the immutable saved endpoint may
be used when service discovery is unavailable. Resolved endpoints pass the same
bounded native syntax validator before command admission. Neither discovery nor
connect restarts or kills a pre-existing shared ADB server.

## Deadline, recording and channel evidence

The invocation deadline is computed once from monotonic application start and
includes resolution, startup, backoff and retirement. Numeric zero disables it.
Generation option copies suppress the old per-generation timer without changing
the committed raw spelling. Expiry prevents replacement, but teardown still waits
for real settlement. Meaningful headless paths do not wait for a video frame.

With recording recovery, the application prepares deterministic part01/part02
paths while preserving the original immutable filename and extension. The
generation borrows its prepared path until retirement. Atomic exclusive creation
refuses existing files; no existence-check race or automatic deletion is used.
The recorder owns its custom seekable AVIO buffer and file, reports flush/close
errors and finalizes before the next segment. Numbering advances only from the
exact joined recorder's actual-open receipt, even when a later allocation/header
fails; failure before open leaves the number unchanged. Ordinary non-segmented
CLI recording retains its prior output path behavior.

The recorder publishes its output context under its existing mutex/condition;
sink open waits for publication or Stop/failure. A worker having started is not
proof that its context is available. Packet references, queue backing, file and
AVIO lifetime all remain part of graph retirement.

Optional capability loss may be reported through the existing bounded lifecycle
path while required failure retires the generation. Local graph-acquisition failures
(such as allocation or thread creation) still fail closed; optional device-channel
unavailability does not turn local resource failure into success. Requested
recorded video is required because the destination depends on its header. Video presentation, audio
pipeline facts and control facts remain distinct; no packet, thread, PID or HWND
proves audible output or usable phone-side input. Missing wire/platform evidence
remains unknown. Final physical-media checks are deferred to the joint candidate
acceptance, together with inherited platform and backend coverage limits.

The first successfully presented frame emits StreamStarted even when earlier
resolution or generation attempts failed before presentation. StreamResumed
requires a previously presented frame in this invocation. Attempt count alone
cannot prove that a video stream existed. Per-attempt duplicate presentations
remain coalesced. This changes no wire message shape or acknowledgement claim.

The joined recorder result is retained before releasing its owner, independently
of revoked notifications. A failed trailer/flush/close prevents replacement and
makes the invocation unsuccessful even when a prior Stop intent remains. A
cancelled pre-media recorder is a separate outcome; it does not prove a valid
recording or hide a concurrent real output error. Actual opened files, including
failed or cancelled segments, are retained and consume their prepared number.

## Validation boundaries

Pure fake-clock manager tests cover retry budgets, saturation, hysteresis,
stale/duplicate results, Stop and one invocation deadline. Production-linked
coordinator tests use the real owner, manager, resolver and retirement paths,
with controlled external transport/module effects. Resolver tests retain the
trailing-dot, multiple-USB and cancellation findings independently. Recording
tests exercise actual FFmpeg references, exclusive files and WAV muxer trailers;
the reviewed FFmpeg runtime lacks a WAV demuxer, so final RIFF/data bytes are
checked directly. These lanes do not establish historical hardware causality or
transfer a frozen package's hardware pass to changed bytes.

Fresh frozen-input Windows debug validation executed 46/46 Meson checks; a
separate USB-enabled configuration executed 48/48, including ACK/OTG ownership.
Internal cases are not extra checks: manager nine fake-clock groups, demuxer
18 worker cases, controller/receiver nine worker cases, owner18 capability cases,
and coordinator17 cases including one application with 100 replacements/101
owners. Recording fixtures retain publication, optional-suffix readiness,
exclusive-file and reference/error outcomes. The first full run's app timeout
was a fixture assumption: optional audio EOS was incorrectly expected to end a
required-control session. Explicit Audio|Control restored that case's intended
mandatory-audio check. The original timeout and observed mask red remain evidence;
no timeout, retry or product optional-channel rule was weakened.

Those module/configuration runs are distinct from the source-identified
production native, bidirectional codec, real-process/parent-death, normal managed
and hosted lanes. Each later lane must record its actual source and executed
results; neither compilation nor an older successful snapshot substitutes for it.

## Bounded media retention

Delay and recording queues have separate fixed admission budgets. They do not
borrow the dispatcher's one-MiB payload allowance:

| Owner | Retained item ceiling | Retained byte charge ceiling |
| --- | --- | --- |
| Delay buffer | 256 frames/session-metadata entries | 512 MiB |
| Recorder, video and audio combined | 4096 packets | 64 MiB |

Admission reserves the item and its byte charge before acquiring a new FFmpeg
reference. The charge remains until this queue/worker releases that reference,
including a
pending allocation/reference candidate, popped downstream callback, popped
recording header and video lookahead packet. A popped entry is not free quota.
FIFO/session ordering, first-frame ASAP predecessor ordering and ordinary delay
timing remain unchanged. Metadata is admitted in the same bounded FIFO; it is
not silently replaced or dropped to satisfy the limit.

Frame accounting includes complete public AVBufferRef sizes, extended buffers,
side data, opaque/hardware-context references, frame/envelope structures and
copied metadata strings. Decoder output must be reference-counted; the delay
buffer rejects an unaccountable non-reference-counted input instead of guessing
the allocation that av_frame_ref would make. Packet accounting includes its
complete backing reference (or the required non-reference-counted copy), side
data, opaque reference and packet/envelope structures. Aliases may be charged
more than once deliberately. Arithmetic checks available budget before addition.
Supported software producers expose their owned buffer's full retained size in
AVBufferRef.size. An artificially narrowed reference does not reveal a larger
opaque allocation, nor does a hardware-context wrapper reveal its GPU pool.
Queue backing is also bounded by the item ceiling. Recorder-owned references
carry the same quota through public FFmpeg packet copies and moves. One lease
chains both the opaque reference and the payload buffer. The last guard releases
the original references before returning quota. The recorder mutex remains alive
through muxer destruction and producer settlement. This accounts for retained
packet references across interleaving. Allocator overhead, copied muxer blocks,
codec state, GPU pools and total process memory have distinct limits.

Overflow closes that owner's admission and returns failure through the existing
sink/demux/owner path. Extreme buffering duration, frame backing or packet rates
may therefore fail explicitly instead of growing indefinitely. The recorder
retains admission failure and cannot report a successful final recording after
overflow. Unadmitted calls rejected only because Stop already closed admission
remain retirement rejections. Payload destruction and external sink callbacks
run outside the queue/accounting mutex; reference reservations are released only
after their corresponding owned reference is actually released.

The recorder's final result requires both worker and all publishers to settle.
A candidate admitted before Stop can fail reference acquisition after the worker
has closed its output. Its retained failure then overrides the final receipt,
without rewriting the earlier callback observation. A successful late reference
rejected only by Stop does not become a recording failure. Session ownership
already joins publishers before retaining this joined recorder result.

The interleaving fixture observes real FFmpeg public writes and buffer releases.
Before the lease it observed 80 MiB of live packet backing against about 2 MiB
of recorder charge. The same workload now rejects admission within the quota
and releases all owned references. A smaller workload drains normally.

Demux ingress rejects an announced payload above 16 MiB before av_new_packet or
payload read. Zero and invalid lengths remain protocol errors. The exact limit
is accepted; a short allowed payload remains transport EOS. This limits the
announced packet allocation, not FFmpeg decoder state or every derived packet;
the existing config/media merger can retain a bounded config and combine it
with a later bounded payload.

Production-linked limit regressions first demonstrated acceptance of the 257th
delay item while a real downstream callback was blocked, acceptance of the
4097th recording packet while the real output header was blocked, and an
oversized demux payload reaching the allocation/read path. Corrected tests use
real FFmpeg references, gated actual workers, complete aliased backing and side
data, popped headers and video lookahead. A separate controlled late-candidate
regression retained the distinction between earlier worker success and final
recording failure. These are deterministic local observations, not a hardware
failure claim or a complete process-memory certification.
