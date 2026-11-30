using AloneVpn.OpenVpn;

namespace AloneVpn.Linux;

/// <summary>Creates and removes the network namespace the tunnelled programs live in.</summary>
internal static class LinuxNamespace
{
    /// <summary>
    /// Creates the namespace (replacing a leftover one) with only loopback in
    /// it, and the files that give programs inside it their own DNS setup.
    /// The tunnel device arrives later, moved in by the --up hook.
    /// </summary>
    /// <param name="dns">DNS servers to start with; empty for the built-in ones. The hook overwrites them.</param>
    public static void Create(LinuxPaths paths, IReadOnlyList<string> dns)
    {
        var ns = paths.Namespace;
        if (Path.Exists(paths.NetnsMount))
            Sys.Check(["ip", "netns", "del", ns]);

        Directory.CreateDirectory(paths.StateDir);
        File.Delete(paths.StateFile);

        Sys.Check(["ip", "netns", "add", ns]);
        Sys.Check(["ip", "-n", ns, "link", "set", "dev", "lo", "up"]);

        // The files must exist before any program starts; the hook fills in the real DNS servers.
        Directory.CreateDirectory(paths.NetnsEtcDir);
        File.WriteAllText(paths.ResolvConf, DnsFiles.ResolvConf(dns.Count > 0 ? dns : TunnelInfo.BuiltInDns));
        if (File.Exists("/etc/nsswitch.conf"))
            File.WriteAllText(paths.NsswitchConf, DnsFiles.Nsswitch(File.ReadAllText("/etc/nsswitch.conf")));
    }

    /// <summary>Removes the namespace and its files; returns anything worth telling the user.</summary>
    public static List<string> Remove(LinuxPaths paths)
    {
        var notes = new List<string>();
        var ns = paths.Namespace;
        if (Path.Exists(paths.NetnsMount))
        {
            var remaining = Sys.Capture(["ip", "netns", "pids", ns]).Stdout
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            var deleted = Sys.Capture(["ip", "netns", "del", ns]);
            if (deleted.ExitCode != 0)
                notes.Add($"could not remove namespace '{ns}': {deleted.Stderr.Trim()}");
            else if (remaining > 0)
                notes.Add($"{remaining} process(es) still running in the namespace now have no network");
        }

        foreach (var directory in new[] { paths.NetnsEtcDir, paths.StateDir })
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                notes.Add($"could not remove {directory}: {e.Message}");
            }
        }

        return notes;
    }
}
