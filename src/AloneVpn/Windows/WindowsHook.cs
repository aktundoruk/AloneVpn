using AloneVpn.Cli;
using AloneVpn.OpenVpn;

namespace AloneVpn.Windows;

/// <summary>
/// Runs as OpenVPN's --up / --down script. On Windows OpenVPN configures the
/// adapter itself, so the hooks only record whether the tunnel is up and with
/// which address; `alonevpn up` watches that file.
///
/// OpenVPN starts its scripts with a nearly empty environment (no
/// ProgramData, no SystemDrive), in which Windows cannot resolve its standard
/// folders. The state file's location is therefore always passed in --state
/// and never derived here.
/// </summary>
internal static class WindowsHook
{
    public static int Up(string[] args)
    {
        var stateFile = StateFile(args);
        var tunnel = TunnelInfo.FromEnvironment(HookEnvironment.Read(), [], linuxDeviceName: false);

        TunnelState.From(tunnel).Write(stateFile);

        Console.WriteLine(
            $"alonevpn: tunnel ready on adapter '{tunnel.Device}' ({tunnel.Local4}); " +
            "other traffic keeps using the normal connection");
        return 0;
    }

    public static int Down(string[] args)
    {
        File.Delete(StateFile(args));
        return 0;
    }

    private static string StateFile(string[] args)
    {
        var path = ParsedArgs.Parse(args, "state").Options.GetValueOrDefault("state");
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new UserError("hook: --state must be the full path of the state file");
        return path;
    }
}
