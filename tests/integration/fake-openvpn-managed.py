#!/usr/bin/env python3
"""Stand-in for the openvpn binary, used by run-service.sh.

Behaves like OpenVPN does towards the AloneVpn service: it speaks the
management protocol (password, hold, credential request, state changes),
opens a tun device in the host namespace and runs the --up hook. No VPN
server is involved. The only account it accepts is testuser / testpass.

The hook is started with nothing but OpenVPN's own variables in its
environment (no PATH), because that is what the real program does on at
least one platform and the hook must cope with it.
"""
import os
import shlex
import socket
import subprocess
import sys
import time

IP = "/usr/sbin/ip"
ADDRESS = "10.99.0.2"

args = sys.argv[1:]
if args[:1] == ["--version"]:
    print("OpenVPN 2.6.14 fake-for-tests")
    sys.exit(1)  # the real one exits with 1 here too

dev = up = None
management = None
i = 0
while i < len(args):
    if args[i] == "--dev":
        dev = args[i + 1]
    elif args[i] == "--up":
        up = args[i + 1]
    elif args[i] == "--management":
        management = (args[i + 1], int(args[i + 2]), args[i + 3])
    i += 1

host, port, secret_file = management
with open(secret_file) as f:
    secret = f.read().strip()

listener = socket.socket()
listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
listener.bind((host, port))
listener.listen(1)
print("fake openvpn: MANAGEMENT listening", flush=True)
conn, _ = listener.accept()
reader = conn.makefile("r", encoding="utf-8", newline="\n")


def send(line):
    conn.sendall((line + "\r\n").encode())


def state(name, detail="", local=""):
    send(f">STATE:{int(time.time())},{name},{detail},{local},203.0.113.5,1194,,")


def remove_device():
    # Only matters when the hook failed before moving the device into the namespace.
    subprocess.run([IP, "tuntap", "del", "dev", dev, "mode", "tun"], stderr=subprocess.DEVNULL)


conn.sendall(b"ENTER PASSWORD:")
if reader.readline().strip() != secret:
    send("ERROR: bad password")
    sys.exit(1)
send("SUCCESS: password is correct")
send(">INFO:OpenVPN Management Interface Version 5 -- type 'help' for more info")
send(">HOLD:Waiting for hold release:0")

username = None
for line in reader:
    words = shlex.split(line.strip())
    if not words:
        continue
    if words[:2] == ["state", "on"]:
        send("SUCCESS: real-time state notification set to ON")
    elif words[:2] == ["hold", "release"]:
        send("SUCCESS: hold release succeeded")
        send(">PASSWORD:Need 'Auth' username/password")
    elif words[0] == "username":
        username = words[2]
        send("SUCCESS: 'Auth' username entered, but not yet verified")
    elif words[0] == "password":
        send("SUCCESS: 'Auth' password entered, but not yet verified")
        if (username, words[2]) != ("testuser", "testpass"):
            send(">PASSWORD:Verification Failed: 'Auth'")
            state("EXITING", "auth-failure")
            print("fake openvpn: AUTH_FAILED", flush=True)
            sys.exit(1)

        subprocess.run([IP, "tuntap", "add", "dev", dev, "mode", "tun"], check=True)
        hook_environment = {
            "dev": dev,
            "tun_mtu": "1400",
            "ifconfig_local": ADDRESS,
            "ifconfig_netmask": "255.255.255.0",
            "route_vpn_gateway": "10.99.0.1",
            "foreign_option_1": "dhcp-option DNS 10.99.0.1",
        }
        hook = shlex.split(up) + [dev, "1400", "1453", ADDRESS, "255.255.255.0", "init"]
        if subprocess.run(hook, env=hook_environment).returncode != 0:
            remove_device()
            send(">FATAL:the --up script failed")
            sys.exit(1)
        state("CONNECTED", "SUCCESS", ADDRESS)
        print("fake openvpn: Initialization Sequence Completed", flush=True)
    elif words[:2] == ["signal", "SIGTERM"]:
        send("SUCCESS: signal SIGTERM thrown")
        state("EXITING", "SIGTERM")
        remove_device()
        sys.exit(0)

remove_device()
