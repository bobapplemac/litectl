"""Test interactive confirmation and the installed symlink in a disposable guest."""
from pathlib import Path
import os
import pty
import select
import subprocess
import tempfile
import time

root = Path("/opt/litectl")
binary = str(root / "litectl")
settings = root / "settings.toml"
assert Path("/bundle/test-guest").exists() and settings.is_symlink()
assert "synthetic-local" in settings.read_text()
original = settings.read_bytes()
with tempfile.TemporaryDirectory() as folder:
    backup = Path(folder) / "profile.json"
    subprocess.run([binary, "backup", backup], check=True)
    assert backup.stat().st_mode & 0o777 == 0o600
    settings.write_bytes(b"")
    subprocess.run([binary, "restore", backup, "--dry-run"], check=True)
    assert not settings.read_bytes()
    master, slave = pty.openpty()
    proc = subprocess.Popen([binary, "restore", backup], stdin=slave, stdout=slave, stderr=slave)
    try:
        seen = b""
        deadline = time.monotonic() + 10
        while b"Type restore" not in seen:
            assert time.monotonic() < deadline, "Missing confirmation"
            if select.select([master], [], [], 0.1)[0]:
                seen += os.read(master, 4096)
        assert b"synthetic-local" not in seen
        os.write(master, b"restore\n")
        assert proc.wait(timeout=10) == 0
        assert settings.is_symlink() and "synthetic-local" in settings.read_text()
        assert settings.stat().st_mode & 0o777 == 0o600
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()
        os.close(master)
        os.close(slave)
        settings.write_bytes(original)
print("Private JSON backup, preview and installed restore passed")
