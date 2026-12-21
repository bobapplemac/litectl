#!/usr/bin/env bash
# Explicit release operator entry point. Ordinary builds and CI never invoke this script.
set -euo pipefail
cd "$(dirname "$0")/.."
repo=bobapplemac/litectl
[[ -z $(git status --porcelain) ]] || { echo 'Commit or move local changes first.' >&2; exit 1; }
target=$(git rev-parse HEAD)
gh api "repos/$repo/commits/$target" --silent
pin=$(sed -n '/^-----BEGIN PUBLIC KEY-----$/,/^-----END PUBLIC KEY-----$/p' install.sh)
signing_key=${LITECTL_SIGNING_KEY:-$HOME/.config/litectl/release.pem}
[[ -n $pin && $pin == "$(openssl pkey -in "$signing_key" -pubout)" ]] || { echo 'Missing or mismatched signing key.' >&2; exit 1; }
args=()
case "${1:-}" in
    --prerelease) args+=(--prerelease) ;;
    "") ;;
    *) echo 'Usage: tools/publish.sh [--prerelease]' >&2; exit 2 ;;
esac
dotnet test Litectl.slnx -c Release
make docs-check

tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
gh api --paginate "repos/$repo/tags?per_page=100" --jq '.[].name' > "$tmp/tags"
gh api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name' >> "$tmp/tags"
rev=$(python3 - "$tmp/tags" <<'PY'
import re,sys
tags = (line.strip() for line in open(sys.argv[1]))
print("r" + str(1 + max((int(t[1:]) for t in tags if re.fullmatch(r"r[1-9][0-9]*",t)), default=0)))
PY
)
[[ $rev =~ ^r[1-9][0-9]{0,17}$ ]] || exit 1
# Create-only reservation. A concurrent publisher loses here and must recalculate.
# A later failure leaves the reserved tag intact. Never reuse a release number.
gh api -X POST "repos/$repo/git/refs" -f "ref=refs/tags/$rev" -f "sha=$target" --silent
echo "Reserved $rev at $target"
mkdir "$tmp/assets"
for arch in x64 arm64; do
    dotnet publish src/Litectl.csproj -r "linux-$arch" --self-contained true -c Release \
        -p:LitectlRevision="$rev" -o "$tmp/$arch"
    cp "$tmp/$arch/litectl" "$tmp/assets/litectl-linux-$arch"
done
./tools/sign.sh "$rev" "$tmp/assets"
gh release create "$rev" --repo "$repo" --verify-tag --draft --title "litectl $rev" --generate-notes \
    "${args[@]}" "$tmp/assets/"*
gh release download "$rev" --repo "$repo" -D "$tmp/verify"
for file in "$tmp/assets/"*; do cmp "$file" "$tmp/verify/${file##*/}"; done
gh release edit "$rev" --repo "$repo" --draft=false
