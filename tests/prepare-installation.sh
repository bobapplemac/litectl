#!/usr/bin/env bash
# Build disposable installation fixtures from a committed checkout. No GitHub access or operator key.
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
export LITECTL_SIGNING_KEY="$work/test.pem"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$LITECTL_SIGNING_KEY" 2>/dev/null
openssl pkey -in "$LITECTL_SIGNING_KEY" -pubout -out "$work/test.pub"
tools/pin-key.sh "$work/test.pub"

mkdir r9 r10 r11 r12 bad
for arch in x64 arm64; do
    asset="litectl-linux-$arch"
    for rev in r9 r10; do
        dotnet publish src/Litectl.csproj -c Release -r "linux-$arch" --self-contained true \
            -p:LitectlRevision="$rev" -o "build/$arch"
        cp "build/$arch/litectl" "$rev/$asset"
    done
    cp "r10/$asset" "bad/$asset"
    # Valid signatures with a wrong revision and a post-activation failure respectively.
    cp "r10/$asset" "r11/$asset"
    printf '%s\n' '#!/bin/sh' 'if [ "$0" = /opt/litectl/litectl ]; then exit 1; fi' 'echo r12' > "r12/$asset"
done
for rev in r9 r10 r11 r12; do tools/sign.sh "$rev" "$rev"; done
cp r10/SHA256SUMS bad/
echo invalid > bad/SHA256SUMS.sig
for arch in x64 arm64; do
    dir="$output/$arch"
    mkdir "$dir"
    cp install.sh "$dir/"
    cp tests/installation-smoke.sh "$dir/scenario"
    for rev in r9 r10 r11 r12 bad; do
        mkdir "$dir/$rev"
        cp "$rev/SHA256SUMS" "$rev/SHA256SUMS.sig" "$rev/litectl-linux-$arch" "$dir/$rev/"
    done
    touch "$dir/test-guest"
done
echo "Disposable guest fixtures in $output"
