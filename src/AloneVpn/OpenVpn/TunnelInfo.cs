using System.Net.Sockets;
using System.Text.RegularExpressions;
using AloneVpn.Net;

namespace AloneVpn.OpenVpn;

/// <summary>What OpenVPN tells its --up script about the tunnel, validated.</summary>
internal sealed partial record TunnelInfo(
    string Device,
    int Mtu,
    string Local4,
    int Prefix4,
    string? Peer4,
    string? Local6,
    int Prefix6,
    IReadOnlyList<string> Dns)
{
    /// <summary>Used when neither the config nor the VPN server names a DNS server.</summary>
    public static readonly string[] BuiltInDns = ["1.1.1.1", "1.0.0.1"];

    /// <param name="env">Environment OpenVPN passes to the hook.</param>
    /// <param name="dnsOverride">Servers from the config; when non-empty they replace pushed ones.</param>
    /// <param name="linuxDeviceName">
    /// Require a Linux interface name. On Windows the device is an adapter's
    /// display name, which may contain spaces and is never passed to a command.
    /// </param>
    public static TunnelInfo FromEnvironment(
        IReadOnlyDictionary<string, string> env, IReadOnlyList<string> dnsOverride, bool linuxDeviceName = true)
    {
        var device = env.GetValueOrDefault("dev") ?? "";
        var deviceOk = linuxDeviceName
            ? DeviceRegex().IsMatch(device)
            : device.Length is > 0 and <= 255 && !device.Any(char.IsControl);
        if (!deviceOk)
            throw new UserError($"hook: missing or invalid tunnel device name '{device}'");

        var mtu = int.TryParse(env.GetValueOrDefault("tun_mtu"), out var m) && m is >= 576 and <= 65535
            ? m
            : 1500;

        var local4 = IpText.Normalize(env.GetValueOrDefault("ifconfig_local"), AddressFamily.InterNetwork)
            ?? throw new UserError("hook: OpenVPN did not provide a valid IPv4 tunnel address (ifconfig_local)");

        // "subnet" topology gives a netmask; the older net30/p2p ones give a peer address.
        var prefix4 = 32;
        string? peer4 = null;
        if (!string.IsNullOrEmpty(env.GetValueOrDefault("ifconfig_netmask")))
            prefix4 = IpText.NetmaskToPrefix(env["ifconfig_netmask"]);
        else if (!string.IsNullOrEmpty(env.GetValueOrDefault("ifconfig_remote")))
            peer4 = IpText.Normalize(env["ifconfig_remote"], AddressFamily.InterNetwork)
                ?? throw new UserError($"hook: invalid peer address '{env["ifconfig_remote"]}'");

        string? local6 = null;
        var prefix6 = 64;
        if (!string.IsNullOrEmpty(env.GetValueOrDefault("ifconfig_ipv6_local")))
        {
            local6 = IpText.Normalize(env["ifconfig_ipv6_local"], AddressFamily.InterNetworkV6)
                ?? throw new UserError($"hook: invalid IPv6 tunnel address '{env["ifconfig_ipv6_local"]}'");
            if (int.TryParse(env.GetValueOrDefault("ifconfig_ipv6_netbits"), out var bits) && bits is >= 1 and <= 128)
                prefix6 = bits;
        }

        var dns = dnsOverride.Count > 0 ? dnsOverride.ToList() : PushedDns(env);
        if (local6 is null)
            dns = dns.Where(IpText.IsV4).ToList(); // IPv6 servers are unreachable without an IPv6 tunnel
        if (dns.Count == 0)
            dns = BuiltInDns.ToList();

        return new TunnelInfo(device, mtu, local4, prefix4, peer4, local6, prefix6, dns);
    }

    /// <summary>
    /// DNS servers pushed by the server, in push order. Classic pushes arrive
    /// as foreign_option_N="dhcp-option DNS x"; OpenVPN 2.6 "dns server" pushes
    /// arrive as dns_server_N_address_M and take priority.
    /// </summary>
    internal static List<string> PushedDns(IReadOnlyDictionary<string, string> env)
    {
        var found = new List<(int Kind, int Major, int Minor, string Address)>();
        foreach (var (key, value) in env)
        {
            var modern = DnsServerRegex().Match(key);
            if (modern.Success)
            {
                if (IpText.Normalize(value) is { } address)
                    found.Add((0, int.Parse(modern.Groups[1].Value), int.Parse(modern.Groups[2].Value), address));
                continue;
            }

            var classic = ForeignOptionRegex().Match(key);
            if (classic.Success)
            {
                var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 && parts[0] == "dhcp-option" && (parts[1] is "DNS" or "DNS6")
                    && IpText.Normalize(parts[2]) is { } address)
                    found.Add((1, int.Parse(classic.Groups[1].Value), 0, address));
            }
        }

        return found
            .OrderBy(f => f.Kind).ThenBy(f => f.Major).ThenBy(f => f.Minor)
            .Select(f => f.Address)
            .Distinct()
            .ToList();
    }

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,15}$")]
    private static partial Regex DeviceRegex();

    [GeneratedRegex(@"^foreign_option_(\d{1,4})$")]
    private static partial Regex ForeignOptionRegex();

    [GeneratedRegex(@"^dns_server_(\d{1,4})_address_(\d{1,4})$")]
    private static partial Regex DnsServerRegex();
}
