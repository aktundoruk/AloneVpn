using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace AloneVpn.Net;

internal static class IpText
{
    /// <summary>
    /// Returns the canonical text of an IP address, or null when the input is
    /// not one. IPv4 must be a full dotted quad: shorthand such as "10.8" that
    /// <see cref="IPAddress.TryParse(string, out IPAddress)"/> accepts is rejected.
    /// </summary>
    public static string? Normalize(string? text, AddressFamily? family = null)
    {
        if (string.IsNullOrWhiteSpace(text) || !IPAddress.TryParse(text, out var ip))
            return null;
        if (family is not null && ip.AddressFamily != family)
            return null;
        if (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != text)
            return null;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && text.Contains('%'))
            return null;
        return ip.ToString();
    }

    public static bool IsV4(string canonical) =>
        IPAddress.Parse(canonical).AddressFamily == AddressFamily.InterNetwork;

    public static int NetmaskToPrefix(string mask)
    {
        var canonical = Normalize(mask, AddressFamily.InterNetwork)
            ?? throw new UserError($"invalid netmask '{mask}'");
        var b = IPAddress.Parse(canonical).GetAddressBytes();
        var value = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        var prefix = BitOperations.PopCount(value);
        var expected = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        if (value != expected)
            throw new UserError($"non-contiguous netmask '{mask}'");
        return prefix;
    }
}
