#!/bin/bash
# Checks `alonevpn service install` / `uninstall` against a real systemd.
# It installs into the real locations, so it refuses to run where AloneVpn
# is already installed, and removes everything it created.
# Usage (as root): tests/integration/run-install.sh /path/to/alonevpn
set -euo pipefail

BIN="${1:?usage: run-install.sh /path/to/alonevpn}"
UNIT=/etc/systemd/system/alonevpn.service

[ "$(id -u)" = 0 ] || { echo "must run as root" >&2; exit 1; }
[ -d /run/systemd/system ] || { echo "systemd is not running here" >&2; exit 1; }
for existing in "$UNIT" /usr/local/lib/alonevpn /var/lib/alonevpn /usr/local/bin/alonevpn; do
    [ -e "$existing" ] && { echo "$existing exists: AloneVpn seems to be installed, not touching it" >&2; exit 1; }
done

cleanup() {
    systemctl disable --now alonevpn.service >/dev/null 2>&1 || true
    rm -f "$UNIT" /usr/local/bin/alonevpn
    rm -rf /usr/local/lib/alonevpn /var/lib/alonevpn /run/alonevpn
    systemctl daemon-reload
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; systemctl status alonevpn.service --no-pager 2>&1 | tail -12 >&2 || true; exit 1; }
step() { echo "--- $*"; }

step "install"
"$BIN" service install
systemctl is-active --quiet alonevpn.service || fail "service is not active"
systemctl is-enabled --quiet alonevpn.service || fail "service is not enabled at boot"
[ -x /usr/local/lib/alonevpn/alonevpn ] || fail "program was not installed"

step "the installed service answers, also to an ordinary user"
for _ in $(seq 1 50); do [ -S /run/alonevpn/control.sock ] && break; sleep 0.1; done
alonevpn ctl status | grep -q '"phase": "disconnected"' || fail "no answer through the installed command"
setpriv --reuid=1000 --regid=1000 --init-groups alonevpn ctl status | grep -q '"launchesApps": true' \
    || fail "an ordinary user got no answer"
[ "$(stat -c %a /var/lib/alonevpn)" = 700 ] || fail "data directory is not private"

step "installing again updates in place"
"$BIN" service install >/dev/null
systemctl is-active --quiet alonevpn.service || fail "service is not active after reinstall"

step "restart keeps working"
systemctl restart alonevpn.service
for _ in $(seq 1 50); do alonevpn ctl status >/dev/null 2>&1 && break; sleep 0.1; done
alonevpn ctl status | grep -q '"phase"' || fail "no answer after restart"

step "uninstall"
alonevpn service uninstall
systemctl is-active --quiet alonevpn.service && fail "service still active"
[ -e "$UNIT" ] && fail "unit file left behind"
[ -e /usr/local/bin/alonevpn ] && fail "shortcut left behind"
[ -d /var/lib/alonevpn ] || fail "settings should be kept on uninstall"

echo "PASS"
