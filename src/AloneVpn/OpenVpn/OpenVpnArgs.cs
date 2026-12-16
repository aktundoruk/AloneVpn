namespace AloneVpn.OpenVpn;

/// <summary>What a tunnel that carries the whole machine needs to be told.</summary>
/// <param name="Dns">IPv4 name servers reached through the tunnel; at least one.</param>
/// <param name="BlockIpv6">
/// Refuse IPv6 instead of letting it bypass the tunnel. Only possible when the
/// tunnel adapter has IPv6 switched on.
/// </param>
internal sealed record FullTunnel(IReadOnlyList<string> Dns, bool BlockIpv6);

internal static class OpenVpnArgs
{
    /// <summary>
    /// Arguments for a tunnel that lives in a network namespace. OpenVPN opens
    /// the tun device but configures nothing itself (no address, no routes);
    /// the hook moves the device into the namespace and sets it up there.
    /// These come after --config so they win over the profile's own directives.
    /// </summary>
    public static List<string> ForLinuxNamespace(
        string profilePath, string tunName, Version openVpnVersion, string upHook, string downHook,
        string? authFile = null)
    {
        var args = new List<string>
        {
            "--config", profilePath,
            "--dev", tunName,
            "--dev-type", "tun",
            "--ifconfig-noexec",
            "--route-noexec",
            "--script-security", "2",
            "--up", upHook,
            "--up-restart",
            "--down", downHook,
        };

        // Data-channel offload uses a different kind of device that cannot be
        // handled like a plain tun. The option only exists from 2.6 on.
        if (openVpnVersion >= new Version(2, 6))
            args.Add("--disable-dco");
        AddAuthFile(args, authFile);

        return args;
    }

    /// <summary>
    /// Arguments for Windows, where the tunnel must exist without taking over
    /// the machine. --route-nopull drops everything the server pushes that
    /// would change system routing or DNS. The one route we add ourselves is a
    /// default route with a very high metric: normal traffic never picks it,
    /// but traffic sent from the tunnel's own address can only leave through it.
    /// </summary>
    public static List<string> ForWindows(
        string profilePath, string adapter, int routeMetric, string upHook, string downHook,
        string? authFile = null)
    {
        var args = new List<string>
        {
            "--config", profilePath,
            // Our own TAP adapter, never the DCO adapter of another OpenVPN install.
            "--disable-dco",
            "--dev-node", adapter,
            "--route-nopull",
            "--route", "0.0.0.0", "0.0.0.0", "vpn_gateway", routeMetric.ToString(),
            "--script-security", "2",
            "--up", upHook,
            "--up-restart",
            "--down", downHook,
        };
        AddAuthFile(args, authFile);
        return args;
    }

    /// <summary>
    /// Arguments used by the background service. Same routing as
    /// <see cref="ForWindows"/>, but OpenVPN is driven through its management
    /// interface instead of hooks and a console: it starts paused, reports
    /// state changes there, and asks there for credentials. No script runs,
    /// so the default script-security level is enough.
    /// </summary>
    /// <param name="fullTunnel">
    /// Null: only what is sent from the tunnel's address uses it. Otherwise the
    /// whole machine does, see <see cref="FullTunnel"/>.
    /// </param>
    public static List<string> ForWindowsService(
        string configPath, string adapter, int routeMetric, int managementPort, string managementPasswordFile,
        FullTunnel? fullTunnel = null)
    {
        var args = new List<string>
        {
            "--config", configPath,
            "--disable-dco",
            "--dev-node", adapter,
            // In both modes the server decides nothing about this machine's routing or DNS.
            "--route-nopull",
        };

        if (fullTunnel is null)
            args.AddRange(["--route", "0.0.0.0", "0.0.0.0", "vpn_gateway", routeMetric.ToString()]);
        else
            AddFullTunnel(args, fullTunnel);

        args.AddRange(
        [
            "--management", "127.0.0.1", managementPort.ToString(), managementPasswordFile,
            "--management-hold",
            "--management-query-passwords",
            "--auth-retry", "none", // a rejected password ends the attempt instead of retrying forever
            "--verb", "3",
        ]);
        return args;
    }

    /// <summary>
    /// The whole machine through the tunnel, the way OpenVPN itself does it
    /// (and undoes it when it exits): two half-default routes that win over
    /// the normal default route without replacing it, with a direct route to
    /// the VPN server kept. A VPN that carries everything must not leak the
    /// two things routes alone do not cover:
    /// - name lookups: the tunnel adapter gets DNS servers of its own, and
    ///   lookups through any other adapter are blocked while the tunnel is up;
    /// - IPv6: a server that carries only IPv4 would leave IPv6 traffic on the
    ///   normal connection, so IPv6 is routed into the tunnel adapter and
    ///   refused there. Programs then fall back to IPv4, which is tunnelled.
    /// </summary>
    private static void AddFullTunnel(List<string> args, FullTunnel fullTunnel)
    {
        args.Add("--redirect-gateway");
        args.Add("def1");
        if (fullTunnel.BlockIpv6)
            args.Add("ipv6");

        foreach (var server in fullTunnel.Dns)
            args.AddRange(["--dhcp-option", "DNS", server]);
        args.Add("--block-outside-dns");

        if (fullTunnel.BlockIpv6)
        {
            // The adapter needs an IPv6 address for the routes to exist; this one is from the
            // private range and is replaced if the server assigns one. Nothing is sent from it.
            args.AddRange(["--ifconfig-ipv6", "fd15:53b6:dead::2/64", "fd15:53b6:dead::1", "--block-ipv6"]);
        }
    }

    /// <summary>
    /// Arguments used by the background service on Linux: the namespace setup
    /// of <see cref="ForLinuxNamespace"/> (which needs the --up hook to move
    /// the device), with credentials and state handled over the management
    /// interface like on Windows.
    /// </summary>
    public static List<string> ForLinuxService(
        string configPath, string tunName, Version openVpnVersion, string upHook, string downHook,
        int managementPort, string managementPasswordFile)
    {
        var args = ForLinuxNamespace(configPath, tunName, openVpnVersion, upHook, downHook);
        args.AddRange(
        [
            "--management", "127.0.0.1", managementPort.ToString(), managementPasswordFile,
            "--management-hold",
            "--management-query-passwords",
            "--auth-retry", "none",
            "--verb", "3",
        ]);
        return args;
    }

    /// <summary>
    /// Arguments used by the background service on macOS: a utun device that
    /// OpenVPN addresses itself, and nothing pushed by the server that would
    /// change routing or DNS.
    /// </summary>
    /// <param name="fullTunnel">
    /// Null: only programs tied to the device (the SOCKS5 proxy) use it, and
    /// nothing runs. Otherwise the whole machine does; see <see cref="FullTunnel"/>.
    /// </param>
    /// <param name="dnsUpdown">
    /// OpenVPN's own macOS DNS script (scripts/build-openvpn-macos.sh puts it
    /// beside openvpn). It points the system's resolver at the tunnel's name
    /// servers and puts the previous ones back when OpenVPN exits. Required
    /// with <paramref name="fullTunnel"/>: without it, every name lookup would
    /// leave through the normal connection.
    /// </param>
    public static List<string> ForMacService(
        string configPath, int managementPort, string managementPasswordFile,
        FullTunnel? fullTunnel = null, string? dnsUpdown = null)
    {
        var args = new List<string>
        {
            "--config", configPath,
            "--dev", "utun",
            "--dev-type", "tun",
            // In both modes the server decides nothing about this machine's routing or DNS.
            "--route-nopull",
        };

        if (fullTunnel is null)
        {
            args.AddRange(["--dns-updown", "disable"]);
        }
        else
        {
            if (string.IsNullOrEmpty(dnsUpdown))
                throw new UserError("Tüm trafik kipi için gereken DNS betiği bulunamadı.");

            args.AddRange(["--redirect-gateway", "def1"]);
            if (fullTunnel.BlockIpv6)
            {
                // As on Windows: IPv6 is routed into the device and refused there, so
                // programs fall back to IPv4, which is tunnelled. The address is private
                // and replaced if the server assigns one; nothing is sent from it.
                args.Add("ipv6");
                args.AddRange(["--ifconfig-ipv6", "fd15:53b6:dead::2/64", "fd15:53b6:dead::1", "--block-ipv6"]);
            }

            args.AddRange(["--dns", "server", "0", "address", .. fullTunnel.Dns]);
            args.AddRange(["--script-security", "2", "--dns-updown", dnsUpdown]);
        }

        args.AddRange(
        [
            "--management", "127.0.0.1", managementPort.ToString(), managementPasswordFile,
            "--management-hold",
            "--management-query-passwords",
            "--auth-retry", "none",
            "--verb", "3",
        ]);
        return args;
    }

    private static void AddAuthFile(List<string> args, string? authFile)
    {
        if (authFile is not null)
            args.AddRange(["--auth-user-pass", authFile]);
    }

    /// <summary>
    /// Builds the single string OpenVPN expects for --up/--down: a command line
    /// it splits on spaces, with double quotes and backslash escapes.
    /// </summary>
    public static string HookCommandLine(IEnumerable<string> selfArgv, string verb, params string[] extra) =>
        HookCommandLine(selfArgv, verb, extra, OperatingSystem.IsWindows());

    internal static string HookCommandLine(
        IEnumerable<string> selfArgv, string verb, IEnumerable<string> extra, bool windowsPaths)
    {
        // OpenVPN on Windows rejects a script path written with backslashes
        // ("Options error: --up script fails", errno 123); forward slashes work,
        // and Windows accepts them in every path we pass along.
        var words = selfArgv.Append(verb).Concat(extra);
        if (windowsPaths)
            words = words.Select(word => word.Replace('\\', '/'));
        return string.Join(' ', words.Select(HookWord));
    }

    private static string HookWord(string value)
    {
        var plain = value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "_.,:/=+-".Contains(c));
        return plain ? value : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
