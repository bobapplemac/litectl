#!/usr/bin/env bash
# Build disposable installation fixtures from a committed checkout. No GitHub access or repository keys.
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."
[[ $# == 1 ]] || { echo 'Usage: tests/prepare-installation.sh /new/output-directory' >&2; exit 2; }
mkdir -- "$1"
output=$(realpath -- "$1")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
git archive HEAD | tar -x -C "$work"
cd "$work"

mkdir r9 r10 r11 r12 bad
for arch in x64 arm64; do
    asset="litectl-linux-$arch"
    for rev in r9 r10; do
        dotnet publish src/Litectl.csproj -c Release -r "linux-$arch" --self-contained true \
            -p:LitectlRevision="$rev" -o "build/$arch"
        cp "build/$arch/litectl" "$rev/$asset"
    done
    cp "r10/$asset" "bad/$asset"
    # A mismatched revision and a post-activation failure respectively.
    cp "r10/$asset" "r11/$asset"
    printf '%s\n' '#!/bin/sh' 'if [ "$0" = /opt/litectl/litectl ]; then exit 1; fi' 'echo r12' > "r12/$asset"
done
for rev in r9 r10 r11 r12; do
    (
        cd "$rev"
        printf '# bobapplemac/litectl %s\n' "$rev" > SHA256SUMS
        sha256sum litectl-linux-x64 litectl-linux-arm64 >> SHA256SUMS
    )
done
cp r10/SHA256SUMS bad/SHA256SUMS
python3 - "$work/bad/SHA256SUMS" <<'PY'
import pathlib, sys
path = pathlib.Path(sys.argv[1])
lines = path.read_text().splitlines()
for index in (1, 2):
    digit = lines[index][0]
    lines[index] = ("0" if digit != "0" else "1") + lines[index][1:]
path.write_text("\n".join(lines) + "\n")
PY
for arch in x64 arm64; do
    dir="$output/$arch"
    mkdir "$dir"
    cp tests/terminal_smoke.py tests/backup_smoke.py install.sh "$dir/"
    cp tests/installation-smoke.sh "$dir/scenario"
    for rev in r9 r10 r11 r12 bad; do
        mkdir "$dir/$rev"
        cp "$rev/SHA256SUMS" "$rev/litectl-linux-$arch" "$dir/$rev/"
    done
    touch "$dir/test-guest"
    # The guest's unprivileged account must be able to read the mounted fixtures.
    chmod -R a+rX "$dir"
done
echo "Disposable guest fixtures in $output"
