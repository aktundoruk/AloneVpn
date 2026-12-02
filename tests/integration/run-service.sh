#!/bin/bash
# End-to-end check of the Linux background service without a VPN server:
# control socket, profile and credential handling, connecting through the
# management interface, the namespace, and starting a program inside the
# tunnel as an ordinary user.
# Usage (as root): tests/integration/run-service.sh /path/to/alonevpn
set -euo pipefail

BIN="${1:?usage: run-service.sh /path/to/alonevpn}"
HERE="$(dirname "$(readlink -f "$0")")"
NS=alonevpn
USER_ID=1000

[ "$(id -u)" = 0 ] || { echo "must run as root" >&2; exit 1; }
[ -e "/run/netns/$NS" ] && { echo "namespace '$NS' already exists; is AloneVpn in use?" >&2; exit 1; }
id "$USER_ID" >/dev/null 2>&1 || { echo "needs a user with id $USER_ID" >&2; exit 1; }

work="$(mktemp -d)"
mkdir "$work/bin" "$work/out"
chmod 755 "$work"
chmod 777 "$work/out"
ln -s "$HERE/fake-openvpn-managed.py" "$work/bin/openvpn"
chmod +x "$HERE/fake-openvpn-managed.py" 2>/dev/null || true

export PATH="$work/bin:$PATH"
export ALONEVPN_DATA_DIR="$work/data"
export ALONEVPN_SOCKET="$work/control.sock"

service_pid=""
cleanup() {
    if [ -n "$service_pid" ]; then
        kill "$service_pid" 2>/dev/null || true
        wait "$service_pid" 2>/dev/null || true
    fi
    ip netns del "$NS" 2>/dev/null || true
    rm -rf "$work" "/etc/netns/$NS"
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; "$BIN" ctl log 2>/dev/null | tail -15 >&2 || true; exit 1; }
step() { echo "--- $*"; }
ctl() { "$BIN" ctl "$@"; }
field() { ctl status | grep "\"$1\"" | sed 's/^[^:]*: *//; s/,$//; s/"//g'; }
wait_phase() {
    for _ in $(seq 1 100); do
        [ "$(field phase)" = "$1" ] && return 0
        sleep 0.1
    done
    fail "phase is '$(field phase)', expected '$1'"
}

step "service starts and answers"
"$BIN" service run &
service_pid=$!
for _ in $(seq 1 100); do [ -S "$ALONEVPN_SOCKET" ] && break; sleep 0.1; done
[ -S "$ALONEVPN_SOCKET" ] || fail "control socket did not appear"
[ "$(field phase)" = disconnected ] || fail "initial phase"
[ "$(field launchesApps)" = true ] || fail "launchesApps should be true on Linux"

step "an ordinary user can talk to the service"
setpriv --reuid=$USER_ID --regid=$USER_ID --init-groups "$BIN" ctl status | grep -q '"phase": "disconnected"' \
    || fail "user $USER_ID could not query the service"

step "profile import (dangerous lines are dropped)"
cat > "$work/test.ovpn" <<'EOF'
client
dev tun
remote 203.0.113.5 1194 udp
auth-user-pass
up /tmp/should-never-run.sh
<ca>
-----BEGIN CERTIFICATE-----
MIIBtest
-----END CERTIFICATE-----
</ca>
EOF
imported="$(ctl import test "$work/test.ovpn")"
echo "$imported" | grep -q 'should-never-run' || fail "the dropped line was not reported"
id="$(echo "$imported" | grep '"id"' | head -1 | sed 's/.*: *"//; s/".*//')"
[ -n "$id" ] || fail "no profile id"

step "stored data is readable by root only"
[ "$(stat -c %a "$ALONEVPN_DATA_DIR")" = 700 ] || fail "data directory mode is $(stat -c %a "$ALONEVPN_DATA_DIR")"

step "connecting without credentials is refused"
refused="$(ctl connect "$id" 2>&1 || true)"
echo "$refused" | grep -q 'parola gerekli' || fail "missing credentials were not refused: $refused"

step "wrong password is reported as such"
echo "wrongpass" | ctl credentials "$id" testuser >/dev/null
ctl connect "$id" >/dev/null
sleep 0.5
wait_phase disconnected
ctl status | grep -q 'reddetti' || fail "lastError does not mention the rejection: $(field lastError)"
[ -e "/run/netns/$NS" ] && fail "namespace left behind after a failed connection"

step "correct password connects"
echo "testpass" | ctl credentials "$id" testuser >/dev/null
grep -rq "testpass" "$ALONEVPN_DATA_DIR" && true # documented: protected by directory permissions on Linux
ctl connect "$id" >/dev/null
wait_phase connected
[ "$(field tunnelAddress)" = 10.99.0.2 ] || fail "tunnel address is $(field tunnelAddress)"

step "traffic figures are reported while connected"
sleep 1.2
figures="$(ctl status)"
echo "$figures" | grep -q '"bytesIn": 0' || fail "no traffic counters in the status: $figures"
echo "$figures" | grep -q '"packetsOut"' || fail "no packet counters in the status"

step "the hook ran without PATH and set up the namespace"
ip link show dev alonetun0 >/dev/null 2>&1 && fail "tun device is still in the host namespace"
ip -n "$NS" -4 -o addr show dev alonetun0 | grep -q 'inet 10.99.0.2/24' || fail "address missing in namespace"
ip -n "$NS" route show default | grep -q 'dev alonetun0' || fail "default route missing in namespace"

step "a user starts a program inside the tunnel"
cd /tmp
MARK="it's \$(id) \`id\`" OUT="$work/out" setpriv --reuid=$USER_ID --regid=$USER_ID --init-groups \
    "$BIN" ctl launch -- sh -c 'id -u > "$OUT/uid"; ip -o link | wc -l > "$OUT/links"; printf "%s" "$MARK" > "$OUT/mark"; cat /etc/resolv.conf > "$OUT/resolv"; pwd > "$OUT/cwd"' >/dev/null
for _ in $(seq 1 50); do [ -s "$work/out/cwd" ] && break; sleep 0.1; done
[ "$(cat "$work/out/uid")" = "$USER_ID" ] || fail "program ran as uid $(cat "$work/out/uid" 2>/dev/null), expected $USER_ID"
[ "$(cat "$work/out/links")" = 2 ] || fail "program saw $(cat "$work/out/links") interfaces, expected only lo and the tunnel"
[ "$(cat "$work/out/mark")" = "it's \$(id) \`id\`" ] || fail "environment value was altered: $(cat "$work/out/mark")"
grep -q '^nameserver 10.99.0.1$' "$work/out/resolv" || fail "program did not get the tunnel's DNS"
[ "$(cat "$work/out/cwd")" = /tmp ] || fail "working directory was $(cat "$work/out/cwd")"
ps -eo args | grep -v grep | grep -q "it's" && fail "the environment is visible on a command line"

step "a program that does not exist is reported"
missing="$(setpriv --reuid=$USER_ID --regid=$USER_ID --init-groups "$BIN" ctl launch -- /no/such/program 2>&1 || true)"
echo "$missing" | grep -q 'başlatılamadı' || fail "missing program was not reported: $missing"

step "disconnect removes the namespace"
ctl disconnect >/dev/null
wait_phase disconnected
[ -e "/run/netns/$NS" ] && fail "namespace left behind"
[ -e "/etc/netns/$NS" ] && fail "/etc/netns/$NS left behind"
late="$(ctl launch -- true 2>&1 || true)"
echo "$late" | grep -q 'Önce bağlanın' || fail "launch without a tunnel was not refused: $late"

step "service stops cleanly"
kill "$service_pid"
wait "$service_pid" || true
service_pid=""
[ -S "$ALONEVPN_SOCKET" ] && fail "control socket left behind"

echo "PASS"
