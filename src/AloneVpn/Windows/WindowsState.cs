using System.Diagnostics;
using System.Runtime.Versioning;
using AloneVpn.Config;
using AloneVpn.OpenVpn;

namespace AloneVpn.Windows;

/// <summary>`alonevpn status` and `alonevpn down` on Windows.</summary>
internal static class WindowsState
{
    /// <summary>Pid of the running `alonevpn up`, or null when there is none.</summary>
    public static int? LivePid()
    {
        try
        {
            if (!File.Exists(WindowsPaths.PidFile)
                || !int.TryParse(File.ReadAllText(WindowsPaths.PidFile).Trim(), out var pid))
                return null;

            // Guard against a stale pid file whose number now belongs to something else.
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            return name.Contains("alonevpn", StringComparison.OrdinalIgnoreCase)
                || name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? pid
                : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException
                                      or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int PrintStatus(WindowsConfig windows)
    {
        if (LivePid() is null)
        {
            Console.WriteLine("down");
            return 3;
        }

        var state = TunnelState.TryRead(WindowsPaths.StateFile);
        if (state is null)
        {
            Console.WriteLine("connecting");
            return 2;
        }

        Console.WriteLine(
            $"connected: adapter {state.Device}, address {state.Address}, " +
            $"socks5 127.0.0.1:{windows.SocksPort}, " +
            $"since {state.ConnectedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        if (windows.Apps.Count > 0)
            Console.WriteLine($"tunnelled programs: {string.Join(", ", windows.Apps)}");
        return 0;
    }

    [SupportedOSPlatform("windows")]
    public static int Down()
    {
        if (LivePid() is not { } pid)
        {
            Console.WriteLine("not running");
            return 0;
        }

        if (!Environment.IsPrivilegedProcess)
            throw new UserError("'down' needs an administrator terminal (or: sudo alonevpn down)");
        if (!EventWaitHandle.TryOpenExisting(WindowsPaths.StopEventName, out var stopRequested))
            throw new UserError($"cannot reach the running alonevpn (pid {pid})");

        using (stopRequested)
            stopRequested.Set();

        for (var i = 0; i < 150; i++)
        {
            if (LivePid() is null)
            {
                Console.WriteLine("stopped");
                return 0;
            }

            Thread.Sleep(100);
        }

        throw new UserError($"pid {pid} did not stop within 15 seconds");
    }
}
