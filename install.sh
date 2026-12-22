#!/usr/bin/env bash
# litectl bootstrap. Review the code and signing pin before running it.
set -euo pipefail
umask 077
export LC_ALL=C
PATH=/usr/sbin:/usr/bin:/sbin:/bin
export PATH

public_key() {
    cat <<'LITECTL_PUBLIC_KEY'
-----BEGIN PUBLIC KEY-----
MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAqqdkLcIuRTnHn/FyZliH
9apkJxPeKuW2NQvC/6LlwcNW2BSrzBQFZ5u+CDemSpdI/L/42X5A7XN2tnsBONhh
FORyql9UyXXtWGuP7wZCqIKVBfQ+yvcvnJUsRgHk6t7p7AbcDII+g2eXmDXhgg4Y
X4fstToft8w72pCgN5FiE2prqdy0kEK2/NCQ6Dl6BLn2EUgIOMb0hspe14bBvG1P
SnZevcOVIc3EdFVoNVZUpQXtxQ5zsUpHHz5b+QyT+CtuDgaZ22Bq+nhr+cZnPaWx
3/MZCpZ6gXW4mKBVvHVVHakFHFsYUDhnnKD2b10Mho1Iyt7Dn366rdPx/KlyMz9d
89ZgqGw9Y9kZ6Xc1+1k8lkTEMAaRmU4g7bBOvO8yyuTdmmhUGwSdDLm5PAOEE87r
ROSPccEzC5v/0sjFdd9a6wTq/QFHUfPeJKw6Hhbp6ivJrb2RI8gLtIN0j/V7j65R
U8Hp+QeBs0ygILgevuYB5+LiTPVMOu8WmlkPRuZjAm4HAgMBAAE=
-----END PUBLIC KEY-----
LITECTL_PUBLIC_KEY
}

die() { printf 'litectl: %s\n' "$*" >&2; exit 1; }

verify_bundle() {
    local folder=$1 asset=$2 revision=$3
    [[ $asset == litectl-linux-x64 || $asset == litectl-linux-arm64 ]] || die "Unsupported architecture"
    [[ $revision =~ ^r[1-9][0-9]{0,17}$ ]] || die "Invalid revision"
    public_key | grep -q '^-----BEGIN PUBLIC KEY-----$' || die "Release key not provisioned. Use the development build instructions."
    openssl dgst -sha256 -verify <(public_key) -signature "$folder/SHA256SUMS.sig" "$folder/SHA256SUMS" >/dev/null ||
        die "Invalid release signature"
    local -a sums
    mapfile -t sums < "$folder/SHA256SUMS"
    [[ ${#sums[@]} == 3 && ${sums[0]} == "# bobapplemac/litectl $revision" &&
        ${sums[1]} =~ ^[a-f0-9]{64}\ \ litectl-linux-x64$ &&
        ${sums[2]} =~ ^[a-f0-9]{64}\ \ litectl-linux-arm64$ ]] || die "Invalid manifest or revision"
    local expected=${sums[1]:0:64} actual
    if [[ $asset == litectl-linux-arm64 ]]; then expected=${sums[2]:0:64}; fi
    actual=$(sha256sum < "$folder/$asset")
    [[ ${actual:0:64} == "$expected" ]] || die "Invalid binary checksum"
}

# This section runs as root only after verification by the caller. Recheck a root-owned staging copy.
place_bundle() {
    set -euo pipefail
    umask 077
    local from=$1 asset=$2 rev=$3 account=$4 downgrade=$5
    local root=/opt/litectl link=/usr/local/bin/litectl uid gid old='' owner='' fresh=0
    uid=$(id -u -- "$account") || die "Unknown runtime user"
    gid=$(id -g -- "$account")
    [[ $uid != 0 ]] || die "Use a non-root runtime account"
    [[ ! -L $root && ! -L /opt && ! -L /usr/local/bin ]] || die "Refusing a redirected installation directory"
    [[ ! -e $link && ! -L $link || -L $link && $(readlink "$link") == "$root/litectl" ]] ||
        die "Unrelated /usr/local/bin/litectl"
    if [[ ! -e $root ]]; then
        if [[ ! -d /opt ]]; then install -d -m 0755 -o root -g root /opt; fi
        mkdir -m 0755 "$root" || die "Another installation is starting"
        fresh=1
    fi
    [[ -d $root && $(stat -c '%u:%a' "$root") == 0:755 ]] || die "Expected a protected installation directory"
    if [[ $fresh == 0 ]]; then
        [[ -f $root/.litectl && ! -L $root/.litectl && -f $root/.install.lock && ! -L $root/.install.lock ]] ||
            die "Unrecognized /opt/litectl. Preserve it and review manually."
    else
        install -m 0644 /dev/null "$root/.install.lock"
    fi
    exec 9< "$root/.install.lock"
    flock -x -w 5 9 || die "Another litectl operation is running"
    if [[ $fresh == 0 ]]; then
        read -r owner old < "$root/.litectl"
        [[ $owner == "$uid" && $old =~ ^r[1-9][0-9]{0,17}$ ]] || die "Unexpected runtime user or installation revision"
        [[ -f $root/litectl && ! -L $root/litectl && ! -L $root/litectl.previous ]] || die "Invalid binary path"
        [[ -L $root/settings.toml && $(readlink "$root/settings.toml") == data/settings.toml ]] || die "Unexpected settings link"
        for name in data providers cache logs; do
            [[ -d $root/$name && ! -L $root/$name && $(stat -c '%u' "$root/$name") == "$uid" ]] || die "Unexpected $name directory"
        done
        if (( ${rev#r} < ${old#r} )) && [[ $downgrade != "$old" ]]; then die "Use litectl update --revision for an explicit downgrade"; fi
    fi

    local stage
    stage=$(mktemp -d "$root/.stage.XXXXXXXX")
    local swapped=0 linked=0
    rollback_install() {
        if (( swapped )); then
            if [[ $fresh == 0 ]]; then
                mv -Tf "$root/litectl.previous" "$root/litectl"
                printf '%s %s\n' "$uid" "$old" > "$root/.litectl"
            else
                unlink "$root/litectl"
            fi
        fi
        if (( linked )) && [[ -L $link && $(readlink "$link") == "$root/litectl" ]]; then unlink "$link"; fi
        rm -rf -- "$stage"
        if (( fresh )) && [[ ! -e $root/data && ! -e $root/.litectl ]]; then
            unlink "$root/.install.lock"
            rmdir "$root" || true
        fi
    }
    trap rollback_install EXIT
    for name in SHA256SUMS SHA256SUMS.sig "$asset"; do
        [[ -f $from/$name && ! -L $from/$name ]] || die "Missing release asset"
        install -m 0600 "$from/$name" "$stage/$name"
    done
    verify_bundle "$stage" "$asset" "$rev"
    chmod 0755 "$stage/$asset"
    chmod 0711 "$stage"
    [[ $(runuser -u "$account" -- "$stage/$asset" --version) == "$rev" ]] || die "Staged revision check failed"
    if (( ! fresh )); then
        ln "$root/litectl" "$stage/previous"
        mv -Tf "$stage/previous" "$root/litectl.previous"
    fi
    if [[ ! -d /usr/local/bin ]]; then install -d -m 0755 /usr/local/bin; fi
    printf '%s %s\n' "$uid" "$rev" > "$stage/marker"
    chmod 0644 "$stage/marker"
    mv -Tf "$stage/$asset" "$root/litectl"
    swapped=1
    [[ $(runuser -u "$account" -- "$root/litectl" --version) == "$rev" ]] || die "Installed revision check failed. Rolling back."
    if (( fresh )); then
        for name in data providers cache logs; do install -d -m 0700 "$root/$name"; done
        install -m 0600 -o "$uid" -g "$gid" /dev/null "$root/data/settings.toml"
        ln -s data/settings.toml "$root/settings.toml"
        for name in data providers cache logs; do chown "$uid:$gid" "$root/$name"; done
    fi
    if [[ ! -L $link ]]; then ln -s "$root/litectl" "$link"; linked=1; fi
    mv -Tf "$stage/marker" "$root/.litectl"
    swapped=0
    trap - EXIT
    rm -rf -- "$stage"
    printf 'Installed litectl %s for %s\n' "$rev" "$account"
}

download() {
    curl -qfsSL --proto '=https' --proto-redir '=https' --connect-timeout 15 --max-time 300 \
        --max-filesize "$3" --retry 2 -A litectl-install -o "$2" "$1"
}

choose_release() {
    local requested=$1 dir=$2 page=1
    while :; do
        download "https://api.github.com/repos/bobapplemac/litectl/releases?per_page=100&page=$page" "$dir/page-$page" 16777216
        [[ $(python3 -c 'import json,sys; print(len(json.load(open(sys.argv[1]))))' "$dir/page-$page") == 100 ]] || break
        (( ++page <= 1000 )) || die "Release pagination limit reached"
    done
    python3 - "$requested" "$dir"/page-* <<'CHOOSE'
import json, re, sys
requested = sys.argv[1]
eligible = []
for file in sys.argv[2:]:
    for release in json.load(open(file)):
        tag = release["tag_name"]
        if release["draft"] or not re.fullmatch(r"r[1-9][0-9]{0,17}", tag):
            continue
        if (requested and tag == requested) or (not requested and not release["prerelease"]):
            eligible.append(int(tag[1:]))
if not eligible:
    sys.exit("No matching published release available.")
print("r" + str(max(eligible)))
CHOOSE
}

main() {
    local revision='' account=${SUDO_USER:-$(id -un)} asset bundle='' downgrade=''
    while (( $# )); do
        case "$1" in
            --revision) revision=$2; shift 2 ;;
            --from) bundle=$2; shift 2 ;;
            --user) account=$2; shift 2 ;;
            --confirmed-from) downgrade=$2; shift 2 ;;
            *) die "Usage: bash install.sh [--user USER] [--revision rN] [--from DIRECTORY]" ;;
        esac
    done
    [[ -z $downgrade || ( -t 0 && -t 1 ) ]] || die "Downgrading requires an interactive terminal"
    [[ $(uname -s) == Linux ]] || die "Linux is required"
    case $(uname -m) in
        x86_64) asset=litectl-linux-x64 ;;
        aarch64|arm64) asset=litectl-linux-arm64 ;;
        *) die "Unsupported Linux architecture" ;;
    esac
    [[ -z $revision || $revision =~ ^r[1-9][0-9]{0,17}$ ]] || die "Expected a revision like r1"
    [[ $(id -u -- "$account") != 0 ]] || die "Run as the intended non-root user or pass --user USER"
    for tool in openssl sha256sum flock runuser; do command -v "$tool" >/dev/null || die "Missing $tool"; done
    if [[ -z $bundle ]]; then
        for tool in python3 curl; do command -v "$tool" >/dev/null || die "Missing $tool"; done
        bundle=$(mktemp -d)
        local cleanup
        printf -v cleanup 'rm -rf -- %q' "$bundle"
        trap "$cleanup" EXIT
        revision=$(choose_release "$revision" "$bundle")
        local base="https://github.com/bobapplemac/litectl/releases/download/$revision"
        download "$base/SHA256SUMS" "$bundle/SHA256SUMS" 4096
        download "$base/SHA256SUMS.sig" "$bundle/SHA256SUMS.sig" 4096
        download "$base/$asset" "$bundle/$asset" 268435456
    else
        bundle=$(realpath -- "$bundle")
    fi
    verify_bundle "$bundle" "$asset" "$revision"
    if (( EUID == 0 )); then
        ( place_bundle "$bundle" "$asset" "$revision" "$account" "$downgrade" )
    else
        command -v sudo >/dev/null || die "sudo is needed for the protected installation step"
        local code
        code=$(declare -f public_key die verify_bundle place_bundle)
        sudo -- /usr/bin/env -i PATH="$PATH" LC_ALL=C /bin/bash --noprofile --norc -c "$code"$'\n''place_bundle "$@"' \
            litectl "$bundle" "$asset" "$revision" "$account" "$downgrade"
    fi
}

main "$@"
