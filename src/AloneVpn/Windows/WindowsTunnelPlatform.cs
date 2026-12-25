using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.Net;
using AloneVpn.OpenVpn;
using AloneVpn.Service;
using AloneVpn.Socks;

namespace AloneVpn.Windows;

/// <summary>
/// Windows cannot bind a program to a network interface, so the tunnel is
/// reached through a SOCKS5 proxy bound to the tunnel address, and ProxiFyre
/// redirects the chosen programs' traffic into that proxy.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTunnelPlatform(ServiceStore store, LogBuffer log, WindowsConfig settings) : ITunnelPlatform
{
    private readonly Lock _gate = new();
    private SocksServer? _socks;
    private bool _redirecting;
    private string? _tunnelAddress;
    private NetworkInterface? _tunnelDevice;

    /// <summary>The running OpenVPN carries the whole machine, so nothing needs redirecting.</summary>
    private bool _fullTunnel;

    public int SocksPort => settings.SocksPort;
    public bool RedirectorInstalled => ProxiFyreService.InstallDirectory() is not null;
    public bool RedirectorActive => _redirecting;
    public bool LaunchesApps => false;
    public bool SupportsFullTunnel => true;
    public bool SupportsTunnelDns => true;

    public void CheckReady()
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            probe.Bind(new IPEndPoint(IPAddress.Loopback, settings.SocksPort));
        }
        catch (SocketException)
        {
            throw new UserError($"127.0.0.1:{settings.SocksPort} portu başka bir program tarafından kullanılıyor.");
        }
    }

    public void BeforeStart()
    {
    }

    public List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode)
    {
        FullTunnel? fullTunnel = null;
        if (mode == TunnelMode.AllTraffic)
        {
            // IPv6 can only be refused at the tunnel adapter if the adapter speaks it.
            var blockIpv6 = AdapterHasIpv6(settings.Adapter);
            if (!blockIpv6)
                log.Add("Tünel bağdaştırıcısında IPv6 kapalı: IPv6 trafiği engellenemiyor, normal bağlantıdan gidebilir");
            // The tunnel carries IPv4 only, so only IPv4 name servers can be reached through it.
            var dns = TunnelDns().Where(IpText.IsV4).ToList();
            fullTunnel = new FullTunnel(dns.Count > 0 ? dns : TunnelInfo.BuiltInDns, blockIpv6);
        }

        lock (_gate)
            _fullTunnel = fullTunnel is not null;
        return OpenVpnArgs.ForWindowsService(
            configPath, settings.Adapter, settings.RouteMetric, managementPort, secretPath, fullTunnel);
    }

    private IReadOnlyList<string> TunnelDns() => settings.Dns.Count > 0 ? settings.Dns : TunnelInfo.BuiltInDns;

    /// <summary>False only when the adapter is known to have IPv6 switched off; an adapter we cannot find is OpenVPN's to report.</summary>
    private static bool AdapterHasIpv6(string adapter)
    {
        try
        {
            var device = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.Name.Equals(adapter, StringComparison.OrdinalIgnoreCase));
            return device is null || device.Supports(NetworkInterfaceComponent.IPv6);
        }
        catch (NetworkInformationException)
        {
            return true;
        }
    }

    public void TunnelUp(string address)
    {
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
            _tunnelAddress = address;
            _tunnelDevice = null;
            try
            {
                var servers = TunnelDns();
                var socks = new SocksServer(new SocksOptions(
                    new IPEndPoint(IPAddress.Loopback, settings.SocksPort),
                    IPAddress.Parse(address),
                    servers.Select(s => new IPEndPoint(IPAddress.Parse(s), 53)).ToList()));
                socks.Start();
                _socks = socks;
            }
            catch (SocketException e)
            {
                throw new UserError($"SOCKS5 proxy başlatılamadı: {e.Message}");
            }
        }

        log.Add($"Tünel hazır ({address}); SOCKS5 proxy 127.0.0.1:{settings.SocksPort}");
        ApplyRedirector();
    }

    public void TunnelDown()
    {
        // Without the proxy the redirected programs lose their connection instead of
        // falling back to the normal one; the redirector itself keeps running.
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
            _tunnelAddress = null;
            _tunnelDevice = null;
        }
    }

    public void Interrupted()
    {
        // As when the tunnel drops: no proxy, and the redirector stays. The listed programs
        // have no connection until OpenVPN is back, instead of quietly using the normal one.
        TunnelDown();
        bool held;
        lock (_gate)
            held = _redirecting;
        log.Add(held
            ? "Listedeki uygulamalar VPN geri gelene kadar bağlantısız kalır"
            : "VPN geri gelene kadar trafik normal bağlantıdan gider");
    }

    public void AfterStop()
    {
        lock (_gate)
        {
            _socks?.Dispose();
            _socks = null;
            _tunnelAddress = null;
            _tunnelDevice = null;
            if (_redirecting)
                ProxiFyreService.Stop();
            _redirecting = false;
            _fullTunnel = false;
        }
    }

    public void AppsChanged() => ApplyRedirector();

    public void Launch(CallerIdentity? caller, LaunchRequest request) =>
        throw new UserError("Windows'ta programlar ayrıca başlatılmaz; listeye eklemek yeterlidir.");

    public TunnelCounters? ReadCounters()
    {
        lock (_gate)
        {
            if (_tunnelAddress is null)
                return null;
            // Looking the adapter up is the costly part, so it is done once per tunnel.
            _tunnelDevice ??= LatencyProbe.DeviceWithAddress(_tunnelAddress);
            return _tunnelDevice is null ? null : LatencyProbe.Read(_tunnelDevice);
        }
    }

    public Task<double?> ProbeLatencyAsync(CancellationToken cancellation)
    {
        string? address;
        lock (_gate)
            address = _tunnelAddress;
        return address is null
            ? Task.FromResult<double?>(null)
            : LatencyProbe.TcpHandshakeAsync(IPAddress.Parse(address), configure: null, cancellation);
    }

    private void ApplyRedirector()
    {
        lock (_gate)
        {
            // With the whole machine in the tunnel every program is there already; redirecting
            // some of them into the proxy as well would only add a detour.
            IReadOnlyList<string> apps = _fullTunnel ? [] : store.Apps();
            var directory = ProxiFyreService.InstallDirectory();
            try
            {
                if (apps.Count == 0 || directory is null)
                {
                    if (_redirecting)
                        ProxiFyreService.Stop();
                    _redirecting = false;
                    if (_fullTunnel)
                        log.Add("Tüm trafik tünelden geçiyor; uygulama listesi bu kipte kullanılmaz");
                    else if (apps.Count > 0)
                        log.Add("ProxiFyre kurulu değil: seçili uygulamalar tünele ALINMIYOR, yalnızca SOCKS5 proxy kullanılabilir");
                    return;
                }

                var dnsServer = settings.DnsThroughTunnel || store.DnsThroughTunnel()
                    ? (settings.Dns.Count > 0 ? settings.Dns[0] : TunnelInfo.BuiltInDns[0])
                    : null;
                ProxiFyreService.Apply(directory, ProxiFyreConfig.Build(apps, settings.SocksPort, dnsServer));
                _redirecting = true;
                log.Add($"Tünele alınan uygulamalar: {string.Join(", ", apps)}");
            }
            catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException)
            {
                _redirecting = false;
                log.Add($"Uygulama yönlendirme başlatılamadı: {e.Message}");
            }
        }
    }
}
