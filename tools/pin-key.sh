#!/usr/bin/env bash
# Supply a PEM public key. Never copy a private key into this checkout.
set -euo pipefail
cd "$(dirname "$0")/.."
[[ $# == 1 ]] || { echo 'Usage: tools/pin-key.sh /absolute/path/to/release.pub' >&2; exit 2; }
openssl rsa -pubin -in "$1" -noout >/dev/null
python3 - "$1" <<'PY'
import pathlib, subprocess, sys
path = pathlib.Path("install.sh")
script = path.read_text()
start = script.index("<<'LITECTL_PUBLIC_KEY'\n") + len("<<'LITECTL_PUBLIC_KEY'\n")
end = script.index("\nLITECTL_PUBLIC_KEY\n", start)
public = subprocess.check_output(["openssl", "pkey", "-pubin", "-in", sys.argv[1], "-pubout"])
path.write_text(script[:start] + public.decode("ascii").strip() + script[end:])
PY
bash -n install.sh
