using System.Net;
using System.Net.Sockets;
using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;
using AloneVpn.Service;
using AloneVpn.Socks;

namespace AloneVpn.Mac;

/// <summary>
/// macOS has neither network namespaces (Linux) nor a ready-made per-program
/// redirector (Windows). This uses what the system itself offers:
///
///  - OpenVPN brings up a utun device without touching the routing table.
///  - A program is "in the tunnel" when it runs with a dedicated group; the
///    packet filter routes that group's traffic to the utun device.
///    Programs are therefore started from here, like on Linux.
///  - A SOCKS5 proxy bound to the tunnel device is offered as well, for
///    programs that have a proxy setting.
///
/// NOT YET RUN ON A MAC. Whether pf really applies "group" and "route-to" to
/// locally generated traffic is the open question; see CLAUDE.md.
/// </summary>
internal sealed class MacTunnelPlatform(LogBuffer log, int socksPort, string runDirectory) : ITunnelPlatform
{
    private const int IpProtoIp = 0;
    private const int IpBoundIf = 25;

    private readonly Lock _gate = new();
    private SocksServer? _socks;
    private string? _device;
    private string? _pfToken;
    private bool _pfActive;
    private MacLauncher? _launcher;
    private string? _address;
    private int _deviceIndex;
    private System.Net.NetworkInformation.NetworkInterface? _counterDevice;

    public int SocksPort => socksPort;
    public bool RedirectorInstalled => true; // pf is part of the system
    public bool RedirectorActive => _pfActive;
    public bool LaunchesApps => true;
    public bool SupportsFullTunnel => false;

    public void CheckReady()
    {
        if (!Environment.IsPrivilegedProcess)
            throw new UserError("Servis root olarak çalışmıyor; tünel açılamaz.");
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            probe.Bind(new IPEndPoint(IPAddress.Loopback, socksPort));
        }
        catch (SocketException)
        {
            throw new UserError($"127.0.0.1:{socksPort} portu başka bir program tarafından kullanılıyor.");
        }
    }

    public void BeforeStart()
    {
    }

    public List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode) =>
        OpenVpnArgs.ForMacService(configPath, managementPort, secretPath);

    public void TunnelUp(string address)
    {
        var tunnel = FindTunnel(address)
            ?? throw new UserError($"Tünel aygıtı bulunamadı ({address}).");

        lock (_gate)
        {
            _device = tunnel.Name;
            _address = address;
            _deviceIndex = tunnel.Index;
            _counterDevice = null;
            var route = MacNetwork.AddScopedDefaultRoute(tunnel.Name);
            if (route.ExitCode != 0)
                log.Add($"Tünele özel rota eklenemedi: {(route.Stderr + route.Stdout).Trim()}");

            StartSocks(address, tunnel.Index);

            try
            {
                var groupId = MacNetwork.EnsureTunnelGroup();
                _launcher = new MacLauncher(groupId);
                _pfToken = MacNetwork.ApplyPf(
                    MacPf.Rules(tunnel.Name, address, groupId), Path.Combine(runDirectory, "pf.rules"));
                _pfActive = true;
            }
            catch (UserError e)
            {
                // The proxy still works without it, so say so and carry on.
                _pfActive = false;
                log.Add($"Uygulama yönlendirme kurulamadı; yalnızca SOCKS5 proxy kullanılabilir: {e.Message}");
            }
        }

        log.Add($"Tünel hazır ({address}, {tunnel.Name}); SOCKS5 proxy 127.0.0.1:{socksPort}");
    }

    public void TunnelDown()
    {
        // The rules stay: they point at a device that is gone, so tunnelled
        // programs lose their connection instead of using the normal one.
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
        }
    }

    public void AfterStop()
    {
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
            if (_pfActive)
                MacNetwork.RemovePf(_pfToken);
            _pfActive = false;
            _pfToken = null;
            if (_device is not null)
                MacNetwork.RemoveScopedDefaultRoute(_device);
            _device = null;
            _address = null;
            _counterDevice = null;
        }
    }

    public TunnelCounters? ReadCounters()
    {
        lock (_gate)
        {
            if (_address is null)
                return null;
            _counterDevice ??= LatencyProbe.DeviceWithAddress(_address);
            return _counterDevice is null ? null : LatencyProbe.Read(_counterDevice);
        }
    }

    public Task<double?> ProbeLatencyAsync(CancellationToken cancellation)
    {
        string? address;
        int index;
        lock (_gate)
        {
            address = _address;
            index = _deviceIndex;
        }

        return address is null
            ? Task.FromResult<double?>(null)
            : LatencyProbe.TcpHandshakeAsync(
                IPAddress.Parse(address),
                socket => socket.SetRawSocketOption(IpProtoIp, IpBoundIf, BitConverter.GetBytes(index)),
                cancellation);
    }

    public void AppsChanged()
    {
        // The list is only a set of shortcuts here; nothing is applied to running programs.
    }

    public void Launch(CallerIdentity? caller, LaunchRequest request)
    {
        if (caller is null)
            throw new UserError("İsteği gönderen kullanıcı belirlenemedi.");
        MacLauncher launcher;
        lock (_gate)
            launcher = _pfActive && _launcher is not null
                ? _launcher
                : throw new UserError("Uygulama yönlendirme etkin değil; ayrıntı için günlüğe bakın.");

        launcher.Launch(caller, request);
        log.Add($"Tünelde başlatıldı: {request.Command[0]} (kullanıcı {caller.UserId})");
    }

    /// <summary>The device may take a moment to show its address after OpenVPN reports "connected".</summary>
    private static (string Name, int Index)? FindTunnel(string address)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (MacNetwork.InterfaceWithAddress(address) is { } found)
                return found;
            Thread.Sleep(100);
        }

        return null;
    }

    private void StartSocks(string address, int deviceIndex)
    {
        _socks?.Dispose();
        _socks = null;
        try
        {
            var servers = TunnelInfo.BuiltInDns.Select(s => new IPEndPoint(IPAddress.Parse(s), 53)).ToList();
            var socks = new SocksServer(new SocksOptions(
                new IPEndPoint(IPAddress.Loopback, socksPort),
                IPAddress.Parse(address),
                servers,
                // On macOS the source address does not choose the route; the socket
                // has to be tied to the device itself.
                ConfigureOutbound: socket =>
                    socket.SetRawSocketOption(IpProtoIp, IpBoundIf, BitConverter.GetBytes(deviceIndex))));
            socks.Start();
            _socks = socks;
        }
        catch (SocketException e)
        {
            throw new UserError($"SOCKS5 proxy başlatılamadı: {e.Message}");
        }
    }
}
