using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AloneVpn.Socks;

/// <param name="Listen">Where clients connect; loopback only, so there is no authentication.</param>
/// <param name="OutboundAddress">
/// Local address every outgoing socket is bound to. With the tunnel's address
/// here, traffic can only leave through the tunnel; when the tunnel is down
/// the address does not exist and connections fail instead of leaking.
/// </param>
/// <param name="DnsServers">Servers asked, through the tunnel, when a client sends a host name.</param>
/// <param name="ConfigureOutbound">
/// Applied to every outgoing socket before it is bound. Needed where binding
/// the address alone does not decide the route (macOS: IP_BOUND_IF).
/// </param>
internal sealed record SocksOptions(
    IPEndPoint Listen,
    IPAddress OutboundAddress,
    IReadOnlyList<IPEndPoint> DnsServers,
    Action<string>? Log = null,
    Action<Socket>? ConfigureOutbound = null);

/// <summary>
/// A SOCKS5 server (RFC 1928) supporting CONNECT and UDP ASSOCIATE.
/// </summary>
internal sealed class SocksServer : IDisposable
{
    private const byte Version = 5;
    private const byte CommandConnect = 1;
    private const byte CommandUdpAssociate = 3;
    private const byte AddressV4 = 1;
    private const byte AddressDomain = 3;
    private const byte AddressV6 = 4;

    private const byte ReplySucceeded = 0;
    private const byte ReplyGeneralFailure = 1;
    private const byte ReplyNetworkUnreachable = 3;
    private const byte ReplyHostUnreachable = 4;
    private const byte ReplyConnectionRefused = 5;
    private const byte ReplyCommandNotSupported = 7;
    private const byte ReplyAddressTypeNotSupported = 8;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly SocksOptions _options;
    private readonly TunnelDnsResolver _resolver;
    private readonly Socket _listener;
    private readonly CancellationTokenSource _stopping = new();

    public SocksServer(SocksOptions options)
    {
        if (!IPAddress.IsLoopback(options.Listen.Address))
            throw new ArgumentException("the SOCKS listener must be on a loopback address", nameof(options));

        _options = options;
        _resolver = new TunnelDnsResolver(options.OutboundAddress, options.DnsServers, options.ConfigureOutbound);
        _listener = new Socket(options.Listen.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
    }

    /// <summary>The address clients connect to (with the real port when 0 was requested).</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_listener.LocalEndPoint!;

    public void Start()
    {
        _listener.Bind(_options.Listen);
        _listener.Listen(512);
        _ = AcceptLoopAsync();
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stopping.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (_stopping.IsCancellationRequested)
                    return;
                continue;
            }

            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(Socket client)
    {
        using var owned = client;
        try
        {
            client.NoDelay = true;
            var request = await ReadRequestAsync(client);
            if (request is null)
                return;

            switch (request.Value.Command)
            {
                case CommandConnect:
                    await ConnectAsync(client, request.Value);
                    break;
                case CommandUdpAssociate:
                    await UdpAssociateAsync(client);
                    break;
                default:
                    await ReplyAsync(client, ReplyCommandNotSupported);
                    break;
            }
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException
                                      or ObjectDisposedException)
        {
            // the client or the server went away; nothing to report
        }
    }

    private readonly record struct Request(byte Command, IPAddress? Address, string? Host, int Port);

    /// <summary>Performs the greeting and reads the request. Null when the client was rejected.</summary>
    private async Task<Request?> ReadRequestAsync(Socket client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        timeout.CancelAfter(HandshakeTimeout);
        var token = timeout.Token;
        var buffer = new byte[262];

        // Greeting: VER, NMETHODS, METHODS...
        await ReadExactAsync(client, buffer.AsMemory(0, 2), token);
        if (buffer[0] != Version)
            return null;
        int methodCount = buffer[1];
        await ReadExactAsync(client, buffer.AsMemory(0, methodCount), token);
        if (!buffer.AsSpan(0, methodCount).Contains((byte)0))
        {
            await client.SendAsync(new byte[] { Version, 0xFF }, SocketFlags.None, token);
            return null;
        }

        await client.SendAsync(new byte[] { Version, 0 }, SocketFlags.None, token); // no authentication

        // Request: VER, CMD, RSV, ATYP, DST.ADDR, DST.PORT
        await ReadExactAsync(client, buffer.AsMemory(0, 4), token);
        if (buffer[0] != Version)
            return null;
        var command = buffer[1];
        IPAddress? address = null;
        string? host = null;
        switch (buffer[3])
        {
            case AddressV4:
                await ReadExactAsync(client, buffer.AsMemory(0, 4), token);
                address = new IPAddress(buffer.AsSpan(0, 4));
                break;
            case AddressV6:
                await ReadExactAsync(client, buffer.AsMemory(0, 16), token);
                address = new IPAddress(buffer.AsSpan(0, 16));
                break;
            case AddressDomain:
                await ReadExactAsync(client, buffer.AsMemory(0, 1), token);
                int length = buffer[0];
                await ReadExactAsync(client, buffer.AsMemory(0, length), token);
                host = Encoding.ASCII.GetString(buffer, 0, length);
                break;
            default:
                await ReplyAsync(client, ReplyAddressTypeNotSupported);
                return null;
        }

        await ReadExactAsync(client, buffer.AsMemory(0, 2), token);
        return new Request(command, address, host, BinaryPrimitives.ReadUInt16BigEndian(buffer));
    }

    private async Task ConnectAsync(Socket client, Request request)
    {
        var address = request.Address ?? await _resolver.ResolveAsync(request.Host!, _stopping.Token);
        if (address is null)
        {
            _options.Log?.Invoke($"connect {request.Host}:{request.Port} -> name not resolved");
            await ReplyAsync(client, ReplyHostUnreachable);
            return;
        }

        if (address.AddressFamily != _options.OutboundAddress.AddressFamily)
        {
            // e.g. an IPv6 destination while the tunnel only has IPv4: refuse, never go direct.
            await ReplyAsync(client, ReplyAddressTypeNotSupported);
            return;
        }

        using var remote = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            remote.NoDelay = true;
            _options.ConfigureOutbound?.Invoke(remote);
            remote.Bind(new IPEndPoint(_options.OutboundAddress, 0));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            timeout.CancelAfter(ConnectTimeout);
            await remote.ConnectAsync(new IPEndPoint(address, request.Port), timeout.Token);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            _options.Log?.Invoke($"connect {request.Host ?? address.ToString()}:{request.Port} -> {e.Message}");
            await ReplyAsync(client, e is SocketException s ? ReplyFor(s.SocketErrorCode) : ReplyHostUnreachable);
            return;
        }

        _options.Log?.Invoke($"connect {request.Host ?? address.ToString()}:{request.Port} -> ok");
        await ReplyAsync(client, ReplySucceeded, (IPEndPoint)remote.LocalEndPoint!);
        await Task.WhenAll(CopyAsync(client, remote), CopyAsync(remote, client));
    }

    private static byte ReplyFor(SocketError error) => error switch
    {
        SocketError.ConnectionRefused => ReplyConnectionRefused,
        SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.AddressNotAvailable
            => ReplyNetworkUnreachable,
        SocketError.HostUnreachable or SocketError.TimedOut or SocketError.HostDown => ReplyHostUnreachable,
        _ => ReplyGeneralFailure,
    };

    /// <summary>Copies one direction until it ends, then passes the end-of-stream on.</summary>
    private static async Task CopyAsync(Socket from, Socket to)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                var read = await from.ReceiveAsync(buffer, SocketFlags.None);
                if (read == 0)
                    break;
                for (var sent = 0; sent < read;)
                    sent += await to.SendAsync(buffer.AsMemory(sent, read - sent), SocketFlags.None);
            }

            to.Shutdown(SocketShutdown.Send);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // A broken direction ends the whole connection, otherwise the other half could wait forever.
            Abort(from);
            Abort(to);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void Abort(Socket socket)
    {
        try
        {
            socket.Close(0);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// UDP ASSOCIATE: the client sends datagrams, each prefixed with its
    /// destination, to a relay port we open for it. One outgoing socket serves
    /// all destinations, so the remote side sees a stable source port (which
    /// voice/RTC protocols rely on). The relay lives as long as the TCP
    /// connection that requested it.
    /// </summary>
    private async Task UdpAssociateAsync(Socket control)
    {
        var clientAddress = ((IPEndPoint)control.RemoteEndPoint!).Address;
        var family = _options.OutboundAddress.AddressFamily;

        using var clientSide = new Socket(_options.Listen.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var tunnelSide = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            IgnoreIcmpResets(clientSide);
            IgnoreIcmpResets(tunnelSide);
            clientSide.Bind(new IPEndPoint(_options.Listen.Address, 0));
            _options.ConfigureOutbound?.Invoke(tunnelSide);
            tunnelSide.Bind(new IPEndPoint(_options.OutboundAddress, 0));
        }
        catch (SocketException e)
        {
            _options.Log?.Invoke($"udp associate -> {e.Message}");
            await ReplyAsync(control, ReplyFor(e.SocketErrorCode));
            return;
        }

        _options.Log?.Invoke($"udp associate -> relay {clientSide.LocalEndPoint}");
        await ReplyAsync(control, ReplySucceeded, (IPEndPoint)clientSide.LocalEndPoint!);

        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        var relay = new UdpRelay(clientSide, tunnelSide, clientAddress, _resolver);
        var outbound = relay.ClientToTunnelAsync(closing.Token);
        var inbound = relay.TunnelToClientAsync(closing.Token);

        // The association ends when the client closes (or loses) the control connection.
        try
        {
            var scratch = new byte[64];
            while (await control.ReceiveAsync(scratch, SocketFlags.None, closing.Token) > 0)
            {
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
        }

        closing.Cancel();
        await Task.WhenAll(outbound, inbound);
    }

    /// <summary>
    /// On Windows an ICMP "port unreachable" for one datagram makes the next
    /// receive on the socket fail with a connection reset; a relay talking to
    /// many peers must not be affected by one of them.
    /// </summary>
    private static void IgnoreIcmpResets(Socket socket)
    {
        const int SioUdpConnReset = unchecked((int)0x9800000C);
        if (OperatingSystem.IsWindows())
            socket.IOControl(SioUdpConnReset, new byte[4], null);
    }

    private static async Task ReplyAsync(Socket client, byte reply, IPEndPoint? bound = null)
    {
        bound ??= new IPEndPoint(IPAddress.Any, 0);
        var message = new byte[4 + (bound.AddressFamily == AddressFamily.InterNetwork ? 4 : 16) + 2];
        message[0] = Version;
        message[1] = reply;
        var end = SocksAddress.Write(message.AsSpan(3), bound);
        await client.SendAsync(message.AsMemory(0, 3 + end), SocketFlags.None);
    }

    private static async Task ReadExactAsync(Socket socket, Memory<byte> buffer, CancellationToken cancellation)
    {
        while (buffer.Length > 0)
        {
            var read = await socket.ReceiveAsync(buffer, SocketFlags.None, cancellation);
            if (read == 0)
                throw new IOException("connection closed during the SOCKS handshake");
            buffer = buffer[read..];
        }
    }
}
