using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AloneVpn.Socks;

/// <summary>
/// Resolves host names by asking a DNS server through the tunnel. The
/// system resolver is deliberately not used: it would send the query over the
/// normal connection and reveal (or get a filtered answer for) the name.
/// </summary>
internal sealed class TunnelDnsResolver(
    IPAddress outboundAddress, IReadOnlyList<IPEndPoint> servers, Action<Socket>? configureOutbound = null)
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MaxCacheTime = TimeSpan.FromMinutes(5);
    private const int MaxCacheEntries = 2048;

    private readonly ConcurrentDictionary<string, (IPAddress Address, DateTime Expires)> _cache = new();

    public async Task<IPAddress?> ResolveAsync(string host, CancellationToken cancellation)
    {
        if (IPAddress.TryParse(host, out var literal))
            return literal;

        var name = host.TrimEnd('.').ToLowerInvariant();
        if (_cache.TryGetValue(name, out var cached) && cached.Expires > DateTime.UtcNow)
            return cached.Address;

        foreach (var server in servers)
        {
            var answer = await QueryAsync(server, name, cancellation);
            if (answer is null || answer.Value.Addresses.Count == 0)
                continue;

            if (_cache.Count >= MaxCacheEntries)
                _cache.Clear();
            var lifetime = TimeSpan.FromSeconds(Math.Clamp((double)answer.Value.Ttl, 10, MaxCacheTime.TotalSeconds));
            _cache[name] = (answer.Value.Addresses[0], DateTime.UtcNow + lifetime);
            return answer.Value.Addresses[0];
        }

        return null;
    }

    private async Task<(List<IPAddress> Addresses, uint Ttl)?> QueryAsync(
        IPEndPoint server, string name, CancellationToken cancellation)
    {
        if (server.AddressFamily != outboundAddress.AddressFamily)
            return null;

        var id = (ushort)RandomNumberGenerator.GetInt32(0x10000);
        var query = BuildQuery(id, name);
        if (query is null)
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            // A fresh socket per query gives every query a random source port.
            using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            configureOutbound?.Invoke(socket);
            socket.Bind(new IPEndPoint(outboundAddress, 0));
            await socket.SendToAsync(query, SocketFlags.None, server, timeout.Token);

            var buffer = new byte[4096];
            while (true)
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, server, timeout.Token);
                if (!received.RemoteEndPoint.Equals(server))
                    continue;
                var parsed = ParseResponse(buffer.AsSpan(0, received.ReceivedBytes), id);
                if (parsed is not null)
                    return parsed;
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            return null; // timeout or unreachable: try the next server
        }
    }

    /// <summary>A recursive query for the A records of <paramref name="name"/>, or null if the name is not valid.</summary>
    internal static byte[]? BuildQuery(ushort id, string name)
    {
        var ascii = name;
        if (!Ascii.IsValid(name))
        {
            try
            {
                ascii = new IdnMapping().GetAscii(name); // international names travel as "xn--..."
            }
            catch (Exception e) when (e is ArgumentException or PlatformNotSupportedException)
            {
                return null;
            }
        }

        var labels = ascii.Split('.');
        if (ascii.Length is 0 or > 253 || labels.Any(l => l.Length is 0 or > 63))
            return null;

        var message = new byte[12 + ascii.Length + 2 + 4];
        BinaryPrimitives.WriteUInt16BigEndian(message, id);
        message[2] = 0x01; // recursion desired
        message[5] = 1;    // one question

        var position = 12;
        foreach (var label in labels)
        {
            message[position++] = (byte)label.Length;
            foreach (var c in label)
                message[position++] = (byte)c;
        }

        position++; // root label
        message[position + 1] = 1; // type A
        message[position + 3] = 1; // class IN
        return message;
    }

    /// <summary>The A records of a response to query <paramref name="id"/>; null if it is not a usable answer.</summary>
    internal static (List<IPAddress> Addresses, uint Ttl)? ParseResponse(ReadOnlySpan<byte> message, ushort id)
    {
        if (message.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(message) != id)
            return null;
        var isResponse = (message[2] & 0x80) != 0;
        var responseCode = message[3] & 0x0F;
        if (!isResponse || responseCode != 0)
            return null;

        var questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);
        var answers = BinaryPrimitives.ReadUInt16BigEndian(message[6..]);
        var position = 12;

        for (var i = 0; i < questions; i++)
        {
            if (!SkipName(message, ref position) || position + 4 > message.Length)
                return null;
            position += 4;
        }

        var addresses = new List<IPAddress>();
        var ttl = uint.MaxValue;
        for (var i = 0; i < answers; i++)
        {
            if (!SkipName(message, ref position) || position + 10 > message.Length)
                return null;
            var type = BinaryPrimitives.ReadUInt16BigEndian(message[position..]);
            var recordTtl = BinaryPrimitives.ReadUInt32BigEndian(message[(position + 4)..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 8)..]);
            position += 10;
            if (position + length > message.Length)
                return null;

            if (type == 1 && length == 4)
            {
                addresses.Add(new IPAddress(message.Slice(position, 4)));
                ttl = Math.Min(ttl, recordTtl);
            }

            position += length;
        }

        return (addresses, addresses.Count == 0 ? 0 : ttl);
    }

    private static bool SkipName(ReadOnlySpan<byte> message, ref int position)
    {
        while (position < message.Length)
        {
            var length = message[position];
            if ((length & 0xC0) == 0xC0) // compression pointer ends the name
            {
                position += 2;
                return position <= message.Length;
            }

            position += 1 + length;
            if (length == 0)
                return position <= message.Length;
        }

        return false;
    }
}
