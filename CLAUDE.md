# AloneVpn

An OpenVPN client that sends only chosen programs through the tunnel; everything else keeps using the normal connection. C# / .NET 10, desktop app in Avalonia 12. User-facing text (app, service messages, README) is Turkish; code, comments and commit messages are English.

The people who use this are VPN consumers, not network administrators. Ask for what a consumer app would ask for (server address, username, password) and hide the rest behind an "advanced" option.

## Layout

- `src/AloneVpn` — one executable, `alonevpn`: the privileged background service, the command line, and OpenVPN's hook.
  - `Service/` — platform-independent engine: `TunnelEngine` drives OpenVPN over its management interface; `ITunnelPlatform` is the per-OS part; `ProfileSanitizer` is the allowlist every profile passes before use; control servers (named pipe / Unix socket).
  - `Windows/`, `Linux/` — the platform parts, plus the older foreground commands (`up`, `run`, `down`).
  - `Socks/` — SOCKS5 server whose outgoing sockets are bound to the tunnel address.
- `src/AloneVpn.Ipc` — what the service and its clients share: protocol, client, profile builder, Access Server download, desktop-entry parsing.
- `src/AloneVpn.App` — the desktop app (`AloneVpnApp`). It holds no VPN logic; it polls the service once a second.
- `tests/AloneVpn.Tests` — unit tests. `tests/integration` — Linux end-to-end scripts using a stand-in OpenVPN.

## How programs get into the tunnel

| System | Mechanism | State |
|---|---|---|
| Windows | OpenVPN with `--route-nopull` plus one high-metric default route; SOCKS5 proxy bound to the tunnel address; ProxiFyre (Windows Packet Filter driver) redirects the listed programs into the proxy | works against a real server |
| Linux | tunnel device moved into a network namespace by the `--up` hook; a program is in the tunnel when started inside it (`apps.launch`) | passes the WSL tests; never run against a real OpenVPN or a real desktop |
| macOS | nothing yet, see below | |

## Build and test

```sh
dotnet test tests/AloneVpn.Tests/AloneVpn.Tests.csproj
scripts/publish-windows.ps1                       # artifacts/app-win-x64
# Linux, as root, against artifacts/app-linux-x64/alonevpn:
tests/integration/run-service.sh <alonevpn>       # service, namespace, launching as a user
tests/integration/run-install.sh <alonevpn>       # systemd install/uninstall (real paths)
tests/integration/run.sh <alonevpn>               # the foreground CLI
```

- `alonevpn service run --unprivileged` (Windows) runs everything except the tunnel without admin rights.
- `ALONEVPN_PIPE`, `ALONEVPN_SOCKET`, `ALONEVPN_DATA_DIR` run a test service beside an installed one. Do not start a second service on the default pipe.
- To look at the app: `ALONEVPN_APP_SNAPSHOT=<file.png>` makes it save a picture of its window after 3 s and exit; `ALONEVPN_APP_TAB=n` and `ALONEVPN_APP_NEWPROFILE=1` choose what is shown.

## Things that were learned the hard way

- OpenVPN starts its hook scripts with an almost empty environment. On Windows there is no `ProgramData`, so standard folders do not resolve: pass every path the hook needs as an argument. On Linux assume there may be no `PATH`.
- OpenVPN on Windows rejects a hook path written with backslashes. Use forward slashes.
- The service runs OpenVPN with full privileges on a profile an unprivileged user supplied. Nothing may bypass `ProfileSanitizer`; it runs again every time a stored profile is opened.
- A control server must survive any client behaviour (silent, vanishing, garbage). A request timeout is not a shutdown. `PipeControlServerTests` covers this.
- WinDivert is deliberately not used: Windows Defender deletes its release archive.
- Avalonia 12 loads `libICE`/`libSM` unconditionally on X11 (`EnableSessionManagement` does not prevent it).
- In the integration scripts, a command that is expected to fail must not sit in a pipeline under `set -o pipefail`; capture its output with `|| true` first.
- Never commit a real server address, home IP or user name; tests use documentation ranges (203.0.113.0/24, 10.x).

## What needs the person at the keyboard

Anything requiring administrator rights (installing or updating the service, drivers) and anything requiring the VPN password. Real connection tests therefore go through the app with the user present.

## macOS: where it stands and what to try, in order

Nothing is implemented. `alonevpn` and `AloneVpnApp` compile for `osx-arm64`, but `ServiceRuntime.Start` and `ServiceCommand` refuse to run there, and there is no `ITunnelPlatform` for macOS. Binaries published on another system are unsigned; on Apple Silicon they must at least be ad-hoc signed on the Mac (`codesign -s - -f <file>`) before they will start.

macOS has neither network namespaces nor a ready-made redirector, so the open question is the per-program part. Find out by experiment, cheapest first:

1. **Tunnel beside the normal connection.** OpenVPN from Homebrew, `--route-nopull`, a `utun` device. Check whether a socket bound to the tunnel address really leaves through the tunnel. It is expected not to on macOS (routing does not follow the source address); the `IP_BOUND_IF` socket option probably has to be set as well. `SocksServer` currently only binds the address.
2. **pf routing by group.** Run the program under a dedicated group and route that group's traffic to the tunnel with `pf` (`pass out route-to (utunN <gateway>) ... group <name>` plus NAT to the tunnel address). This would cover UDP (Discord voice) with no Apple developer account. Whether macOS's pf honours `group`/`route-to` for locally generated traffic, and whether NAT applies after `route-to`, is unknown. This is the experiment that decides the design.
3. **Proxy mode as the fallback.** Same as Windows without a redirector: the SOCKS5 proxy only. Programs with a proxy setting work; Discord's text works when started with `--proxy-server`, its voice does not.
4. **Network Extension** (`NETransparentProxyProvider`, Swift, Xcode). The proper way, and the only one Apple supports for per-program routing. Needs a paid Apple Developer account and notarization. Only if 2 fails and the user decides it is worth it.

Other macOS pieces to write once the mechanism is known: a `launchd` daemon instead of systemd; the control socket's peer identity via `LOCAL_PEERCRED`/`getpeereid` (`SO_PEERCRED` is Linux only); where the store lives and how the password is protected (Keychain, or root-only files as on Linux); an `.app` bundle for the desktop app.
