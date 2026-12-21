#!/usr/bin/env bash
# Only used by the release operator. Check the signing key against the compiled-in pin.
set -euo pipefail
[[ $# == 2 && $1 =~ ^r[1-9][0-9]{0,17}$ ]] || { echo 'Usage: tools/sign.sh rN release-directory' >&2; exit 2; }
pin=$(sed -n '/^-----BEGIN PUBLIC KEY-----$/,/^-----END PUBLIC KEY-----$/p' "$(dirname "$0")/../install.sh")
key=$(realpath "${LITECTL_SIGNING_KEY:-$HOME/.config/litectl/release.pem}")
[[ -s $key && -n $pin && $pin == "$(openssl pkey -in "$key" -pubout)" ]] || { echo 'Signing key does not match install.sh' >&2; exit 1; }
cd "$2"
printf '# bobapplemac/litectl %s\n' "$1" > SHA256SUMS
sha256sum litectl-linux-x64 litectl-linux-arm64 >> SHA256SUMS
openssl dgst -sha256 -sign "$key" -out SHA256SUMS.sig SHA256SUMS
openssl dgst -sha256 -verify <(echo "$pin") -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS
