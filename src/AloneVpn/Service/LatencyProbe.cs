using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AloneVpn.Service;

/// <summary>Measurements shared by the platforms whose tunnel device is visible to the service itself.</summary>
internal static class LatencyProbe
{
    // Well-known hosts that answer on 443 from anywhere; the second is only tried if the first is silent.
    private static readonly IPEndPoint[] Targets =
    [
        new(IPAddress.Parse("1.1.1.1"), 443),
        new(IPAddress.Parse("8.8.8.8"), 443),
    ];

    /// <summary>
    /// The time a TCP handshake takes through the tunnel: one packet out, one
    /// back. Nothing is sent after the handshake. This measures what the
    /// user's programs experience, the path through the VPN to the internet,
    /// and needs no special rights (unlike a ping).
    /// </summary>
    /// <param name="tunnelAddress">The outgoing socket is bound to it, so the probe can only use the tunnel.</param>
    /// <param name="configure">Extra socket setup where the address alone does not choose the route.</param>
    public static async Task<double?> TcpHandshakeAsync(
        IPAddress tunnelAddress, Action<Socket>? configure, CancellationToken cancellation)
    {
        foreach (var target in Targets)
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                configure?.Invoke(socket);
                socket.Bind(new IPEndPoint(tunnelAddress, 0));

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(TimeSpan.FromSeconds(2));
                var started = Stopwatch.GetTimestamp();
                await socket.ConnectAsync(target, limit.Token);
                return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            catch (SocketException)
            {
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                // this target did not answer in time; try the next
            }
        }

        return null;
    }

    /// <summary>The device's counters, for a device that lives in the service's own network view.</summary>
    public static TunnelCounters? Read(NetworkInterface device)
    {
        try
        {
            // Unicast only: the tunnel carries nothing else worth counting, and the
            // broadcast counters do not exist on every system.
            var statistics = device.GetIPStatistics();
            return new TunnelCounters(
                statistics.BytesReceived, statistics.BytesSent,
                statistics.UnicastPacketsReceived, statistics.UnicastPacketsSent);
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public static NetworkInterface? DeviceWithAddress(string address)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(device =>
                device.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == address));
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }
}
