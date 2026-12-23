#!/bin/bash
# For a disposable Linux test guest with user "review" and local fixtures only.
set -euo pipefail
[[ $EUID == 0 && -f /bundle/test-guest && ! -e /opt/litectl && ! -e /usr/local/bin/litectl ]] || exit 2
cd /
account=${1:-review}
[[ $account == root || $account == review ]] || exit 2
as_user() {
    if [[ $account == root ]]; then "$@"; else runuser -u review -- "$@"; fi
}
install_test() { as_user bash /bundle/install.sh --from "/bundle/$1" --revision "${2:-$1}"; }
version() { as_user /usr/local/bin/litectl --version; }
expect_failure() {
    if "$@"; then printf 'Unexpected success %s\n' "$1"; exit 1; fi
}
echo "Test on $(uname -m) as $account"
root=/opt/litectl
expect_failure install_test r11
[[ ! -e $root && ! -L /usr/local/bin/litectl ]]
expect_failure install_test r12
[[ ! -e $root && ! -L /usr/local/bin/litectl ]]
install_test r9
[[ $(version) == r9 ]]
[[ $(stat -c "%a:%u" "$root/litectl") == 755:0 ]]
[[ $(stat -Lc "%a:%U" "$root/settings.toml") == 600:$account ]]
[[ $(readlink /usr/local/bin/litectl) == "$root/litectl" ]]
for dir in data providers cache logs; do
    [[ $(stat -c '%a:%U' "$root/$dir") == 700:$account ]]
done
if [[ $account == review ]]; then
    as_user test ! -w "$root/litectl"
    as_user test ! -w "$root"
    expect_failure /usr/local/bin/litectl status
    expect_failure bash /bundle/install.sh --from /bundle/r9 --revision r9
    bash /bundle/install.sh --user review --from /bundle/r9 --revision r9
else
    expect_failure bash /bundle/install.sh --user review --from /bundle/r9 --revision r9
fi
as_user python3 /bundle/terminal_smoke.py "$root/litectl"
as_user test -w "$root/data"
as_user /usr/local/bin/litectl status
as_user sh -ec 'echo preserve > /opt/litectl/data/fixture; printf "%s\n" "[litellm]" "base_url = \"http://127.0.0.1:1\"" "management_key = \"synthetic-local\"" > /opt/litectl/settings.toml'
as_user /usr/local/bin/litectl status --json
as_user python3 /bundle/backup_smoke.py
# Even with no history a sync checks inventory. An offline gateway must never report success.
expect_failure as_user /usr/local/bin/litectl sync --json
before=$(sha256sum "$root/settings.toml" "$root/data/fixture")
expect_failure install_test bad r10
[[ $(version) == r9 ]]
expect_failure install_test r10 r11
[[ $(version) == r9 ]]
install_test r10
[[ $(version) == r10 && $(as_user "$root/litectl.previous" --version) == r9 ]]
expect_failure install_test r9
expect_failure as_user bash /bundle/install.sh --from /bundle/r9 --revision r9 --confirmed-from r10 </dev/null
[[ $(version) == r10 ]]
install_test r10
[[ $(version) == r10 ]]
expect_failure install_test r11
[[ $(version) == r10 ]]
expect_failure install_test r12
[[ $(version) == r10 ]]
[[ $(sha256sum "$root/settings.toml" "$root/data/fixture") == "$before" ]]
expect_failure as_user /usr/local/bin/litectl sync --dry-run
echo "Installation, upgrade, rollback and permissions verified"
