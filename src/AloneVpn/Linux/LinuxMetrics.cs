using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AloneVpn.Service;

namespace AloneVpn.Linux;

/// <summary>
/// Reads the tunnel's counters and delay on Linux, where the device lives in
/// another network namespace and so has to be asked through `ip`.
/// </summary>
internal static partial class LinuxMetrics
{
    public static TunnelCounters? ReadCounters(string ns, string device)
    {
        var result = Sys.Capture(["ip", "-n", ns, "-s", "-j", "link", "show", "dev", device]);
        return result.ExitCode == 0 ? ParseLinkStatistics(result.Stdout) : null;
    }

    /// <summary>One ping from inside the namespace; null when ping is missing or nothing answered.</summary>
    public static double? Ping(string ns)
    {
        try
        {
            var result = Sys.Capture(["ip", "netns", "exec", ns, "ping", "-n", "-c", "1", "-W", "2", "1.1.1.1"]);
            return result.ExitCode == 0 ? ParsePingTime(result.Stdout) : null;
        }
        catch (UserError)
        {
            return null;
        }
    }

    /// <summary>Counters from `ip -s -j link show`: [{ "stats64": { "rx": { "bytes", "packets" }, "tx": { ... } } }].</summary>
    internal static TunnelCounters? ParseLinkStatistics(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
                return null;
            var link = document.RootElement[0];
            if (!link.TryGetProperty("stats64", out var statistics) && !link.TryGetProperty("stats", out statistics))
                return null;

            var received = statistics.GetProperty("rx");
            var sent = statistics.GetProperty("tx");
            return new TunnelCounters(
                received.GetProperty("bytes").GetInt64(), sent.GetProperty("bytes").GetInt64(),
                received.GetProperty("packets").GetInt64(), sent.GetProperty("packets").GetInt64());
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException)
        {
            return null;
        }
    }

    /// <summary>The round trip from ping's "... time=12.3 ms" line.</summary>
    internal static double? ParsePingTime(string output)
    {
        var match = PingTime().Match(output);
        return match.Success
               && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var time)
            ? time
            : null;
    }

    [GeneratedRegex(@"time[=<]([0-9.]+)\s*ms")]
    private static partial Regex PingTime();
}
