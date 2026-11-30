using System.Diagnostics;
using System.Runtime.InteropServices;
using AloneVpn.Config;
using AloneVpn.OpenVpn;

namespace AloneVpn.Linux;

/// <summary>
/// `alonevpn up`: creates the namespace, runs OpenVPN in the foreground and
/// removes everything again when OpenVPN exits.
/// </summary>
internal static class LinuxUp
{
    public static int Run(AppConfig config)
    {
        if (!Environment.IsPrivilegedProcess)
            throw new UserError("'up' needs root: sudo alonevpn up ...");

        var profile = config.ResolveProfile();
        var authFile = config.ResolveAuthFile();
        var linux = config.Linux;
        linux.Validate();
        var ns = linux.Namespace;
        var paths = new LinuxPaths(ns);
        var openvpn = OpenVpnBinary.Locate(config.OpenVpnPath);
        var version = OpenVpnBinary.GetVersion(openvpn);

        if (LinuxState.LivePid(paths) is { } running)
            throw new UserError($"already running (pid {running}); stop it with: sudo alonevpn down");
        Directory.CreateDirectory(paths.StateDir);
        File.Delete(paths.StateFile);
        File.WriteAllText(paths.PidFile, Environment.ProcessId.ToString());
        try
        {
            LinuxNamespace.Create(paths, linux.Dns);

            var self = SelfCommand.Argv();
            var hookArgs = new List<string> { "--ns", ns };
            if (linux.Dns.Count > 0)
                hookArgs.AddRange(["--dns", string.Join(',', linux.Dns)]);

            var args = OpenVpnArgs.ForLinuxNamespace(
                profile, linux.TunName, version,
                upHook: OpenVpnArgs.HookCommandLine(self, "hook-up", [.. hookArgs]),
                downHook: OpenVpnArgs.HookCommandLine(self, "hook-down"),
                authFile);

            return RunOpenVpn(openvpn, args, workingDirectory: Path.GetDirectoryName(profile)!);
        }
        finally
        {
            Cleanup(paths);
        }
    }

    private static int RunOpenVpn(string openvpn, List<string> args, string workingDirectory)
    {
        // stdio is inherited so OpenVPN can log and prompt for credentials directly.
        var psi = new ProcessStartInfo(openvpn) { UseShellExecute = false, WorkingDirectory = workingDirectory };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        Process? child = null;
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true; // keep running until OpenVPN is gone, so cleanup happens
            try
            {
                if (child is { HasExited: false })
                    Posix.kill(child.Id, Posix.SIGTERM);
            }
            catch (InvalidOperationException)
            {
                // the child exited in between
            }
        }

        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var onHangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);

        using (child = Sys.Start(psi))
        {
            child.WaitForExit();
            return child.ExitCode;
        }
    }

    private static void Cleanup(LinuxPaths paths)
    {
        foreach (var note in LinuxNamespace.Remove(paths))
            Console.Error.WriteLine($"alonevpn: {note}");
    }
}
