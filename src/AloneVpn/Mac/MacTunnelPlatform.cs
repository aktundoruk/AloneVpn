using System.Net;
using System.Net.Sockets;
using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;
using AloneVpn.Service;
using AloneVpn.Socks;

namespace AloneVpn.Mac;

/// <summary>
/// macOS. OpenVPN brings up a utun device without touching the routing table
/// (<see cref="TunnelMode.SelectedApps"/>), and a SOCKS5 proxy tied to that
/// device serves programs that have a proxy setting. In
/// <see cref="TunnelMode.AllTraffic"/> OpenVPN routes the whole machine and
/// OpenVPN's own DNS script points the resolver at the tunnel.
///
/// Programs cannot be put into the tunnel one by one here (yet). The first
/// design routed a dedicated group's traffic with pf: on macOS 27 pf routed it
/// but did not translate its address, and the rule that would have forced the
/// translation panicked the kernel. Do not bring pf back; see CLAUDE.md.
/// </summary>
internal sealed class MacTunnelPlatform(LogBuffer log, int socksPort) : ITunnelPlatform
{
    private const int IpProtoIp = 0;
    private const int IpBoundIf = 25;

    private readonly Lock _gate = new();
    private SocksServer? _socks;
    private string? _device;
    private bool _fullTunnel;
    private string? _address;
    private int _deviceIndex;
    private System.Net.NetworkInformation.NetworkInterface? _counterDevice;

    public int SocksPort => socksPort;
    public bool RedirectorInstalled => true; // nothing to install; see the class description
    public bool RedirectorActive => false;
    public bool LaunchesApps => false;
    public bool SupportsFullTunnel => true;
    public bool SupportsTunnelDns => false;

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
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode)
    {
        FullTunnel? fullTunnel = null;
        string? dnsUpdown = null;
        if (mode == TunnelMode.AllTraffic)
        {
            // utun always speaks IPv6, so it can always be refused there.
            fullTunnel = new FullTunnel(TunnelInfo.BuiltInDns, BlockIpv6: true);
            // The script goes with the openvpn we carry; root runs it, so it must be the copy beside it.
            dnsUpdown = Path.Combine(Path.GetDirectoryName(openvpnPath) ?? "/", DnsUpdownScript);
            if (!File.Exists(dnsUpdown))
                throw new UserError($"Tüm trafik kipi için gereken DNS betiği bulunamadı: {dnsUpdown}");
        }

        lock (_gate)
            _fullTunnel = fullTunnel is not null;
        return OpenVpnArgs.ForMacService(configPath, managementPort, secretPath, fullTunnel, dnsUpdown);
    }

    /// <summary>OpenVPN's distro/dns-scripts/macos-dns-updown.sh, as scripts/build-openvpn-macos.sh names it.</summary>
    public const string DnsUpdownScript = "dns-updown";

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
        }

        bool fullTunnel;
        lock (_gate)
            fullTunnel = _fullTunnel;
        log.Add(fullTunnel
            ? $"Tünel hazır ({address}, {tunnel.Name}); bu Mac'in bütün trafiği VPN'den geçiyor"
            : $"Tünel hazır ({address}, {tunnel.Name}); SOCKS5 proxy 127.0.0.1:{socksPort}");
    }

    public void TunnelDown()
    {
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
        }
    }

    /// <summary>Everything is undone and set up again, exactly as for a new connection.</summary>
    public void Interrupted() => AfterStop();

    public void AfterStop()
    {
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
            _fullTunnel = false;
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

    public void Launch(CallerIdentity? caller, LaunchRequest request) =>
        throw new UserError(
            "Bu Mac'te programlar tek tek tünele alınamıyor. Bütün trafiği VPN'den geçirmek için \"Tüm trafik\" kipini açın.");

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
