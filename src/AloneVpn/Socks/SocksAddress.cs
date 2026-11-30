using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AloneVpn.Socks;

/// <summary>The "ATYP, ADDR, PORT" field used in SOCKS5 replies and UDP datagram headers.</summary>
internal static class SocksAddress
{
    /// <summary>Writes ATYP, address and port; returns the number of bytes written.</summary>
    public static int Write(Span<byte> destination, IPEndPoint endPoint)
    {
        var isV4 = endPoint.AddressFamily == AddressFamily.InterNetwork;
        destination[0] = (byte)(isV4 ? 1 : 4);
        endPoint.Address.TryWriteBytes(destination[1..], out var length);
        BinaryPrimitives.WriteUInt16BigEndian(destination[(1 + length)..], (ushort)endPoint.Port);
        return 1 + length + 2;
    }

    /// <summary>
    /// Reads ATYP, address and port. Exactly one of <paramref name="address"/>
    /// and <paramref name="host"/> is set. Returns the bytes consumed, or 0
    /// when the field is malformed or truncated.
    /// </summary>
    public static int Read(ReadOnlySpan<byte> source, out IPAddress? address, out string? host, out int port)
    {
        address = null;
        host = null;
        port = 0;
        if (source.Length < 1)
            return 0;

        int addressLength;
        var offset = 1;
        switch (source[0])
        {
            case 1:
                addressLength = 4;
                break;
            case 4:
                addressLength = 16;
                break;
            case 3:
                if (source.Length < 2)
                    return 0;
                addressLength = source[1];
                offset = 2;
                break;
            default:
                return 0;
        }

        if (addressLength == 0 || source.Length < offset + addressLength + 2)
            return 0;

        if (source[0] == 3)
            host = Encoding.ASCII.GetString(source.Slice(offset, addressLength));
        else
            address = new IPAddress(source.Slice(offset, addressLength));
        port = BinaryPrimitives.ReadUInt16BigEndian(source[(offset + addressLength)..]);
        return offset + addressLength + 2;
    }
}
