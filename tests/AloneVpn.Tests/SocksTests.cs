using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AloneVpn.Socks;

namespace AloneVpn.Tests;

/// <summary>
/// Runs the SOCKS5 server against echo servers on loopback. The "tunnel" is
/// 127.0.0.1 here: what is checked is the protocol, and that outgoing sockets
/// are bound to the address they were told to use.
/// </summary>
public class SocksTests : IDisposable
{
    private static readonly IPAddress Loopback = IPAddress.Loopback;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var item in _owned)
            item.Dispose();
    }

    // ---- helpers -------------------------------------------------------

    /// <summary>
    /// A local IPv4 address other than 127.0.0.1. Linux and Windows answer on all
    /// of 127.0.0.0/8; macOS has only 127.0.0.1 on its loopback device, so there
    /// the address of a network interface that is up is used instead.
    /// </summary>
    private static IPAddress SecondLocalAddress()
    {
        if (!OperatingSystem.IsMacOS())
            return IPAddress.Parse("127.0.0.2");

        return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            ?? throw new InvalidOperationException("this test needs an IPv4 address besides 127.0.0.1");
    }

    private SocksServer StartSocks(IPEndPoint? dns = null, IPAddress? outbound = null)
    {
        var server = new SocksServer(new SocksOptions(
            new IPEndPoint(Loopback, 0), outbound ?? Loopback, dns is null ? [] : [dns]));
        server.Start();
        _owned.Add(server);
        return server;
    }

    /// <summary>TCP server that echoes and reports the address each client connected from.</summary>
    private (IPEndPoint EndPoint, Task<IPEndPoint> FirstClient) StartTcpEcho()
    {
        var listener = new TcpListener(Loopback, 0);
        listener.Start();
        _owned.Add(listener);
        var firstClient = new TaskCompletionSource<IPEndPoint>();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(_stop.Token);
                firstClient.TrySetResult((IPEndPoint)client.Client.RemoteEndPoint!);
                _ = Task.Run(async () =>
                {
                    using (client)
                        await client.GetStream().CopyToAsync(client.GetStream(), _stop.Token);
                });
            }
        });
        return ((IPEndPoint)listener.LocalEndpoint, firstClient.Task);
    }

    private IPEndPoint StartUdpEcho()
    {
        var socket = new UdpClient(new IPEndPoint(Loopback, 0));
        _owned.Add(socket);
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var received = await socket.ReceiveAsync(_stop.Token);
                await socket.SendAsync(received.Buffer, received.RemoteEndPoint, _stop.Token);
            }
        });
        return (IPEndPoint)socket.Client.LocalEndPoint!;
    }

    /// <summary>DNS server that answers every A query with <paramref name="answer"/>.</summary>
    private IPEndPoint StartDns(IPAddress answer)
    {
        var socket = new UdpClient(new IPEndPoint(Loopback, 0));
        _owned.Add(socket);
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var received = await socket.ReceiveAsync(_stop.Token);
                var query = received.Buffer;
                var response = new byte[query.Length + 16];
                query.CopyTo(response, 0);
                response[2] = 0x81; // response, recursion desired
                response[3] = 0x80; // recursion available, no error
                response[7] = 1;    // one answer
                var at = query.Length;
                response[at] = 0xC0; response[at + 1] = 12;     // name: pointer to the question
                response[at + 3] = 1; response[at + 5] = 1;     // type A, class IN
                response[at + 9] = 60;                          // ttl
                response[at + 11] = 4;                          // rdlength
                answer.GetAddressBytes().CopyTo(response, at + 12);
                await socket.SendAsync(response, received.RemoteEndPoint, _stop.Token);
            }
        });
        return (IPEndPoint)socket.Client.LocalEndPoint!;
    }

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        await stream.ReadExactlyAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        return buffer;
    }

    private static async Task<(TcpClient Client, NetworkStream Stream)> GreetAsync(SocksServer server)
    {
        var client = new TcpClient();
        await client.ConnectAsync(server.LocalEndPoint);
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        Assert.Equal(new byte[] { 5, 0 }, await ReadAsync(stream, 2));
        return (client, stream);
    }

    private static byte[] Request(byte command, IPEndPoint target)
    {
        var request = new byte[10];
        request[0] = 5;
        request[1] = command;
        SocksAddress.Write(request.AsSpan(3), target);
        return request;
    }

    private static byte[] DomainRequest(byte command, string host, int port)
    {
        var name = Encoding.ASCII.GetBytes(host);
        var request = new byte[7 + name.Length];
        request[0] = 5;
        request[1] = command;
        request[3] = 3;
        request[4] = (byte)name.Length;
        name.CopyTo(request, 5);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(5 + name.Length), (ushort)port);
        return request;
    }

    /// <summary>Reads a reply for an IPv4 bound address and returns (reply code, bound endpoint).</summary>
    private static async Task<(byte Code, IPEndPoint Bound)> ReadReplyAsync(NetworkStream stream)
    {
        var reply = await ReadAsync(stream, 10);
        Assert.Equal(5, reply[0]);
        Assert.Equal(1, reply[3]);
        return (reply[1], new IPEndPoint(
            new IPAddress(reply.AsSpan(4, 4)), BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(8))));
    }

    // ---- tests ---------------------------------------------------------

    [Fact]
    public async Task Connect_relays_data_both_ways()
    {
        var (echo, _) = StartTcpEcho();
        var (client, stream) = await GreetAsync(StartSocks());
        using var owned = client;

        await stream.WriteAsync(Request(1, echo));
        Assert.Equal(0, (await ReadReplyAsync(stream)).Code);

        var payload = Encoding.ASCII.GetBytes("hello through the tunnel");
        await stream.WriteAsync(payload);
        Assert.Equal(payload, await ReadAsync(stream, payload.Length));
    }

    [Fact]
    public async Task Outgoing_connection_leaves_from_the_configured_address()
    {
        // A second local address stands in for the tunnel address: the destination must see that source.
        var tunnel = SecondLocalAddress();
        var (echo, firstClient) = StartTcpEcho();
        var (client, stream) = await GreetAsync(StartSocks(outbound: tunnel));
        using var owned = client;

        await stream.WriteAsync(Request(1, echo));
        Assert.Equal(0, (await ReadReplyAsync(stream)).Code);

        Assert.Equal(tunnel, (await firstClient.WaitAsync(TimeSpan.FromSeconds(5))).Address);
    }

    [Fact]
    public async Task Host_names_are_resolved_by_the_tunnel_dns_server()
    {
        var (echo, _) = StartTcpEcho();
        var dns = StartDns(answer: Loopback);
        var (client, stream) = await GreetAsync(StartSocks(dns));
        using var owned = client;

        await stream.WriteAsync(DomainRequest(1, "echo.test", echo.Port));
        Assert.Equal(0, (await ReadReplyAsync(stream)).Code);

        await stream.WriteAsync(new byte[] { 42 });
        Assert.Equal(new byte[] { 42 }, await ReadAsync(stream, 1));
    }

    [Fact]
    public async Task Unresolvable_name_is_reported_as_host_unreachable()
    {
        var (client, stream) = await GreetAsync(StartSocks()); // no DNS server configured
        using var owned = client;

        await stream.WriteAsync(DomainRequest(1, "nowhere.test", 80));

        Assert.Equal(4, (await ReadReplyAsync(stream)).Code);
    }

    [Fact]
    public async Task Refused_connection_is_reported()
    {
        var closed = new TcpListener(Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var (client, stream) = await GreetAsync(StartSocks());
        using var owned = client;

        await stream.WriteAsync(Request(1, new IPEndPoint(Loopback, port)));

        Assert.Equal(5, (await ReadReplyAsync(stream)).Code);
    }

    [Fact]
    public async Task Ipv6_destination_is_refused_when_the_tunnel_is_ipv4_only()
    {
        var (client, stream) = await GreetAsync(StartSocks());
        using var owned = client;

        await stream.WriteAsync(Request(1, new IPEndPoint(IPAddress.IPv6Loopback, 443)).Concat(new byte[12]).ToArray()[..22]);

        Assert.Equal(8, (await ReadReplyAsync(stream)).Code);
    }

    [Fact]
    public async Task Bind_command_is_not_supported()
    {
        var (client, stream) = await GreetAsync(StartSocks());
        using var owned = client;

        await stream.WriteAsync(Request(2, new IPEndPoint(Loopback, 80)));

        Assert.Equal(7, (await ReadReplyAsync(stream)).Code);
    }

    [Fact]
    public async Task Client_without_no_auth_method_is_rejected()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(StartSocks().LocalEndPoint);
        var stream = client.GetStream();

        await stream.WriteAsync(new byte[] { 5, 1, 2 }); // offers username/password only

        Assert.Equal(new byte[] { 5, 0xFF }, await ReadAsync(stream, 2));
    }

    [Fact]
    public async Task Udp_associate_relays_datagrams_and_names_the_sender()
    {
        var echo = StartUdpEcho();
        var (client, stream) = await GreetAsync(StartSocks());
        using var owned = client;

        await stream.WriteAsync(Request(3, new IPEndPoint(IPAddress.Any, 0)));
        var (code, relay) = await ReadReplyAsync(stream);
        Assert.Equal(0, code);
        Assert.Equal(Loopback, relay.Address);

        using var udp = new UdpClient(new IPEndPoint(Loopback, 0));
        var payload = Encoding.ASCII.GetBytes("voice packet");
        var datagram = new byte[10 + payload.Length];
        SocksAddress.Write(datagram.AsSpan(3), echo);
        payload.CopyTo(datagram, 10);
        await udp.SendAsync(datagram, relay);

        var received = await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(relay, received.RemoteEndPoint);
        Assert.Equal(new byte[] { 0, 0, 0 }, received.Buffer[..3]);
        Assert.NotEqual(0, SocksAddress.Read(received.Buffer.AsSpan(3), out var from, out _, out var fromPort));
        Assert.Equal(echo, new IPEndPoint(from!, fromPort));
        Assert.Equal(payload, received.Buffer[10..]);
    }

    [Fact]
    public async Task Udp_relay_stops_when_the_control_connection_closes()
    {
        var echo = StartUdpEcho();
        var (client, stream) = await GreetAsync(StartSocks());
        await stream.WriteAsync(Request(3, new IPEndPoint(IPAddress.Any, 0)));
        var (_, relay) = await ReadReplyAsync(stream);

        client.Dispose();
        await Task.Delay(300);

        using var udp = new UdpClient(new IPEndPoint(Loopback, 0));
        var datagram = new byte[11];
        SocksAddress.Write(datagram.AsSpan(3), echo);
        await udp.SendAsync(datagram, relay);
        var answer = udp.ReceiveAsync();
        await Task.WhenAny(answer, Task.Delay(500));

        // Nothing comes back: either silence, or (on Windows) the "port closed" error.
        Assert.False(answer.IsCompletedSuccessfully);
    }

    [Fact]
    public void Listener_outside_loopback_is_refused() =>
        Assert.Throws<ArgumentException>(() => new SocksServer(
            new SocksOptions(new IPEndPoint(IPAddress.Any, 0), Loopback, [])));

    [Fact]
    public void Dns_query_and_response_round_trip()
    {
        var query = TunnelDnsResolver.BuildQuery(0x1234, "discord.com")!;

        Assert.Equal(12 + 13 + 4, query.Length);
        Assert.Equal(7, query[12]); // length of "discord"

        var response = new byte[query.Length + 16];
        query.CopyTo(response, 0);
        response[2] = 0x81; response[3] = 0x80; response[7] = 1;
        var at = query.Length;
        response[at] = 0xC0; response[at + 1] = 12;
        response[at + 3] = 1; response[at + 5] = 1; response[at + 9] = 30; response[at + 11] = 4;
        new byte[] { 162, 159, 128, 233 }.CopyTo(response, at + 12);

        var parsed = TunnelDnsResolver.ParseResponse(response, 0x1234);

        Assert.Equal([IPAddress.Parse("162.159.128.233")], parsed!.Value.Addresses);
        Assert.Equal(30u, parsed.Value.Ttl);
        Assert.Null(TunnelDnsResolver.ParseResponse(response, 0x9999));          // someone else's answer
        Assert.Null(TunnelDnsResolver.ParseResponse(response.AsSpan(0, at + 8), 0x1234)); // truncated
    }

    [Theory]
    [InlineData("")]
    [InlineData("a..b")]
    [InlineData("this-label-is-far-too-long-to-be-a-valid-dns-label-because-it-exceeds-63.com")]
    public void Invalid_names_produce_no_query(string name) =>
        Assert.Null(TunnelDnsResolver.BuildQuery(1, name));
}
