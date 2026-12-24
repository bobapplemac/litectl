"""Keyboard and exit smoke test. Run with an unconfigured test build."""
import fcntl
import os
import pty
import select
import signal
import struct
import subprocess
import sys
import termios
import time
import tempfile
from pathlib import Path

binary = Path(sys.argv[1]).resolve()
settings = binary.parent / "settings.toml"
assert not settings.exists() or settings.stat().st_size == 0, "Supply an unconfigured test build"
env = dict(os.environ, TERM="xterm-256color", HTTPS_PROXY="http://127.0.0.1:1",
           https_proxy="http://127.0.0.1:1", NO_PROXY="", no_proxy="")
master, slave = pty.openpty()
original = termios.tcgetattr(slave)
capture = bytearray()


def resize(rows, columns):
    fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", rows, columns, 0, 0))


def expect(marker, send=b""):
    if send:
        os.write(master, send)
    start = len(capture)
    deadline = time.monotonic() + 12
    while marker not in capture[start:]:
        if time.monotonic() >= deadline:
            raise RuntimeError("Screen did not contain " + repr(marker))
        if select.select([master], [], [], 0.2)[0]:
            capture.extend(os.read(master, 65536))


resize(24, 80)
profile = tempfile.TemporaryDirectory()
(Path(profile.name) / "settings.toml").touch(mode=0o600)
process = subprocess.Popen([binary, "--config", str(Path(profile.name) / "settings.toml")], stdin=slave, stdout=slave, stderr=slave, env=env, cwd="/")
try:
    expect(b"Welcome to litectl")
    expect(b"gateway URL", b"1")
    expect(b"\x1b[7mh", b"\x1b[H")
    expect(b"x\x1b[7mh", b"x")
    expect(b"localhost:4000_", b"\x7f\x1b[F")
    expect(b"Dedicated management key", b"\r")
    expect(b"*********", b"\x1b[200~private-test\x1b[201~")
    expect(b"Work offline", b"\x1b")
    expect(b"[F3] Filter", b"3")
    expect("Lab ↑".encode(), b"\x1b[12~")
    expect(b"Model filters", b"\x1b[13~")
    expect(b"> [ ] Hide already added", b"\x1b[B" * 4)
    expect(b"[x] Hide already added", b" ")
    expect(b"[ ] Hide already added", b"\r")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"Go online", b"\x1b[14~")
    expect(b"[F3] Filter", b"\x1b")
    expect("Providers ↓".encode(), b"\x1b[50;5u")
    expect(b"Go online", b"\x1b[52;5u")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"Model filters", b"\x1b[51;5u")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"Model filters", b"\x1b[27;5;51~")
    expect(b"[F3] Filter", b"\x1b[27u")
    expect("Model ↑".encode(), b"\x00")
    expect(b"Go online", b"\x1c")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"Model filters", b"\x1bOR")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"View models", b"\x1b[Z")
    expect(b"Synchronization", b"\x1b[Z")
    expect(b"Accent color", b"4")
    expect(b"> 2  blue", b"\x1b[B")
    expect(b"Synchronization", b"\x1b")
    expect(b"Expose temperature   Off", b"2")
    expect(b"Enable permanent removal?", b"4")
    expect(b"Remove explicitly retired models   Off", b"\x1b")
    expect(b"Synchronization", b"\x1b")
    expect(b"Lab mappings", b"3")
    expect(b"Omit lab from model paths", b"2")
    expect(b"Lab mappings", b"\x1b")
    expect(b"Add mapping", b"3")
    expect(b"Original lab", b"1")
    expect(b"Preferred lab", b"zhipuai\r")
    expect(b"Save lab mapping?", b"z-ai\r")
    expect(b"Add mapping", b"\x1b")
    expect(b"Lab mappings   0", b"\x1b")
    expect(b"View models", b"\t")
    expect(b"[F3] Filter", b"\t")
    expect(b"Qwen 4_", b"Qwen 4")
    expect(b"Model filters", b"\x1b[[C")
    expect(b"Qwen 4_", b"\x1b")
    expect(b"Model filters", b"\x1b[R")
    expect(b"Qwen 4_", b"\x1b")
    expect(b"Qwen _", b"\x7f")
    expect(b"Quit litectl?", b"\x03")
    expect(b"[F3] Filter", b"\r")
    expect(b"View models", b"\x1b[Z")
    expect(b"Models > ", b"1")
    expect(b"Model path", b"\x1bOQ")
    expect(b"Status", b"\x1bOQ")
    expect(b"Display name", b"\x1bOQ")
    expect(b"Filter models", b"\x1bOR")
    expect(b"[F4] Select", b"1")
    expect(b"0 selected", b"\x1bOS")
    expect(b"[F4] Select", b"\x1b")
    expect(b"Qwen _", b"\t")
    resize(17, 58)
    process.send_signal(signal.SIGWINCH)
    expect(b"Qwen _")
    expect(b"Search  _", b"\x1b")
    expect(b"Quit litectl?", b"\x1b")
    expect(b"> Quit", b"\x1b[C")
    expect(b"[F3] Filter", b"\x1b")
    expect(b"qQ_", b"qQ")
    expect(b"Quit litectl?", b"\x03")
    expect(b"> Quit", b"\x1b[C")
    os.write(master, b"\r")
    assert process.wait(timeout=10) == 0
    while select.select([master], [], [], 0)[0]:
        capture.extend(os.read(master, 65536))
    assert termios.tcgetattr(slave) == original, "Terminal mode was not restored"
    assert b"\x1b[>1u" in capture and b"\x1b[<u" in capture
    assert all(b"[Ctrl+" + k + b"]" not in capture for k in (b"2", b"3", b"4", b"O", b"F", b"R"))
    assert b"private-test" not in capture
    assert b"Depth " not in capture and b"Esc x" not in capture
    assert b"Catalog > " in capture and b"All models" in capture
    print("Terminal navigation, masking, resize and mode restoration passed")
finally:
    if process.poll() is None:
        process.kill()
        process.wait()
    os.close(master)
    os.close(slave)
    profile.cleanup()
