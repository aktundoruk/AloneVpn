namespace AloneVpn.OpenVpn;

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
    public static List<string> ForWindowsService(
        string configPath, string adapter, int routeMetric, int managementPort, string managementPasswordFile) =>
    [
        "--config", configPath,
        "--disable-dco",
        "--dev-node", adapter,
        "--route-nopull",
        "--route", "0.0.0.0", "0.0.0.0", "vpn_gateway", routeMetric.ToString(),
        "--management", "127.0.0.1", managementPort.ToString(), managementPasswordFile,
        "--management-hold",
        "--management-query-passwords",
        "--auth-retry", "none", // a rejected password ends the attempt instead of retrying forever
        "--verb", "3",
    ];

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
    /// change routing or DNS. No hook is needed.
    /// </summary>
    public static List<string> ForMacService(string configPath, int managementPort, string managementPasswordFile) =>
    [
        "--config", configPath,
        "--dev", "utun",
        "--dev-type", "tun",
        "--route-nopull",
        "--management", "127.0.0.1", managementPort.ToString(), managementPasswordFile,
        "--management-hold",
        "--management-query-passwords",
        "--auth-retry", "none",
        "--verb", "3",
    ];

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
