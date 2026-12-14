# Portable 2.0 candidate acceptance

Select the exact Windows x64 ZIP from the engineering handoff. Check its SHA-256
and extract it to a fresh directory with spaces. Record the source SHA, package
hash and native/server hashes beside the results. Use the extracted copy's
portable data directory and a synthetic or intentionally selected profile.

| Check | Action and expected result | Record |
| --- | --- | --- |
| Portable startup and drafts | Open `ScrcpySeamless.Desktop.exe` with no arguments. Navigate by keyboard through Devices, Profiles, Settings, Sessions and Diagnostics. Cancel an edit, then apply a harmless separate edit and reopen. | The expected portable root, keyboard focus, restored draft and persisted choice. If using a representative 1.x copy, exercise the explicit migration and confirm the original remains usable. |
| Settings | Open the complete settings list, edit an option, expand its details and scroll beyond it. Return using Tab and Shift+Tab. Check search, narrow widths and reopening. | Confirm responsive opening, visible focus, correct help and draft retention across recycled rows. |
| Device setup | Use the existing trusted USB or Wi-Fi route. Refresh and associate the selected device with the saved profile. If pairing needs validation, use a disposable profile and the Android pairing prompt. | Discovery state, association, and any refusal. Omit endpoints, pairing codes and serials. A warm ADB run and a truly absent ADB server are different tests; coordinate separately before stopping a shared server. |
| Buffered USB and recovery | Start one USB mirror with an allowed Wi-Fi fallback, a brief temporary video buffer and a moving test source. Confirm video, PC input and audible PC audio independently. Unplug USB once while leaving Wi-Fi enabled. | Old/new attempt, continuity of the exact session and native window, independent media/control results and observed delay. A retained image and audible output are separate observations. |
| Return to USB | With recording idle, reconnect the same USB device after stable Wi-Fi playback. Allow time for two positive USB observations and the minimum switch interval. Check video, input and sound independently. | Same session and window, new attempt, return delay, no repeated switching. Also start over Wi-Fi, attach USB and then unplug it. Expect Wi-Fi → USB → Wi-Fi. Wi-Fi only must stay on Wi-Fi while charging. USB only must reject a network start and never use Wi-Fi after cable removal. |
| Changed Wi-Fi port | Refresh after the trusted phone advertises a different connection port. Check that the selected route belongs to this phone. | Actual launch route and unchanged stored profile. An ambiguous service or conflicting device identity must never silently select another phone. |
| Commands and settlement | With the same owned session, test an ordinary Focus request with the mirror behind Desktop. Exercise one configured mirror shortcut and then Desktop Stop. Save Diagnostics to a new local JSONL file before closing Desktop. | Focus command result and actual foreground separately. Record the shortcut's effect, terminal reason, Stop intent, cleanup and exact-child exit without replacement. Check available retired-generation counters against the [diagnostic field guide](desktop-native-runtime.md#explicit-local-jsonl-diagnostics). Record audible output independently. |
| Second session and closure | If a second eligible device is available, run two profiles and check that Focus and Stop target only the selected session. In a short session, close Desktop normally while mirroring. | Both owner identities and settlement after close. Record unavailable hardware explicitly. |
| Recording and accessibility | When the configured use case includes recording or headless use, exercise one short permitted recovery with a destination in the isolated data root and inspect the resulting segments. Check keyboard traversal, screen reader announcements and DPI across available monitors. | Segment names, actual playback/termination, and observed accessibility results. Keep source/headless coverage separate from monitor and assistive technology observations. |

Check a toolbar MP4 in a player after stopping recording. On supported Android
versions verify app audio with a second audible app and check the session grid
with two devices. Record platform restrictions and any unavailable cases.
Use an isolated copy for upgrade checks and confirm settings, installed
languages and custom colors survive the update.

Restore temporary buffer, shortcut, appearance and fallback changes through the
UI after stopping. Close the isolated application normally. Preserve the package
and export only redacted observations. At a material failure, retain the selected
artifact, precise action and observed result before deciding whether to repeat.
Prior hardware reports remain tied to their own packages.
