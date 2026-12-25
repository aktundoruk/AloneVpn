using AloneVpn.Ipc;
using AloneVpn.Linux;
using AloneVpn.Service;

namespace AloneVpn.Tests;

public class TunnelMetricsTests
{
    /// <summary>A platform whose counters and probe answers the test sets by hand.</summary>
    private sealed class FakePlatform : ITunnelPlatform
    {
        public TunnelCounters? Counters;
        public int CounterReads;
        public int Probes;
        public Func<double?> ProbeAnswer = () => 40;

        public TunnelCounters? ReadCounters()
        {
            CounterReads++;
            return Counters;
        }

        public Task<double?> ProbeLatencyAsync(CancellationToken cancellation)
        {
            Probes++;
            return Task.FromResult(ProbeAnswer());
        }

        public int SocksPort => 0;
        public bool RedirectorInstalled => true;
        public bool RedirectorActive => false;
        public bool LaunchesApps => false;
        public bool SupportsFullTunnel => false;
        public bool SupportsTunnelDns => false;
        public void Interrupted() { }
        public void CheckReady() { }
        public void BeforeStart() { }
        public List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode) => [];
        public void TunnelUp(string address) { }
        public void TunnelDown() { }
        public void AfterStop() { }
        public void AppsChanged() { }
        public void Launch(CallerIdentity? caller, LaunchRequest request) { }
    }

    private readonly FakePlatform _platform = new() { Counters = new TunnelCounters(1_000_000, 500_000, 9000, 7000) };
    private DateTimeOffset _clock = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly TunnelMetrics _metrics;

    public TunnelMetricsTests() => _metrics = new TunnelMetrics(_platform, () => _clock);

    private MetricsDto Advance(double seconds, long bytesIn, long bytesOut, long packetsIn = 0, long packetsOut = 0)
    {
        _clock += TimeSpan.FromSeconds(seconds);
        var before = _platform.Counters!;
        _platform.Counters = new TunnelCounters(
            before.BytesIn + bytesIn, before.BytesOut + bytesOut,
            before.PacketsIn + packetsIn, before.PacketsOut + packetsOut);
        return _metrics.Snapshot()!;
    }

    [Fact]
    public void Totals_start_at_zero_whatever_the_device_had_counted_before()
    {
        var first = _metrics.Snapshot()!;

        Assert.Equal(0, first.BytesIn);
        Assert.Equal(0, first.BytesOut);
        Assert.Equal(0, first.PacketsIn);
        Assert.Equal(0, first.DownBytesPerSecond);
    }

    [Fact]
    public void Totals_and_rates_follow_the_counters()
    {
        _metrics.Snapshot();

        var after = Advance(seconds: 2, bytesIn: 400_000, bytesOut: 50_000, packetsIn: 300, packetsOut: 100);

        Assert.Equal(400_000, after.BytesIn);
        Assert.Equal(50_000, after.BytesOut);
        Assert.Equal(300, after.PacketsIn);
        Assert.Equal(100, after.PacketsOut);
        Assert.Equal(200_000, after.DownBytesPerSecond);
        Assert.Equal(25_000, after.UpBytesPerSecond);
    }

    [Fact]
    public void An_idle_tunnel_shows_no_speed_but_keeps_its_totals()
    {
        _metrics.Snapshot();
        Advance(seconds: 2, bytesIn: 400_000, bytesOut: 50_000);

        var idle = Advance(seconds: 2, bytesIn: 0, bytesOut: 0);

        Assert.Equal(0, idle.DownBytesPerSecond);
        Assert.Equal(400_000, idle.BytesIn);
    }

    [Fact]
    public void Asking_more_often_than_once_a_second_does_not_read_the_counters_again()
    {
        _metrics.Snapshot();
        var readsAfterFirst = _platform.CounterReads;

        for (var i = 0; i < 5; i++)
        {
            _clock += TimeSpan.FromMilliseconds(100);
            _metrics.Snapshot();
        }

        Assert.Equal(readsAfterFirst, _platform.CounterReads);
    }

    [Fact]
    public void Counters_that_restart_from_zero_do_not_lose_what_was_counted()
    {
        _metrics.Snapshot();
        Advance(seconds: 2, bytesIn: 400_000, bytesOut: 50_000, packetsIn: 300, packetsOut: 100);

        // The device was re-created: its counters begin again.
        _clock += TimeSpan.FromSeconds(2);
        _platform.Counters = new TunnelCounters(10_000, 2_000, 10, 5);
        var after = _metrics.Snapshot()!;

        Assert.Equal(410_000, after.BytesIn);
        Assert.Equal(52_000, after.BytesOut);
        Assert.Equal(310, after.PacketsIn);
        Assert.True(after.DownBytesPerSecond >= 0);
    }

    [Fact]
    public void A_new_tunnel_starts_from_zero_again()
    {
        _metrics.Snapshot();
        Advance(seconds: 2, bytesIn: 400_000, bytesOut: 50_000);

        _metrics.Reset();

        Assert.Equal(0, _metrics.Snapshot()!.BytesIn);
    }

    [Fact]
    public void Unreadable_counters_give_no_figures_rather_than_wrong_ones()
    {
        _platform.Counters = null;

        Assert.Null(_metrics.Snapshot());
    }

    [Fact]
    public void Packet_counts_stay_unknown_where_the_system_reports_none()
    {
        _platform.Counters = new TunnelCounters(100, 100, null, null);
        _metrics.Snapshot();
        _clock += TimeSpan.FromSeconds(2);
        _platform.Counters = new TunnelCounters(300, 200, null, null);

        var after = _metrics.Snapshot()!;

        Assert.Equal(200, after.BytesIn);
        Assert.Null(after.PacketsIn);
    }

    [Fact]
    public void Latency_is_probed_at_most_every_ten_seconds()
    {
        _metrics.Snapshot();
        Assert.Equal(1, _platform.Probes);

        for (var i = 0; i < 9; i++)
        {
            _clock += TimeSpan.FromSeconds(1);
            _metrics.Snapshot();
        }

        Assert.Equal(1, _platform.Probes);

        _clock += TimeSpan.FromSeconds(2);
        _metrics.Snapshot();
        Assert.Equal(2, _platform.Probes);
        Assert.Equal(40, _metrics.Snapshot()!.LatencyMs);
    }

    [Fact]
    public void Loss_is_the_share_of_recent_probes_without_an_answer()
    {
        var answers = new Queue<double?>([40, null, 40, 40]);
        _platform.ProbeAnswer = () => answers.Dequeue();

        for (var i = 0; i < 4; i++)
        {
            if (i > 0)
                _clock += TimeSpan.FromSeconds(11); // far enough apart for a probe each time
            _metrics.Snapshot();
        }

        var last = _metrics.Snapshot();
        Assert.Equal(4, _platform.Probes);
        Assert.Equal(25, last!.LossPercent);
        Assert.Equal(40, last.LatencyMs); // one lost probe did not erase the measurement
    }

    [Fact]
    public void Two_lost_probes_in_a_row_mean_the_delay_is_no_longer_known()
    {
        var answers = new Queue<double?>([40, null, null]);
        _platform.ProbeAnswer = () => answers.Count > 0 ? answers.Dequeue() : null;

        for (var i = 0; i < 3; i++)
        {
            _metrics.Snapshot();
            _clock += TimeSpan.FromSeconds(11);
        }

        Assert.Null(_metrics.Snapshot()!.LatencyMs);
    }

    [Fact]
    public void Loss_is_not_claimed_from_one_or_two_probes()
    {
        _metrics.Snapshot();

        Assert.Null(_metrics.Snapshot()!.LossPercent);
    }
}

public class DisplayFormatTests
{
    [Theory]
    [InlineData(0, "0 kbps")]
    [InlineData(50, "0 kbps")]          // 400 bit/s: below anything worth showing
    [InlineData(12_500, "100 kbps")]
    [InlineData(300_000, "2,4 Mbps")]   // Turkish decimal comma
    [InlineData(12_500_000, "100,0 Mbps")]
    public void Speed_is_shown_in_bits_per_second(double bytesPerSecond, string expected) =>
        Assert.Equal(expected, DisplayFormat.Speed(bytesPerSecond));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(134_217_728, "128,0 MB")]
    [InlineData(3_221_225_472, "3,00 GB")]
    public void Data_is_shown_in_the_largest_fitting_unit(long bytes, string expected) =>
        Assert.Equal(expected, DisplayFormat.Data(bytes));

    [Fact]
    public void Counts_use_turkish_thousands_separators() =>
        Assert.Equal("152.384", DisplayFormat.Count(152_384));

    [Theory]
    [InlineData(34, "34 sn")]
    [InlineData(754, "12 dk 34 sn")]
    [InlineData(3_900, "1 sa 5 dk")]
    [InlineData(90_000, "1 gün 1 sa")]
    public void Duration_is_shown_in_two_units(int seconds, string expected) =>
        Assert.Equal(expected, DisplayFormat.Duration(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(null, null, ConnectionQuality.Unknown)]
    [InlineData(40.0, null, ConnectionQuality.Excellent)]
    [InlineData(40.0, 0.0, ConnectionQuality.Excellent)]
    [InlineData(120.0, 0.0, ConnectionQuality.Good)]
    [InlineData(250.0, 0.0, ConnectionQuality.Fair)]
    [InlineData(600.0, 0.0, ConnectionQuality.Poor)]
    [InlineData(40.0, 10.0, ConnectionQuality.Fair)]   // fast but dropping packets
    [InlineData(40.0, 40.0, ConnectionQuality.Poor)]
    [InlineData(null, 50.0, ConnectionQuality.Poor)]   // nothing answers
    public void Quality_weighs_loss_above_delay(double? latency, double? loss, ConnectionQuality expected) =>
        Assert.Equal(expected, DisplayFormat.Quality(latency, loss));

    [Theory]
    [InlineData("Discord.exe", "Discord")]
    [InlineData("discord.EXE", "Discord")]
    [InlineData("itunes.exe", "Itunes")]              // not "İtunes"
    [InlineData(@"C:\Games\My Game\game.exe", "Game")]
    [InlineData("Telegram", "Telegram")]
    public void Program_names_are_shown_without_path_or_extension(string entry, string expected) =>
        Assert.Equal(expected, DisplayFormat.AppName(entry));
}

public class LinuxMetricsTests
{
    [Fact]
    public void Link_statistics_are_read_from_ip_json()
    {
        const string json =
            """
            [{"ifindex":5,"ifname":"alonetun0","flags":["POINTOPOINT","UP"],"mtu":1400,
              "stats64":{"rx":{"bytes":123456,"packets":321,"errors":0,"dropped":0},
                         "tx":{"bytes":65432,"packets":210,"errors":0,"dropped":0}}}]
            """;

        Assert.Equal(new TunnelCounters(123456, 65432, 321, 210), LinuxMetrics.ParseLinkStatistics(json));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""[{"ifname":"alonetun0"}]""")]
    [InlineData("Device \"alonetun0\" does not exist.")]
    public void Unusable_ip_output_gives_no_counters(string output) =>
        Assert.Null(LinuxMetrics.ParseLinkStatistics(output));

    [Theory]
    [InlineData("64 bytes from 1.1.1.1: icmp_seq=1 ttl=57 time=12.3 ms", 12.3)]
    [InlineData("64 bytes from 1.1.1.1: icmp_seq=1 ttl=57 time=148 ms", 148.0)]
    [InlineData("64 bytes from 1.1.1.1: icmp_seq=1 ttl=57 time<1 ms", 1.0)]
    public void Ping_time_is_read_from_its_reply_line(string output, double expected) =>
        Assert.Equal(expected, LinuxMetrics.ParsePingTime(output));

    [Fact]
    public void No_reply_means_no_ping_time() =>
        Assert.Null(LinuxMetrics.ParsePingTime("1 packets transmitted, 0 received, 100% packet loss, time 0ms"));
}
