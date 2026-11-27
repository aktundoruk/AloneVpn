#!/bin/bash
# End-to-end check of the Linux backend without a VPN server.
# Usage (as root): tests/integration/run.sh /path/to/alonevpn
set -euo pipefail

BIN="${1:?usage: run.sh /path/to/alonevpn}"
HERE="$(dirname "$(readlink -f "$0")")"
NS=alonevpn-it
DEV=aloneit0

[ "$(id -u)" = 0 ] || { echo "must run as root" >&2; exit 1; }

work="$(mktemp -d)"
cfg="$work/config.json"
touch "$work/test.ovpn"
cat > "$cfg" <<EOF
{
  "profile": "$work/test.ovpn",
  "openVpnPath": "$HERE/fake-openvpn.sh",
  "linux": { "namespace": "$NS", "tunName": "$DEV" }
}
EOF

up_pid=""
cleanup() {
    if [ -n "$up_pid" ]; then
        kill "$up_pid" 2>/dev/null || true
        wait "$up_pid" 2>/dev/null || true
    fi
    ip netns del "$NS" 2>/dev/null || true
    rm -rf "$work"
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
step() { echo "--- $*"; }

step "up"
"$BIN" up --config "$cfg" &
up_pid=$!
for _ in $(seq 1 100); do
    "$BIN" status --config "$cfg" 2>/dev/null | grep -q '^connected' && break
    sleep 0.1
done
"$BIN" status --config "$cfg" | grep -q '^connected' || fail "tunnel never reported connected"
"$BIN" status --config "$cfg"

step "the device is inside the namespace and nowhere else"
ip link show dev "$DEV" >/dev/null 2>&1 && fail "$DEV is still in the host namespace"
ip -n "$NS" -4 -o addr show dev "$DEV" | grep -q 'inet 10.99.0.2/24' || fail "address missing"
ip -n "$NS" link show dev "$DEV" | grep -q 'mtu 1400' || fail "mtu not applied"
ip -n "$NS" route show default | grep -q "dev $DEV" || fail "default route missing"

step "apps in the namespace see only lo and the tunnel"
links="$("$BIN" run --config "$cfg" -- ip -o link | awk -F': ' '{print $2}' | sort | tr '\n' ' ')"
[ "$links" = "$DEV lo " ] || fail "unexpected interfaces: $links"

step "apps in the namespace use the pushed DNS server"
"$BIN" run --config "$cfg" -- cat /etc/resolv.conf | grep -q '^nameserver 10.99.0.1$' || fail "resolv.conf not replaced"
"$BIN" run --config "$cfg" -- grep '^hosts:' /etc/nsswitch.conf | grep -qx 'hosts: files dns' || fail "nsswitch.conf not replaced"
grep -q '^nameserver 10.99.0.1$' /etc/resolv.conf && fail "host resolv.conf was changed"

step "run drops root when called through sudo"
uid="$(SUDO_UID=1000 SUDO_GID=1000 "$BIN" run --config "$cfg" -- id -u)"
[ "$uid" = 1000 ] || fail "expected uid 1000, got $uid"

step "exit code of the wrapped program is passed through"
set +e
"$BIN" run --config "$cfg" -- sh -c 'exit 7'
code=$?
set -e
[ "$code" = 7 ] || fail "expected exit code 7, got $code"

step "a second up is refused"
second="$("$BIN" up --config "$cfg" 2>&1 || true)"
echo "$second" | grep -q 'already running' || fail "second up was not refused: $second"
[ -e "/run/netns/$NS" ] || fail "the refused second up removed the namespace"

step "down"
"$BIN" down --config "$cfg"
wait "$up_pid" || true
up_pid=""
[ -e "/run/netns/$NS" ] && fail "namespace left behind"
[ -e "/etc/netns/$NS" ] && fail "/etc/netns/$NS left behind"
[ -e "/run/alonevpn/$NS" ] && fail "state directory left behind"
final="$("$BIN" status --config "$cfg" || true)" # status exits non-zero when down
[ "$final" = "down" ] || fail "status is '$final', expected 'down'"

echo "PASS"
