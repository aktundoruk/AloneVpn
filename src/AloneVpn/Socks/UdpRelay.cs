using System.Net;
using System.Net.Sockets;

namespace AloneVpn.Socks;

/// <summary>
/// The datagram pump of one UDP ASSOCIATE. Client datagrams carry the header
/// "RSV(2) FRAG(1) ATYP ADDR PORT" followed by the payload; datagrams going
/// back to the client get the same header naming the remote sender.
/// </summary>
internal sealed class UdpRelay(Socket clientSide, Socket tunnelSide, IPAddress clientAddress, TunnelDnsResolver resolver)
{
    private const int MaxDatagram = 65535;
    private const int MaxHeader = 3 + 1 + 16 + 2;

    // Where the client sends from; learned from its first datagram.
    private volatile IPEndPoint? _client;

    public async Task ClientToTunnelAsync(CancellationToken cancellation)
    {
        var buffer = new byte[MaxDatagram];
        var any = new IPEndPoint(clientSide.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                var received = await clientSide.ReceiveFromAsync(buffer, SocketFlags.None, any, cancellation);
                var sender = (IPEndPoint)received.RemoteEndPoint;
                if (!sender.Address.Equals(clientAddress))
                    continue; // only the client that owns the association may use it

                var datagram = buffer.AsMemory(0, received.ReceivedBytes);
                if (datagram.Length < 4 || datagram.Span[2] != 0)
                    continue; // truncated, or a fragment (not supported, as the RFC allows)

                var consumed = SocksAddress.Read(datagram.Span[3..], out var address, out var host, out var port);
                if (consumed == 0)
                    continue;
                address ??= await resolver.ResolveAsync(host!, cancellation);
                if (address is null || address.AddressFamily != tunnelSide.AddressFamily)
                    continue;

                _client = sender;
                await tunnelSide.SendToAsync(
                    datagram[(3 + consumed)..], SocketFlags.None, new IPEndPoint(address, port), cancellation);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // one undeliverable datagram must not end the association
            }
        }
    }

    public async Task TunnelToClientAsync(CancellationToken cancellation)
    {
        // The payload is received after room for the header, so it can be sent on without copying.
        var buffer = new byte[MaxHeader + MaxDatagram];
        var any = new IPEndPoint(tunnelSide.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        var header = new byte[MaxHeader];
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                var received = await tunnelSide.ReceiveFromAsync(
                    buffer.AsMemory(MaxHeader), SocketFlags.None, any, cancellation);
                var client = _client;
                if (client is null)
                    continue;

                var headerLength = 3 + SocksAddress.Write(header.AsSpan(3), (IPEndPoint)received.RemoteEndPoint);
                var start = MaxHeader - headerLength;
                header.AsSpan(0, headerLength).CopyTo(buffer.AsSpan(start));
                await clientSide.SendToAsync(
                    buffer.AsMemory(start, headerLength + received.ReceivedBytes), SocketFlags.None, client, cancellation);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
            }
        }
    }
}
