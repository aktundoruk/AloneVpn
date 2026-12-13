# AloneVpn

An OpenVPN client that sends only chosen programs through the tunnel; everything else keeps using the normal connection. C# / .NET 10, desktop app in Avalonia 12. User-facing text (app, service messages, README) is Turkish; code, comments and commit messages are English.

The people who use this are VPN consumers, not network administrators. Ask for what a consumer app would ask for (server address, username, password) and hide the rest behind an "advanced" option.

## Layout

- `src/AloneVpn` — one executable, `alonevpn`: the privileged background service, the command line, and OpenVPN's hook.
  - `Service/` — platform-independent engine: `TunnelEngine` drives OpenVPN over its management interface; `ITunnelPlatform` is the per-OS part; `ProfileSanitizer` is the allowlist every profile passes before use; control servers (named pipe / Unix socket).
  - `Windows/`, `Linux/`, `Mac/` — the platform parts, plus (Windows, Linux) the older foreground commands (`up`, `run`, `down`).
  - `Socks/` — SOCKS5 server whose outgoing sockets are bound to the tunnel address.
- `src/AloneVpn.Ipc` — what the service and its clients share: protocol, client, profile builder, Access Server download, desktop-entry parsing.
- `src/AloneVpn.App` — the desktop app (`AloneVpnApp`). It holds no VPN logic; it polls the service once a second.
  - `Views/` — `MainWindow` is the frame (menu at the left, message strips, the "add a program" panel); each page is a view of its own (`HomePage`, `ServersPage`, `SettingsPage`, `UpdatesPage`, `LogPage`), all on the one `MainViewModel`.
  - `Styles/` and `App.axaml` — the look. Colours are the `Av*` brushes in `App.axaml`, defined once for the light and once for the dark theme; views name those and never a colour of their own. Buttons, the on/off switch and the menu rows have templates of our own (`ControlThemes.axaml`); text boxes, lists and progress bars are still Fluent's. Icons are line shapes in `Icons.axaml` drawn by `Controls/Icon`: no icon package.
- `tests/AloneVpn.Tests` — unit tests. `tests/integration` — Linux end-to-end scripts using a stand-in OpenVPN.

## How programs get into the tunnel

| System | Mechanism | State |
|---|---|---|
| Windows | OpenVPN with `--route-nopull` plus one high-metric default route; SOCKS5 proxy bound to the tunnel address; ProxiFyre (Windows Packet Filter driver) redirects the listed programs into the proxy | works against a real server |
| Linux | tunnel device moved into a network namespace by the `--up` hook; a program is in the tunnel when started inside it (`apps.launch`) | passes the WSL tests; never run against a real OpenVPN or a real desktop |
| macOS | `utun` device with `--route-nopull`; programs started under a dedicated group whose traffic `pf` routes to the device; SOCKS5 proxy tied to the device | written blind on Windows: compiles, has never run on a Mac |

### The whole machine instead of the listed programs (Windows)

`TunnelMode` (`mode.set`, `StatusDto.Mode`) is the user's switch between `SelectedApps` (the table above) and `AllTraffic`. The choice is stored by the service (`ServiceStore.Mode`) and holds for every connection. OpenVPN sets up routing when it starts, so each `Session` carries the mode it was started with and a change while connected rebuilds the tunnel in the background (`TunnelEngine.SetMode` → `Reconnect`); `mode.set` itself returns at once.

For `AllTraffic`, `OpenVpnArgs.ForWindowsService` gets a `FullTunnel`: `--redirect-gateway def1 ipv6`, DNS servers of our own on the adapter plus `--block-outside-dns`, and IPv6 routed into the adapter and refused there (`--ifconfig-ipv6` with a private address, `--block-ipv6`). `--route-nopull` stays on in both modes: the server never decides routing or DNS. ProxiFyre is stopped in this mode; the app list is kept for the way back. A profile cannot ask for any of this itself (`ProfileSanitizer` drops routing directives).

Not there: a kill switch (traffic uses the normal connection while OpenVPN reconnects, and during the few seconds of a mode change), and Linux/macOS (`ITunnelPlatform.SupportsFullTunnel` is false there, the app hides the switch). OpenVPN 2.7.9 accepts the argument set (checked against an unreachable test server); the routing itself needs administrator rights and a real server, so it is the user's to try.

## Build and test

```sh
dotnet test tests/AloneVpn.Tests/AloneVpn.Tests.csproj
scripts/publish-windows.ps1                       # artifacts/app-win-x64
scripts/build-setup.ps1                           # artifacts/setup/AloneVpn-Setup-<version>.exe (needs Inno Setup 6)
# Linux, as root, against artifacts/app-linux-x64/alonevpn:
tests/integration/run-service.sh <alonevpn>       # service, namespace, launching as a user
tests/integration/run-install.sh <alonevpn>       # systemd install/uninstall (real paths)
tests/integration/run.sh <alonevpn>               # the foreground CLI
```

- `alonevpn service run --unprivileged` (Windows) runs everything except the tunnel without admin rights.
- `ALONEVPN_PIPE`, `ALONEVPN_SOCKET`, `ALONEVPN_DATA_DIR` run a test service beside an installed one. Do not start a second service on the default pipe.
- To look at the app: `ALONEVPN_APP_SNAPSHOT=<file.png>` makes it save a picture of its window after 3 s and exit; `ALONEVPN_APP_TAB=n` (the pages of the menu, 0-4: Ana sayfa, Sunucular, Ayarlar, Güncellemeler, Sorun giderme), `ALONEVPN_APP_NEWPROFILE=1`, `ALONEVPN_APP_EDITPROFILE=1` and `ALONEVPN_APP_ADDAPP=1` choose what is shown; `ALONEVPN_APP_THEME=light|dark` picks the theme; `ALONEVPN_APP_ALLTRAFFIC=1` presses "Tüm trafik" and `ALONEVPN_APP_PAUSEAPP=1` switches the last listed program off, each after a second. A snapshot does not include the title bar; `scripts/capture-window.ps1` photographs the real window. `ALONEVPN_APP_DEMO=connected|disconnected|empty|outdated|update` replaces the service with made-up data (`DemoControlClient`), so any state can be looked at without a VPN or admin rights.
- Traffic figures (`MetricsDto` in the status) are computed only when a status request arrives: counters at most once a second, a latency probe at most every ten. Nothing runs on a timer, so a closed window costs nothing. The app and the service carry the same version; when they differ the app offers to update the service.
- On Windows, closing the window only hides the app beside the clock (`BackgroundPresence`: tray icon, menu, the one-time notice `CloseNoticeWindow`); the user can turn that off from the icon's menu. While hidden the app asks the service every 5 s instead of every second. Only one copy runs per session (`SingleInstance`); a second start makes the first show its window. The demo mode runs under a name of its own, and a snapshot run is exempt from both, so neither disturbs an installed app that is running. Setup ends the app (`taskkill`) before replacing files, because asking it to close would only hide it.
- "Start with Windows" is the user's own Run entry (`StartupEntry` in `AloneVpn.Ipc`), written by the app from the "Ayarlar" page; it starts the app with `--background`, which keeps the window closed. The registry itself is the source of truth, not `settings.json`.
- The list of programs on the home page holds two kinds of rows. Switched on: the service's own list (`apps.set`). Switched off: remembered only by the app (`AppSettings.PausedApps`) and absent from the service's list, so the service needs no notion of "paused". A program's icon is read from its file (`AppIcons`, Windows); the service knows only the file name, so the path comes from the running process, the file the user picked, or `AppSettings.AppPaths` (where it was last seen). No path means the first letter is shown instead.
- The title bar is the system's own, recoloured to match the window on Windows 11 (`WindowChrome`); the client area is not extended into it, so dragging, snapping and the caption buttons need nothing from us.
- A stored profile never leaves the service (it may hold private keys). Editing a server therefore means `profiles.update` with a new name and/or a whole new profile text (fetched again from the server, or another file); the id and the stored credentials stay. The profile in use can be renamed but not given other settings.

## Server kit (`sunucu/`)

Not part of the client: files for an OpenVPN Community server (Ubuntu 26.04 / Debian 13) that AloneVpn can add with address, username and password. `profil-servisi.py` imitates Access Server's `GET /rest/GetUserlogin` (Basic auth, returns the `.ovpn`, errors as Access Server's XML); it listens on 127.0.0.1:8443 behind OpenVPN's `port-share` on TCP 443, which is where `AccessServerClient` asks when the user gives a bare address. Login needs certificate + per-user tls-crypt-v2 key + scrypt password (`vpnparola.py`). `kur.sh` sets everything up and must stay safe to run again; `vpn-kullanici` manages users. Both read the server's address from `/etc/default/vpn-kullanici`: no address in the files, examples use 203.0.113.0/24. Identifiers, file names and messages there are Turkish (as on the server it was taken from); comments are English. `sunucu/BENIOKU.md` is the user-facing description.

State: taken from a hand-built Ubuntu 26.04 server (OpenVPN 2.7, DCO) where curl, the OpenVPN 2.7 Linux client and AloneVpn on Windows worked. `kur.sh` itself has not been run on a fresh server, nor anything on Debian 13. Check with `bash -n`, `shellcheck` and `python3 -m py_compile`. The profile service faces the internet through `port-share`, so like the control servers it must survive any client: TLS starts in the connection's own thread with a time limit (`Sunucu.finish_request`), never on the listening socket, where one silent client would block everyone. NAT is in ufw's `/etc/ufw/after.init` hook (`iptables -t nat -C ... || -A ...`), not in `before.rules`: ufw loads `before.rules` with `iptables-restore --noflush`, so a `*nat` rule there is added again on every `ufw reload`; `kur.sh` removes the block older versions wrote and the duplicates it left. `vpn-kullanici ekle` reads the password before it creates anything, so a mistyped one leaves no half-made user. A profile the kit writes must still pass `ProfileSanitizer` unchanged (it only uses allowed directives); keep it that way.

## The .NET runtime is ours to patch

The published programs are self-contained: they carry their own .NET runtime, which Windows Update does not touch. 0.2.x shipped 10.0.13 (what the installed SDK knew) while 10.0.16 was current, three security releases later. `Directory.Build.props` now names the patch for every build that targets a system (`-r ...`), and `scripts/build-setup.ps1` asks Microsoft's release list and refuses to build a setup with anything but the latest patch (`-SkipRuntimeCheck` overrides). When a new patch is out: change the version there, run the tests, release. `dotnet list AloneVpn.slnx package --vulnerable --include-transitive` checks the NuGet packages (it does not cover the runtime pack).

## Updates

The app (not the service) asks GitHub for the project's releases when it starts and once a day while open (`UpdateCheck` and `ReleaseNotes` in `AloneVpn.Ipc`, `MainViewModel.Updates.cs`). It only tells the user: a mark beside "Güncellemeler" in the menu and a one-line strip above the other pages. That page presents the newer version — the release's description, and separately what it needs done on the VPN server — and installs it if asked. The user can skip a version (no mark, no strip for it; it stays on the page) or turn the check off (`AppSettings`, `%APPDATA%\AloneVpn\settings.json`). On Windows "Güncelle" downloads the release's setup program, checks it against the SHA-256 GitHub records for the asset, and runs it with `/SILENT /RELAUNCH=1`; setup asks for elevation itself and reopens the app.

A release is seen when: the repository is public, the tag is `v<version>`, it is not a draft or pre-release, and the asset is named `AloneVpn-Setup-<version>.exe`. Anything else (other name, other host, no digest) is announced with a link to the release page only; the app never downloads it. To cut a release: bump `<Version>` in both project files, `scripts/build-setup.ps1`, then `gh release create v<version> artifacts\setup\AloneVpn-Setup-<version>.exe` — publishing is the user's call.

Release descriptions are what users read in the app, so write them for users, in Turkish, as short Markdown (headings and bullets; the app shows plain lines). **Whatever must be done on the VPN server goes under a heading starting with "Sunucu" (`## Sunucu tarafı`)**: the app shows that part in its own warning box. No such heading means "nothing to do on the server". All versions newer than the running one are shown, so each release describes only its own changes. Version 0.2.0 asks `/releases/latest` and shows a banner instead of the page; do not break what it relies on (tag, asset name, digest).

`ALONEVPN_APP_DEMO=update` shows all of this without touching the network (`ALONEVPN_APP_TAB=3` opens the page). The icon is drawn by `scripts/make-icon.ps1`.

## Things that were learned the hard way

- OpenVPN starts its hook scripts with an almost empty environment. On Windows there is no `ProgramData`, so standard folders do not resolve: pass every path the hook needs as an argument. On Linux assume there may be no `PATH`.
- OpenVPN on Windows rejects a hook path written with backslashes. Use forward slashes.
- The service runs OpenVPN with full privileges on a profile an unprivileged user supplied. Nothing may bypass `ProfileSanitizer`; it runs again every time a stored profile is opened.
- A control server must survive any client behaviour (silent, vanishing, garbage). A request timeout is not a shutdown. `PipeControlServerTests` covers this.
- WinDivert is deliberately not used: Windows Defender deletes its release archive.
- Avalonia 12 loads `libICE`/`libSM` unconditionally on X11 (`EnableSessionManagement` does not prevent it).
- In the integration scripts, a command that is expected to fail must not sit in a pipeline under `set -o pipefail`; capture its output with `|| true` first.
- Scripts that Linux runs must keep Unix line endings; `.gitattributes` pins `*.sh` and `*.py`. A script checked out with CRLF on Windows fails in WSL with a misleading error (the stand-in OpenVPN once "had no version").
- Never commit a real server address, home IP or user name; tests use documentation ranges (203.0.113.0/24, 10.x).

## What needs the person at the keyboard

Anything requiring administrator rights (installing or updating the service, drivers) and anything requiring the VPN password. Real connection tests therefore go through the app with the user present.

## macOS: written but never run

All of `src/AloneVpn/Mac`, the macOS branches in `ServiceCommand` / `ServiceRuntime` / `UnixControlServer`, `MacApps` and the macOS branch of the app's service installer were written on Windows without a Mac. They compile for `osx-arm64` and `osx-x64` and the pure parts are unit-tested (`MacTests`). Nothing else is known to work. Treat every system command in `MacNetwork` as a guess to be checked, and expect the first run to fail somewhere.

Binaries published on another system are unsigned. On Apple Silicon they must at least be ad-hoc signed on the Mac before they start, and files copied from elsewhere may carry a quarantine flag:

```sh
xattr -dr com.apple.quarantine artifacts/app-osx-arm64
codesign -s - -f artifacts/app-osx-arm64/alonevpn artifacts/app-osx-arm64/AloneVpnApp artifacts/app-osx-arm64/*.dylib
```

Building on the Mac itself (`dotnet publish -r osx-arm64 ...`, as in README) avoids both.

### The design

macOS has neither network namespaces nor a ready-made redirector. The design uses what the system has:

- OpenVPN (Homebrew) opens a `utun` device with `--route-nopull`; no hook.
- A program is in the tunnel when it runs with the group `alonevpn-tunnel`. The service loads `pf` rules into the anchor `com.apple/alonevpn` that route that group's TCP/UDP to the device, translate its source address to the tunnel's, and refuse its IPv6.
- Programs are started from the app, as on Linux (`LaunchesApps`). The service runs `launchctl asuser <uid> alonevpn drop-exec`; that helper, still root, sets the groups, group and user itself and then `execve`s the program with the user's environment. (No `setpriv` on macOS; default sudoers does not let root pick a group.)
- A SOCKS5 proxy on 127.0.0.1:1080 with `IP_BOUND_IF` on its outgoing sockets, plus a default route scoped to the device, for programs that have a proxy setting.

### What to check, in order

Each step tells whether the next is worth trying. Do them by hand with `sudo` before trusting the code.

1. **Does the service start and answer?** `sudo ./alonevpn service run`, then `./alonevpn ctl status` as a normal user. Exercises the Unix socket and `LOCAL_PEERCRED` (`ParseXucred` assumes the documented `struct xucred` layout).
2. **Does the tunnel come up beside the normal connection?** Connect through `ctl` or the app. `ifconfig` should show a `utun` with the tunnel address and `netstat -rn` no new default route. `MacNetwork.InterfaceWithAddress` must find the device.
3. **Does the proxy leave through the tunnel?** `curl --socks5 127.0.0.1:1080 https://api.ipify.org` should print the VPN's address. If not: the scoped route (`route -n add -ifscope utunN -net 0.0.0.0/0 -interface utunN`) or `IP_BOUND_IF` (option 25 at level `IPPROTO_IP`, 4-byte interface index) is wrong.
4. **Does pf route a group?** This decides the design. By hand: `sudo pfctl -a com.apple/alonevpn -sr` and `-sn` after connecting should list the rules; then run something under the group and compare addresses. If `group` or `route-to` is not honoured for locally generated traffic, or NAT is not applied after `route-to`, try `user` instead of `group`, a gateway form `route-to (utunN <gateway>)`, or `rdr`/`divert`. If nothing works, fall back to proxy mode and say so to the user.
5. **Does launching work?** `./alonevpn ctl launch /usr/bin/id` cannot show output (nothing is redirected); use a command that writes to a file. Check uid, gid (`alonevpn-tunnel`), that a GUI program gets a window (the reason for `launchctl asuser`), and that `.NET`'s `execve` leaves the program healthy.
6. **Does the daemon install?** `sudo ./alonevpn service install` writes `/Library/LaunchDaemons/com.alonevpn.service.plist` and bootstraps it; log in `/var/log/alonevpn.log`. From the app the same runs through `osascript ... with administrator privileges`.
7. **The app.** It runs as a bare executable from a terminal. An `.app` bundle, icon and signing are still to do.

If step 4 cannot be made to work, the remaining way to get Discord's voice into the tunnel is a Network Extension (`NETransparentProxyProvider`, Swift, Xcode), which needs a paid Apple Developer account and notarization. That is the user's decision, not a default.

Known gaps: DNS of tunnelled programs goes through the system resolver, outside the tunnel (as on Windows by default); passwords are protected only by the root-only data directory `/var/db/alonevpn` (Keychain would be the proper place); nothing here has an integration test.
