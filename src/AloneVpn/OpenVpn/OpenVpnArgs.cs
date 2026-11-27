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
        string profilePath, string tunName, Version openVpnVersion, string upHook, string downHook)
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

        return args;
    }

    /// <summary>
    /// Builds the single string OpenVPN expects for --up/--down: a command line
    /// it splits on spaces, with double quotes and backslash escapes.
    /// </summary>
    public static string HookCommandLine(IEnumerable<string> selfArgv, string verb, params string[] extra) =>
        string.Join(' ', selfArgv.Append(verb).Concat(extra).Select(Quote));

    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
