using System.Text.Json;
using AloneVpn.Ipc;

namespace AloneVpn.App;

/// <summary>
/// A stand-in for the service that answers with made-up data, so the window
/// can be looked at (and photographed for the README) in any state without a
/// VPN, a service or administrator rights. Selected with ALONEVPN_APP_DEMO:
///   connected     a tunnel that has been up for a while, with traffic
///   disconnected  one server, not connected
///   empty         first start: no server yet
///   noengine      one server, and OpenVPN is not on the computer
///   outdated      connected to a service of an older version
///   update        connected, and a newer version has been published
///   reconnecting  the tunnel dropped and is being built again
/// Nothing the user does in this mode reaches a real service or the network.
/// </summary>
internal sealed class DemoControlClient(string scenario) : ControlClient
{
    private readonly DateTimeOffset _since = DateTimeOffset.Now - TimeSpan.FromSeconds(754);
    private int _tick;
    private TunnelMode _mode = TunnelMode.SelectedApps;
    private bool _dnsThroughTunnel;
    private List<string> _apps = scenario == "empty" ? [] : ["Discord.exe", "Telegram.exe"];

    public override Task<JsonElement?> CallAsync(
        string method, object? parameters = null, CancellationToken cancellation = default)
    {
        if (method == Methods.SetMode && parameters is ModeRequest request)
            _mode = request.Mode;
        if (method == Methods.SetDns && parameters is DnsRequest dns)
            _dnsThroughTunnel = dns.ThroughTunnel;
        if (method == Methods.SetApps && parameters is AppsDto wanted)
            _apps = wanted.Apps.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        object answer = method switch
        {
            Methods.Status or Methods.Connect or Methods.Disconnect or Methods.Launch or Methods.SetMode
                or Methods.SetDns => Status(),
            Methods.ListProfiles or Methods.DeleteProfile or Methods.SetCredentials => Profiles(),
            Methods.GetApps or Methods.SetApps => new AppsDto(_apps),
            Methods.Log => new LogDto(3,
            [
                "21:40:02 'Ev' sunucusuna bağlanılıyor",
                "21:40:06 Tünel hazır (10.8.0.2); SOCKS5 proxy 127.0.0.1:1080",
                "21:40:08 Tünele alınan uygulamalar: Discord.exe, Telegram.exe",
            ]),
            _ => throw new ServiceErrorException("Gösterim modunda bu işlem yapılamaz."),
        };
        return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(answer, Protocol.Json));
    }

    private List<ProfileDto> Profiles() => scenario == "empty"
        ? []
        : [new ProfileDto("demo", "Ev", "vpn.ornek.com:1194", NeedsCredentials: true, HasCredentials: true, "kullanici")];

    private StatusDto Status()
    {
        var version = scenario == "outdated"
            ? "0.1.0"
            : typeof(DemoControlClient).Assembly.GetName().Version?.ToString(3) ?? "";
        if (scenario is "disconnected" or "empty" or "noengine")
            return new StatusDto(
                TunnelPhase.Disconnected, null, null, null, null, null, 1080,
                EngineInstalled: scenario != "noengine", true, false, version,
                Mode: _mode, FullTunnelAvailable: true,
                DnsThroughTunnel: _dnsThroughTunnel, TunnelDnsAvailable: true);
        if (scenario == "reconnecting")
            return new StatusDto(
                TunnelPhase.Reconnecting, "demo", "Ev", null, null,
                "OpenVPN beklenmedik şekilde kapandı; ayrıntı için günlüğe bakın.", 1080, true, true,
                RedirectorActive: _mode == TunnelMode.SelectedApps, version,
                Mode: _mode, FullTunnelAvailable: true,
                DnsThroughTunnel: _dnsThroughTunnel, TunnelDnsAvailable: true);

        _tick++;
        var metrics = scenario == "outdated"
            ? null
            : new MetricsDto(
                BytesIn: 134_217_728 + _tick * 300_000L,
                BytesOut: 14_680_064 + _tick * 38_000L,
                PacketsIn: 152_384 + _tick * 240,
                PacketsOut: 98_211 + _tick * 150,
                DownBytesPerSecond: DemoRate(_tick),
                UpBytesPerSecond: 38_000,
                LatencyMs: 48,
                LossPercent: 0);
        return new StatusDto(
            TunnelPhase.Connected, "demo", "Ev", "10.8.0.2", _since, null, 1080, true, true,
            RedirectorActive: _mode == TunnelMode.SelectedApps, version,
            LaunchesApps: false, metrics, _mode,
            FullTunnelAvailable: scenario != "outdated", // an older service knows no such switch
            DnsThroughTunnel: _dnsThroughTunnel, TunnelDnsAvailable: scenario != "outdated");
    }

    /// <summary>What the update check finds in the given scenario.</summary>
    internal static AvailableUpdate? Update(string scenario) => scenario == "update"
        ? new AvailableUpdate("9.9.0", $"https://github.com/{UpdateCheck.Repository}/releases",
            $"https://github.com/{UpdateCheck.Repository}/releases/download/v9.9.0/AloneVpn-Setup-9.9.0.exe",
            new string('0', 64), 1,
            [
                ReleaseNotes.Parse("9.9.0", """
                    ## Yenilikler
                    - Bağlantı koptuğunda kendiliğinden yeniden bağlanma
                    - Sunucu bilgilerini düzenleme
                    - Daha hızlı açılış

                    ## Düzeltmeler
                    - Uzun program adları listede artık kesilmiyor

                    ## Sunucu tarafı
                    Bu sürüm sunucuda OpenVPN 2.6 ya da üstünü ister.
                    - Sunucuda `openvpn --version` ile sürümü kontrol edin
                    - Eskiyse Access Server'ı güncelleyin
                    """),
            ])
        : null;

    /// <summary>A plausible-looking download rate that varies from second to second.</summary>
    internal static double DemoRate(int tick) =>
        300_000 + 220_000 * Math.Sin(tick / 4.0) + 90_000 * Math.Sin(tick / 1.3);
}
