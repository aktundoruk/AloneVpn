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
  - `Views/` — `MainWindow` is the frame (menu at the left, message strips, the "add a program" panel); each page is a view of its own (`HomePage`, `ServersPage`, `SettingsPage`, `UpdatesPage`, `LogPage`), all on the one `MainViewModel`. `TrayPanelWindow` and `TrayNoticeWindow` are the two small windows beside the clock (below).
  - `Styles/` and `App.axaml` — the look. Colours are the `Av*` brushes in `App.axaml`, defined once for the light and once for the dark theme; views name those and never a colour of their own. Buttons, the on/off switch and the menu rows have templates of our own (`ControlThemes.axaml`); text boxes, lists and progress bars are still Fluent's. Icons are line shapes in `Icons.axaml` drawn by `Controls/Icon`: no icon package.
- `tests/AloneVpn.Tests` — unit tests. `tests/FakeOpenVpn` — a stand-in OpenVPN they start as a process. `tests/integration` — Linux end-to-end scripts using a stand-in OpenVPN.

## How programs get into the tunnel

| System | Mechanism | State |
|---|---|---|
| Windows | OpenVPN with `--route-nopull` plus one high-metric default route; SOCKS5 proxy bound to the tunnel address; ProxiFyre (Windows Packet Filter driver) redirects the listed programs into the proxy | works against a real server |
| Linux | tunnel device moved into a network namespace by the `--up` hook; a program is in the tunnel when started inside it (`apps.launch`) | passes the WSL tests; never run against a real OpenVPN or a real desktop |
| macOS | none yet: `utun` device with `--route-nopull` and a SOCKS5 proxy tied to the device, for programs that have a proxy setting (the app calls this "Yalnızca proxy" and hides the program list) | runs on a real Mac against a real server; per-program needs a Network Extension, see below |

### The whole machine instead of the listed programs (Windows, macOS)

`TunnelMode` (`mode.set`, `StatusDto.Mode`) is the user's switch between `SelectedApps` (the table above) and `AllTraffic`. The choice is stored by the service (`ServiceStore.Mode`) and holds for every connection. OpenVPN sets up routing when it starts, so each `Session` carries the mode it was started with and a change while connected rebuilds the tunnel in the background (`TunnelEngine.SetMode` → `Reconnect`); `mode.set` itself returns at once.

For `AllTraffic`, `OpenVpnArgs.ForWindowsService` gets a `FullTunnel`: `--redirect-gateway def1 ipv6`, DNS servers of our own on the adapter plus `--block-outside-dns`, and IPv6 routed into the adapter and refused there (`--ifconfig-ipv6` with a private address, `--block-ipv6`). `--route-nopull` stays on in both modes: the server never decides routing or DNS. ProxiFyre is stopped in this mode; the app list is kept for the way back. A profile cannot ask for any of this itself (`ProfileSanitizer` drops routing directives).

On macOS (`OpenVpnArgs.ForMacService`) the same is done the macOS way: `--redirect-gateway def1 ipv6` with `--ifconfig-ipv6` and `--block-ipv6` as on Windows, and DNS through OpenVPN 2.7's `--dns server 0 address ...` plus its own macOS script (`distro/dns-scripts/macos-dns-updown.sh`, shipped beside openvpn as `dns-updown`), which points the primary network service's resolver at the tunnel and restores it when OpenVPN exits. Without the script the mode refuses to start rather than leak name lookups. Checked on a real Mac on 2026-12-16: exit address, routes, resolver, IPv6 refused, and everything restored on disconnect.

Not there: a kill switch for `AllTraffic` (traffic uses the normal connection while OpenVPN reconnects or is started again, and during the few seconds of a mode change), and Linux (`ITunnelPlatform.SupportsFullTunnel` is false there, the app hides the switch).

### A connection lasts until the user ends it

`TunnelEngine.RunAsync` is one connection from "Bağlan" to its end, and may run several OpenVPNs one after the other. A line that drops is OpenVPN's own business (state `RECONNECTING`, `ITunnelPlatform.TunnelDown`). When OpenVPN itself goes away after the tunnel had been up, whatever its exit code, the engine tells the platform `Interrupted()` (not `AfterStop()`), reports `Reconnecting` with the reason in `LastError`, waits (`EngineTimings.RestartDelays`: 2, 5, 10, 20, then 30 s; back to 2 once a tunnel stayed up a minute) and starts OpenVPN again, for as long as the user does not disconnect. On Windows `Interrupted` keeps ProxiFyre running with no proxy behind it, so the listed programs have no connection instead of quietly using the normal one; Linux and macOS undo and set up again as for a new connection. Two things end a connection unasked: a first attempt that fails (after `EngineTimings.ConnectLimit`, 60 s, it is killed with a message instead of leaving the app at "Bağlanıyor…"), and a failure only the user can fix (`Session.NeedsUser`: a rejected password). Then `AfterStop` runs and the listed programs are back on the normal connection. `TunnelEngineTests` runs all of this against `tests/FakeOpenVpn`, a stand-in that is a real process, since starting, outliving and killing a process is what is under test.

Name lookups (Windows, `SelectedApps`): `dns.set` / `StatusDto.DnsThroughTunnel`, kept in `ServiceStore`, makes ProxiFyre send the whole machine's DNS through the proxy (`ProxiFyreConfig`'s `dns` block); it cannot be limited to the listed programs. The switch is on the "Ayarlar" page and shown only where `StatusDto.TunnelDnsAvailable`. The config key exists in ProxiFyre 2.7.0's sample file; that lookups really go through the tunnel with it has not been checked against a real connection.

## Build and test

```sh
dotnet test tests/AloneVpn.Tests/AloneVpn.Tests.csproj   # ALONEVPN_TEST_OPENVPN=<openvpn program> adds the test against a real OpenVPN
scripts/publish-windows.ps1                       # artifacts/app-win-x64
scripts/build-setup.ps1                           # artifacts/setup/AloneVpn-Setup-<version>.exe (needs Inno Setup 6)
scripts/build-macos-pkg.sh                        # artifacts/setup/AloneVpn-Setup-<version>.pkg (on a Mac)
# Linux, as root, against artifacts/app-linux-x64/alonevpn:
tests/integration/run-service.sh <alonevpn>       # service, namespace, launching as a user
tests/integration/run-install.sh <alonevpn>       # systemd install/uninstall (real paths)
tests/integration/run.sh <alonevpn>               # the foreground CLI
```

- `alonevpn service run --unprivileged` (Windows) runs everything except the tunnel without admin rights.
- `ALONEVPN_PIPE`, `ALONEVPN_SOCKET`, `ALONEVPN_DATA_DIR` run a test service beside an installed one. Do not start a second service on the default pipe. `ALONEVPN_DATA_DIR` is read on Linux and macOS only: on Windows `--unprivileged` always keeps its data in `%LOCALAPPDATA%\AloneVpn\dev-service`, apart from the installed service's.
- To look at the app: `ALONEVPN_APP_SNAPSHOT=<file.png>` makes it save a picture of its window after 3 s and exit; `ALONEVPN_APP_TAB=n` (the pages of the menu, 0-4: Ana sayfa, Sunucular, Ayarlar, Güncellemeler, Sorun giderme), `ALONEVPN_APP_NEWPROFILE=1`, `ALONEVPN_APP_EDITPROFILE=1` and `ALONEVPN_APP_ADDAPP=1` choose what is shown; `ALONEVPN_APP_THEME=light|dark` picks the theme; `ALONEVPN_APP_ALLTRAFFIC=1` presses "Tüm trafik" and `ALONEVPN_APP_PAUSEAPP=1` switches the last listed program off, each after a second. A snapshot does not include the title bar; `scripts/capture-window.ps1` photographs the real window. `ALONEVPN_APP_DEMO=connected|disconnected|empty|noengine|outdated|update|reconnecting` replaces the service with made-up data (`DemoControlClient`), so any state can be looked at without a VPN or admin rights. With a snapshot, `ALONEVPN_APP_PANEL=1` photographs the small panel of the icon beside the clock, `ALONEVPN_APP_TRAYNOTICE=1` the notice shown there, and `ALONEVPN_APP_TRAYICON=#rrggbb` saves the icon with a dot of that colour. `ALONEVPN_APP_PANELCHECK=<file>` (no snapshot; use it with the demo mode) opens and closes the real panel and notice as clicks would, writes what each step did to the file, and exits.
- Traffic figures (`MetricsDto` in the status) are computed only when a status request arrives: counters at most once a second, a latency probe at most every ten. Nothing runs on a timer, so a closed window costs nothing. The app and the service carry the same version; when they differ the app offers to update the service.
- On Windows, closing the window only hides the app beside the clock (`BackgroundPresence`: tray icon, menu, the one-time notice `CloseNoticeWindow`); the user can turn that off from the icon's menu. While hidden the app asks the service every 5 s instead of every second. The icon carries a dot for the state (`TrayIcons`: none, amber, green). A click on it opens `TrayPanelWindow`, a borderless window in the corner of the screen beside the clock (`TrayPlacement`; Avalonia does not say where the icon is) on the same `MainViewModel`: on/off switch, figures, mode, "AloneVpn'i aç". It closes when it loses the focus; the click that closes it also reaches the icon, so a click within 300 ms of closing is ignored. While it is open the service is asked every second. When the connection drops, comes back or ends while window and panel are closed, `TrayNoticeWindow` says so in the same corner for 8 s without taking the focus. It is a window of ours, not a Windows notification: a Windows notification that is on screen at that moment is drawn over it (seen on 2026-12-21), and it is not kept in the notification centre.
- "Connect on start" (`AppSettings.ConnectOnStart`, the "Ayarlar" page) is the app's, not the service's: once per run, at the first answer of the service, it connects to `AppSettings.LastProfileId` (the server "Bağlan" was last pressed for) if nothing is connected and nothing has to be asked. A "Bağlantıyı kes" therefore holds until the app is started again.
- Only one copy of the app runs per session (`SingleInstance`); a second start makes the first show its window. The demo mode runs under a name of its own, and a snapshot run is exempt from both, so neither disturbs an installed app that is running. Setup ends the app (`taskkill`) before replacing files, because asking it to close would only hide it.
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

**Each system is released on its own, with a version of its own** (the user's decision, 2026-12-16): Windows keeps `<Version>` in both project files and tags `v<version>`; macOS has `MacVersion` in `Directory.Build.targets` (it overrides `<Version>` for every `-r osx-*` build) and tags `mac-v<version>`. The app looks only at its own system's tags (`UpdateCheck.TagPrefix`); versions before the split read only `v` tags and ignore `mac-v` ones.

A release is seen when: the repository is public, the tag is this system's prefix plus a version, it is not a draft or pre-release, and it carries this system's asset (`UpdateCheck.InstallerName`): `AloneVpn-Setup-<version>.exe` on Windows, `AloneVpn-Setup-<version>.pkg` on macOS. Anything else (other name, other host, no digest) is announced with a link to the release page only; the app never downloads it. To cut a release — publishing is the user's call:

- Windows: bump `<Version>` in both project files, `scripts/build-setup.ps1`, then `gh release create v<version> artifacts\setup\AloneVpn-Setup-<version>.exe`.
- macOS: bump `MacVersion`, `scripts/build-macos-pkg.sh`, then `gh release create mac-v<version> artifacts/setup/AloneVpn-Setup-<version>.pkg artifacts/setup/openvpn-*.tar.gz artifacts/setup/openssl-*.tar.gz --latest=false` (GitHub's "latest" stays the Windows release, which Windows 0.2.0 asks for). The two source archives are not optional: the package carries a GPL program, and its source must be offered from the same place.
- README's download table links each file directly (`releases/download/<tag>/<file>`): change that row with every release of that system, or it keeps pointing at the old one.

On macOS "Güncelle" (`InstallMacPackageAsync`) runs `/usr/sbin/installer -pkg <file> -target /` through `osascript ... with administrator privileges` (the system's password dialog, no Installer windows); the package's own scripts close the app, replace the service and open the new app. Not yet tried with a real release.

Release descriptions are what users read in the app, so write them for users, in Turkish, as short Markdown (headings and bullets; the app shows plain lines). **Whatever must be done on the VPN server goes under a heading starting with "Sunucu" (`## Sunucu tarafı`)**: the app shows that part in its own warning box. No such heading means "nothing to do on the server". All versions newer than the running one are shown, so each release describes only its own changes. Version 0.2.0 asks `/releases/latest` and shows a banner instead of the page; do not break what it relies on (tag, asset name, digest).

`ALONEVPN_APP_DEMO=update` shows all of this without touching the network (`ALONEVPN_APP_TAB=3` opens the page). The icon is drawn by `scripts/make-icon.ps1`.

## Third-party licences

`THIRD-PARTY-NOTICES.md` lists what the installers carry and under which licence; `licenses/` holds the texts, copied from the packages and upstream repositories. Both installers ship the folder (macOS: `AloneVpn.app/Contents/Resources/Licenses`; Windows: `{app}\licenses`, from `installer/AloneVpn.iss`, in the setup since 0.5.1; that the folder really lands there after an install has not been looked at). When a package, the .NET runtime, OpenVPN or OpenSSL is added or changes version, update the table and the texts. The Mac package carries OpenVPN (GPL 2.0) and OpenSSL (Apache 2.0); their unmodified source archives go on every Mac release (above). The Windows setup carries none of OpenVPN, the packet filter driver, ProxiFyre or the VC++ runtime: it downloads them from their publishers. The packet filter driver is free only for non-commercial use: AloneVpn is free and not sold (the user, 2026-12-16); selling it would need a commercial licence or another redirector. The project itself has no licence of its own yet (the user's decision).

## Things that were learned the hard way

- OpenVPN starts its hook scripts with an almost empty environment. On Windows there is no `ProgramData`, so standard folders do not resolve: pass every path the hook needs as an argument. On Linux assume there may be no `PATH`.
- OpenVPN on Windows rejects a hook path written with backslashes. Use forward slashes.
- OpenVPN 2.7.9 on Windows, handed a management command while it is still writing its answer to the previous one, takes the previous one a second time and never sees the new one; it may also drop the line it was writing. The stock `openvpn.exe` does it to any client that sends two commands in two writes (13 of 15 tries by script; never when both are in one write or 200 ms apart), so it is not ours and not the packet filter's. A lost `state on` left the app at "Bağlanıyor…" with a working tunnel; a lost password made OpenVPN wait forever. `ManagementClient` therefore sends one command at a time and the next only after the last line OpenVPN writes for it, repeats a command that gets no answer, and gives up after 15 tries. For the interface password the last line is not its `SUCCESS:` but the `>HOLD:` that ends the greeting: sending at `SUCCESS:` cost that `>HOLD:` line about one start in fifteen, with nothing left to repeat. Do not write to that socket past the client. `ManagementClientTests` covers this, and with `ALONEVPN_TEST_OPENVPN` set to an `openvpn` program it also runs ten rounds against the real thing (no admin rights, no server). The interface password is masked in the log (`TunnelEngine.ForLog`), because OpenVPN prints a line it takes for a command.
- The service runs OpenVPN with full privileges on a profile an unprivileged user supplied. Nothing may bypass `ProfileSanitizer`; it runs again every time a stored profile is opened.
- A `using var process` declared inside a `try` is already disposed when the `catch` runs, and `Kill` on a disposed `Process` throws `InvalidOperationException`, which our `Kill` swallows: until 0.6.0 an OpenVPN whose management interface gave up or never opened was left running. `TunnelEngine.RunOpenVpnAsync` keeps the process outside the `try` for that reason.
- Avalonia 12 renamed `SystemDecorations` to `WindowDecorations`; a borderless window is `WindowDecorations="None"`.
- A control server must survive any client behaviour (silent, vanishing, garbage). A request timeout is not a shutdown. `PipeControlServerTests` covers this.
- A successful `msiexec` does not mean the program is there: with the product on record but its files gone, or installed in another folder, it changes nothing and reports success (or 1638). The Windows setup therefore checks for `openvpn.exe` itself afterwards (`InstallOpenVpn` in `installer/AloneVpn.iss`) and says so when it is still missing.
- WinDivert is deliberately not used: Windows Defender deletes its release archive.
- macOS `pf`: `route-to` for a group's traffic does not get `nat` applied, and `keep state (if-bound)` on such a rule panicked the kernel (macOS 27). See the macOS section.
- Avalonia 12 loads `libICE`/`libSM` unconditionally on X11 (`EnableSessionManagement` does not prevent it).
- In the integration scripts, a command that is expected to fail must not sit in a pipeline under `set -o pipefail`; capture its output with `|| true` first.
- Scripts that Linux runs must keep Unix line endings; `.gitattributes` pins `*.sh` and `*.py`. A script checked out with CRLF on Windows fails in WSL with a misleading error (the stand-in OpenVPN once "had no version").
- Never commit a real server address, home IP or user name; tests use documentation ranges (203.0.113.0/24, 10.x).

## What needs the person at the keyboard

Anything requiring administrator rights (installing or updating the service, drivers) and anything requiring the VPN password. Real connection tests therefore go through the app with the user present.

## macOS

Runs on a real Mac (Apple Silicon, macOS 27) against the user's server since 2026-12-16: the installer package, the launchd daemon, the Unix socket and `LOCAL_PEERCRED`, the tunnel beside the normal connection, the SOCKS5 proxy (`IP_BOUND_IF` plus a default route scoped to the device), stored credentials, the app, and "Tüm trafik" (above), which is the default on macOS (`ServiceStore`'s `defaultMode`: a new install carries everything until the user chooses). Not yet tried: the in-app update with a real release, the app's own "install the service" button (`osascript`), a download that carries the quarantine flag, an Intel Mac.

### The installer (`scripts/build-macos-pkg.sh`, `installer/macos`)

The counterpart of the Inno Setup program: `AloneVpn-Setup-<version>.pkg`, a product archive with one component that puts `AloneVpn.app` into `/Applications`. The bundle carries the app (`Contents/MacOS/AloneVpnApp`, the bundle's executable), the service `alonevpn` and `openvpn` beside it, and OpenVPN's DNS script as a resource (`Contents/Resources/dns-updown`: a script in `MacOS` would need a signature kept in extended attributes, which a package does not carry). `preinstall` closes the app; `postinstall` runs the bundle's `alonevpn service install`, which copies the service, openvpn and the script to root-owned `/usr/local/lib/alonevpn`, writes `/Library/LaunchDaemons/com.alonevpn.service.plist` and bootstraps it (retrying while launchd still tears the old job down), then opens the app as the console user. Data in `/var/db/alonevpn` stays.

- The component is marked not relocatable, and the build folder's copy of the bundle is deleted: otherwise Installer installs an update into any other copy of the app it finds by bundle id.
- Signing is ad-hoc (every program in `MacOS` first, then the bundle). Without a Developer ID a downloaded package is blocked once (System Settings → Privacy & Security → "Open Anyway"); a Developer ID Installer certificate and notarization would remove that.
- Files created from this session's tools carry `com.apple.provenance`, so `pkgbuild` stores `._` files and prints "write: Permission denied"; Installer merges them back into attributes and the installed bundle verifies (`codesign --verify --deep --strict`).
- The icon is the Windows `.ico` at 256 px, scaled up for the larger sizes; a proper 1024 px drawing is still to do.
- No uninstaller: README gives the commands.

AloneVpn carries its own openvpn on macOS: `scripts/build-openvpn-macos.sh` builds OpenSSL (static, LTS line) and OpenVPN from source with Apple's command line tools only, checked against pinned SHA-256 values, into `artifacts/openvpn-macos-arm64` (`openvpn` and `dns-updown`). The service looks for openvpn beside its own executable first (`OpenVpnBinary.Locate`); `service install` copies the program, openvpn and the script to the root-owned `/usr/local/lib/alonevpn`, since root runs all three. Compression is built as a stub only (no LZO/LZ4); no plugins. The user did not want Homebrew as a dependency: the product is to carry its own parts.

Building on the Mac itself gives ad-hoc signed binaries that start; binaries published on another system need `xattr -dr com.apple.quarantine` and `codesign -s - -f` first. For a development run without the package: publish both projects for `osx-arm64` into one folder, copy `openvpn` and `dns-updown` beside them, `sudo ./alonevpn service run` (stop the installed daemon first: one service per socket).

### Programs one by one: not with pf

The first design put a program in the tunnel by starting it under a dedicated group (`launchctl asuser` + a root helper doing `setgroups`/`setgid`/`setuid`/`execve`) and routing that group with `pf` (`route-to utunN ... group <gid>`, `nat on utunN`). On the real Mac:

- launching worked (the program got the group as its effective gid), and `pf` did route the group's packets to the utun device;
- but `nat on utunN` was not applied after `route-to`: the packets entered the tunnel with the LAN source address and the server dropped them;
- adding `keep state (if-bound)` to force the translation **panicked the kernel** within seconds (Kernel tag check fault, in the tunnelled process) and rebooted the user's Mac.

That code was removed (it is in git history). Do not bring `pf` routing back, and do not experiment with `pf` on the user's machine. The way left for per-program tunnelling is a Network Extension (`NETransparentProxyProvider`, Swift, Xcode) that hands the chosen programs' flows to the existing SOCKS5 proxy, the same shape as ProxiFyre on Windows. It needs a paid Apple Developer account, a system extension the user approves once, and notarization: the user's decision.

Known gaps: DNS of programs using the proxy goes through the system resolver unless they resolve through SOCKS5 (`socks5h`); passwords are protected only by the root-only data directory `/var/db/alonevpn` (Keychain would be the proper place); if the service is killed hard while "Tüm trafik" is on, the resolver stays pointed at 1.1.1.1 until the network changes or the Mac restarts; no integration test.
