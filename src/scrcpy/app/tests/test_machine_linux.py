"""Use real Linux pipes and production IPC without starting ADB or a window."""

import ctypes
import fcntl
import json
import os
from pathlib import Path
import select
import struct
import subprocess
import sys
import time
import unittest


FIXTURE, NATIVE = sys.argv[1:3]
SESSION = "11111111-2222-3333-4444-555555555555"
PLAN = {
    "version": 1, "reconnect": False, "selected": 0,
    "requiredCapabilities": 5, "desiredCapabilities": 7, "maximumAttempts": 3,
    "initialBackoffUs": "1000000", "maximumBackoffUs": "8000000",
    "candidates": [{"transport": "usb", "serial": "SYNTHETIC_USB"}],
}
HELLO = {
    "messageType": "hello", "product": "scrcpy-seamless",
    "protocolMajor": 1, "protocolMinor": 0, "requiredCapabilities": ["stop"],
    "supportedCapabilities": ["focus-window", "stop", "lifecycle-v1", "audio-mute-v1"],
}
ENV = dict(os.environ, ADB="/dev/null/absent-adb",
           SCRCPY_SERVER_PATH="/dev/null/absent-server")
ENV.pop("SCRCPY_SEAMLESS_START_MUTED", None)
ENV.pop("SCRCPY_IPC_TEST_GENERATION_METRICS", None)


def arguments(executable, wrong_start=False):
    stat = Path("/proc/self/stat").read_bytes()
    ticks = int(stat.rsplit(b")", 1)[1].split()[19])
    return [
        executable, "--seamless-machine", "--seamless-session-id=" + SESSION,
        f"--seamless-parent-pid={os.getpid()}",
        f"--seamless-parent-created={ticks + int(wrong_start)}",
        "--seamless-connection-plan=" + json.dumps(PLAN),
    ]


def frame(message):
    data = json.dumps(message, separators=(",", ":")).encode()
    return struct.pack("<I", len(data)) + data


def command(number, name):
    return frame({"messageType": "command", "sessionId": SESSION,
                  "requestId": str(number), "command": name})


def read_exact(stream, size):
    deadline = time.monotonic() + 5
    data = bytearray()
    while len(data) < size:
        timeout = deadline - time.monotonic()
        if timeout <= 0 or not select.select([stream], [], [], timeout)[0]:
            raise TimeoutError("native response did not arrive")
        part = os.read(stream.fileno(), size - len(data))
        if not part:
            raise EOFError("native response was truncated")
        data.extend(part)
    return data


class MachineTests(unittest.TestCase):
    def receive(self, process):
        size, = struct.unpack("<I", read_exact(process.stdout, 4))
        self.assertIn(size, range(1, 1048577))
        return json.loads(read_exact(process.stdout, size))

    def spawn(self, argv):
        process = self.enterContext(subprocess.Popen(
            argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, env=ENV))
        self.addCleanup(process.kill)
        return process

    def launch(self, argv):
        process = self.spawn(argv)
        start = frame(HELLO)
        process.stdin.write(start[:2])
        process.stdin.flush()
        process.stdin.write(start[2:])
        process.stdin.flush()
        self.assertEqual(self.receive(process)["status"], "accepted")
        ready = self.receive(process)
        self.assertEqual(ready["eventType"], "NativeReady")
        self.assertEqual(ready["sequence"], "1")
        self.assertEqual(ready["sessionId"], SESSION)
        return process

    def test_production_rejects_bad_parent_and_incompatible_hello(self):
        hello = frame(dict(HELLO, product="different-product"))
        for wrong_start in (True, False):
            result = subprocess.run(arguments(NATIVE, wrong_start), input=hello, env=ENV,
                                    capture_output=True, timeout=5)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"scrcpy", result.stderr)
            if wrong_start:
                self.assertEqual(result.stdout, b"")
                continue
            size, = struct.unpack("<I", result.stdout[:4])
            self.assertEqual(size, len(result.stdout) - 4)
            self.assertEqual(json.loads(result.stdout[4:])["status"], "productMismatch")

    def test_command_results_and_stop_precede_terminal_event(self):
        child = self.launch(arguments(FIXTURE))
        for number, (name, status) in enumerate([
            ("FocusWindow", "noWindow"), ("MuteAudio", "applied"),
            ("UnmuteAudio", "applied"), ("Stop", "accepted"),
        ], start=1):
            child.stdin.write(command(number, name))
            child.stdin.flush()
            self.assertEqual(self.receive(child), {
                "messageType": "commandResult", "sessionId": SESSION,
                "requestId": str(number), "command": name, "status": status,
            })
        stopped = self.receive(child)
        self.assertEqual(stopped["eventType"], "SessionStopped")
        self.assertEqual(stopped["reason"], "userStop")
        self.assertEqual(stopped["sequence"], "2")
        self.assertEqual(child.wait(timeout=5), 0)

    def test_partial_command_eof_abandons_channel(self):
        child = self.launch(arguments(FIXTURE))
        child.stdin.write(command(1, "Stop")[:-1])
        child.stdin.close()
        self.assertEqual(child.wait(timeout=5), 0)
        self.assertEqual(child.stdout.read(), b"")

    def test_broken_output_stops_session_without_sigpipe(self):
        child = self.launch(arguments(FIXTURE))
        child.stdout.close()
        child.stdin.write(command(1, "MuteAudio"))
        child.stdin.flush()
        self.assertEqual(child.wait(timeout=5), 0)

    def test_incomplete_handshake_is_bounded(self):
        child = self.spawn(arguments(FIXTURE))
        child.stdin.write(frame(HELLO)[:2])
        child.stdin.flush()
        self.assertEqual(child.wait(timeout=11), 5)

    def test_stalled_output_is_bounded_even_while_parent_lives(self):
        child = self.launch(arguments(FIXTURE))
        fcntl.fcntl(child.stdout, fcntl.F_SETPIPE_SZ, 4096)
        # Exceed one pipe page while staying within native queue limits.
        child.stdin.write(b"".join(command(i, "Unused") for i in range(1, 34)))
        child.stdin.flush()
        self.assertEqual(child.wait(timeout=8), 5)

    def test_lost_parent_stops_child_even_with_open_input(self):
        # Adopt the orphan so this test can verify and reap its actual exit.
        pr_set_child_subreaper = 36
        libc = ctypes.CDLL(None)
        self.assertEqual(libc.prctl(pr_set_child_subreaper, 1, 0, 0, 0), 0)
        self.addCleanup(libc.prctl, pr_set_child_subreaper, 0, 0, 0, 0)
        owner = self.launch([sys.executable, __file__, FIXTURE, NATIVE, "--owner"])
        child_pid = int(owner.stderr.readline())
        owner.kill()
        owner.wait(timeout=5)
        # Both endpoints remain open here. EOF cannot trigger the native stop.
        self.assertEqual(self.receive(owner)["reason"], "unknown")
        self.assertTrue(select.select([owner.stdout], [], [], 5)[0])
        self.assertEqual(owner.stdout.read(), b"")
        _, status = os.waitpid(child_pid, 0)
        self.assertEqual(os.waitstatus_to_exitcode(status), 0)


if __name__ == "__main__":
    if sys.argv[-1] == "--owner":
        with subprocess.Popen(arguments(FIXTURE), env=ENV) as child:
            print(child.pid, file=sys.stderr, flush=True)
            sys.exit(child.wait())
    unittest.main(argv=[sys.argv[0]])
