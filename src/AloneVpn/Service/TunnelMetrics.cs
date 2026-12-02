using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>
/// Traffic and quality figures for the tunnel, computed only when somebody
/// asks. Nothing here runs on a timer: a counter sample is taken when a
/// status request arrives and the last one is more than a second old, and a
/// latency probe is started when the last one is more than ten seconds old.
/// With no client watching, the service measures nothing at all.
/// </summary>
internal sealed class TunnelMetrics(ITunnelPlatform platform, Func<DateTimeOffset> now)
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);
    private const int ProbeWindow = 10;
    private const int ProbesNeededForLoss = 3;

    private readonly Lock _gate = new();

    // Counters as last read, and what had been counted before the device's own counters last restarted.
    private TunnelCounters? _last;
    private TunnelCounters _carried = new(0, 0, 0, 0);
    private TunnelCounters? _baseline;
    private DateTimeOffset _sampledAt;
    private double _downRate, _upRate;

    private readonly Queue<bool> _probes = new();
    private double? _latency;
    private DateTimeOffset? _probedAt;
    private bool _probing;
    private int _generation;

    /// <summary>Forget everything: a new tunnel starts from zero.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _last = null;
            _baseline = null;
            _carried = new TunnelCounters(0, 0, 0, 0);
            _downRate = _upRate = 0;
            _probes.Clear();
            _latency = null;
            _probedAt = null;
            _generation++; // a probe still in flight belongs to the old tunnel
        }
    }

    /// <summary>The current figures, sampling first if the last sample is stale.</summary>
    public MetricsDto? Snapshot()
    {
        var time = now();
        bool sample, probe;
        int generation;
        lock (_gate)
        {
            sample = _last is null || time - _sampledAt >= SampleInterval;
            probe = !_probing && (_probedAt is null || time - _probedAt >= ProbeInterval);
            if (probe)
                _probing = true;
            generation = _generation;
        }

        if (probe)
            _ = ProbeAsync(generation);

        // Reading counters may start a process (Linux), so it happens outside the lock.
        var counters = sample ? platform.ReadCounters() : null;

        lock (_gate)
        {
            if (counters is not null && generation == _generation)
                Record(counters, time);
            if (_last is null || _baseline is null)
                return null;

            var totals = Total(_last);
            return new MetricsDto(
                totals.BytesIn - _baseline.BytesIn,
                totals.BytesOut - _baseline.BytesOut,
                totals.PacketsIn - _baseline.PacketsIn,
                totals.PacketsOut - _baseline.PacketsOut,
                _downRate, _upRate,
                _latency,
                _probes.Count >= ProbesNeededForLoss ? 100.0 * _probes.Count(ok => !ok) / _probes.Count : null);
        }
    }

    private void Record(TunnelCounters counters, DateTimeOffset time)
    {
        if (_last is null)
        {
            // Whatever the device carried before this tunnel does not count.
            _baseline = counters;
            _last = counters;
            _sampledAt = time;
            return;
        }

        var before = Total(_last);

        // A device that was re-created counts from zero again: keep what was already counted.
        if (counters.BytesIn < _last.BytesIn || counters.BytesOut < _last.BytesOut)
            _carried = before;

        var seconds = (time - _sampledAt).TotalSeconds;
        if (seconds > 0)
        {
            var after = Add(_carried, counters);
            _downRate = Math.Max(0, (after.BytesIn - before.BytesIn) / seconds);
            _upRate = Math.Max(0, (after.BytesOut - before.BytesOut) / seconds);
        }

        _last = counters;
        _sampledAt = time;
    }

    private TunnelCounters Total(TunnelCounters counters) => Add(_carried, counters);

    private static TunnelCounters Add(TunnelCounters a, TunnelCounters b) => new(
        a.BytesIn + b.BytesIn, a.BytesOut + b.BytesOut,
        a.PacketsIn + b.PacketsIn, a.PacketsOut + b.PacketsOut);

    private async Task ProbeAsync(int generation)
    {
        double? latency = null;
        try
        {
            using var timeout = new CancellationTokenSource(ProbeTimeout);
            latency = await platform.ProbeLatencyAsync(timeout.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException
                                      or System.Net.Sockets.SocketException or UserError or InvalidOperationException)
        {
            // counts as an unanswered probe
        }

        lock (_gate)
        {
            _probing = false;
            if (generation != _generation)
                return;

            _probedAt = now();
            _probes.Enqueue(latency is not null);
            while (_probes.Count > ProbeWindow)
                _probes.Dequeue();

            // One lost probe does not make the last measurement wrong; two in a row do.
            if (latency is not null)
                _latency = latency;
            else if (_probes.Count >= 2 && _probes.TakeLast(2).All(answered => !answered))
                _latency = null;
        }
    }
}
