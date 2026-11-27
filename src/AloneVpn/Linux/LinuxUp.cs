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
        if (string.IsNullOrWhiteSpace(config.Profile))
            throw new UserError("no profile: pass --profile <file.ovpn> or set \"profile\" in the config");

        var profile = Path.GetFullPath(config.Profile);
        if (!File.Exists(profile))
            throw new UserError($"profile not found: {profile}");

        var linux = config.Linux;
        linux.Validate();
        var ns = linux.Namespace;
        var paths = new LinuxPaths(ns);
        var openvpn = OpenVpnBinary.Locate(config.OpenVpnPath);
        var version = OpenVpnBinary.GetVersion(openvpn);

        if (LinuxState.LivePid(paths) is { } running)
            throw new UserError($"already running (pid {running}); stop it with: sudo alonevpn down");
        if (Path.Exists(paths.NetnsMount))
        {
            Console.Error.WriteLine($"alonevpn: removing stale namespace '{ns}'");
            Sys.Check(["ip", "netns", "del", ns]);
        }

        Directory.CreateDirectory(paths.StateDir);
        File.Delete(paths.StateFile);
        File.WriteAllText(paths.PidFile, Environment.ProcessId.ToString());
        try
        {
            Sys.Check(["ip", "netns", "add", ns]);
            Sys.Check(["ip", "-n", ns, "link", "set", "dev", "lo", "up"]);

            // The files must exist before any app starts; the hook fills in the real DNS servers.
            Directory.CreateDirectory(paths.NetnsEtcDir);
            File.WriteAllText(paths.ResolvConf,
                DnsFiles.ResolvConf(linux.Dns.Count > 0 ? linux.Dns : TunnelInfo.BuiltInDns));
            if (File.Exists("/etc/nsswitch.conf"))
                File.WriteAllText(paths.NsswitchConf, DnsFiles.Nsswitch(File.ReadAllText("/etc/nsswitch.conf")));

            var self = SelfCommand.Argv();
            var hookArgs = new List<string> { "--ns", ns };
            if (linux.Dns.Count > 0)
                hookArgs.AddRange(["--dns", string.Join(',', linux.Dns)]);

            var args = OpenVpnArgs.ForLinuxNamespace(
                profile, linux.TunName, version,
                upHook: OpenVpnArgs.HookCommandLine(self, "hook-up", [.. hookArgs]),
                downHook: OpenVpnArgs.HookCommandLine(self, "hook-down"));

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
        var ns = paths.Namespace;
        if (Path.Exists(paths.NetnsMount))
        {
            var remaining = Sys.Capture(["ip", "netns", "pids", ns]).Stdout
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            var deleted = Sys.Capture(["ip", "netns", "del", ns]);
            if (deleted.ExitCode != 0)
                Console.Error.WriteLine($"alonevpn: could not remove namespace '{ns}': {deleted.Stderr.Trim()}");
            else if (remaining > 0)
                Console.Error.WriteLine(
                    $"alonevpn: {remaining} process(es) still running in the namespace now have no network");
        }

        TryDelete(paths.NetnsEtcDir);
        TryDelete(paths.StateDir);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"alonevpn: could not remove {directory}: {e.Message}");
        }
    }
}
