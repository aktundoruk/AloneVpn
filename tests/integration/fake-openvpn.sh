#!/bin/bash
# Stand-in for the real openvpn binary, used by run.sh. It does what OpenVPN
# does from AloneVpn's point of view: opens a tun device in the host namespace,
# calls the --up hook with the usual environment, then stays alive until told
# to stop. No VPN server is involved.

if [ "$1" = "--version" ]; then
    echo "OpenVPN 2.6.14 fake-for-tests"
    exit 1 # the real one exits with 1 here too
fi

dev="" up=""
while [ $# -gt 0 ]; do
    case "$1" in
        --dev) dev="$2"; shift 2 ;;
        --up) up="$2"; shift 2 ;;
        --config | --dev-type | --script-security | --down) shift 2 ;;
        *) shift ;;
    esac
done

ip tuntap add dev "$dev" mode tun || exit 1
# Only matters when the hook failed before moving the device into the namespace.
trap 'ip tuntap del dev "$dev" mode tun 2>/dev/null' EXIT

export dev
export tun_mtu=1400
export ifconfig_local=10.99.0.2
export ifconfig_netmask=255.255.255.0
export route_vpn_gateway=10.99.0.1
export foreign_option_1="dhcp-option DNS 10.99.0.1"

# OpenVPN appends these positional arguments to the hook command.
eval "$up $dev 1400 1453 10.99.0.2 255.255.255.0 init" || exit 1

trap 'exit 0' TERM INT
sleep infinity &
wait $!
