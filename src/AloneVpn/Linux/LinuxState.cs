using AloneVpn.Config;
using AloneVpn.OpenVpn;

namespace AloneVpn.Linux;

/// <summary>`alonevpn status` and `alonevpn down`.</summary>
internal static class LinuxState
{
    /// <summary>Pid of the running `alonevpn up`, or null when there is none.</summary>
    public static int? LivePid(LinuxPaths paths)
    {
        try
        {
            if (!File.Exists(paths.PidFile) || !int.TryParse(File.ReadAllText(paths.PidFile).Trim(), out var pid))
                return null;

            // Guard against a stale pid file whose number now belongs to something else.
            var cmdline = $"/proc/{pid}/cmdline";
            return File.Exists(cmdline) && File.ReadAllText(cmdline).Contains("alonevpn") ? pid : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int PrintStatus(AppConfig config)
    {
        var paths = new LinuxPaths(config.Linux.Namespace);
        if (LivePid(paths) is null)
        {
            Console.WriteLine("down");
            return 3;
        }

        var state = TunnelState.TryRead(paths.StateFile);
        if (state is null)
        {
            Console.WriteLine($"connecting (namespace {paths.Namespace})");
            return 2;
        }

        var addresses = state.Address6 is null ? state.Address : $"{state.Address}, {state.Address6}";
        Console.WriteLine(
            $"connected: namespace {paths.Namespace}, dev {state.Device}, address {addresses}, " +
            $"dns {string.Join(", ", state.Dns)}, since {state.ConnectedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        return 0;
    }

    public static int Down(AppConfig config)
    {
        var paths = new LinuxPaths(config.Linux.Namespace);
        if (LivePid(paths) is not { } pid)
        {
            Console.WriteLine("not running");
            return 0;
        }

        if (!Environment.IsPrivilegedProcess)
            throw new UserError("'down' needs root: sudo alonevpn down");
        if (Posix.kill(pid, Posix.SIGTERM) != 0)
            throw new UserError($"could not signal pid {pid}");

        for (var i = 0; i < 150; i++)
        {
            if (!Directory.Exists($"/proc/{pid}"))
            {
                Console.WriteLine("stopped");
                return 0;
            }

            Thread.Sleep(100);
        }

        throw new UserError($"pid {pid} did not stop within 15 seconds");
    }
}
