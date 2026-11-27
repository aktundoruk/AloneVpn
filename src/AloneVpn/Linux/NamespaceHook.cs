using System.Collections;
using AloneVpn.Cli;
using AloneVpn.Config;

namespace AloneVpn.Linux;

/// <summary>
/// Runs as OpenVPN's --up script (as root, in the host namespace) each time
/// the tunnel comes up. OpenVPN appends its own positional arguments; all we
/// need is in the environment.
/// </summary>
internal static class NamespaceHook
{
    public static int Up(string[] args)
    {
        var parsed = ParsedArgs.Parse(args, "ns", "dns");
        var linux = new LinuxConfig
        {
            Namespace = parsed.Options.GetValueOrDefault("ns") ?? throw new UserError("hook-up: missing --ns"),
            Dns = (parsed.Options.GetValueOrDefault("dns") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .ToList(),
        };
        linux.Validate();

        var ns = linux.Namespace;
        var paths = new LinuxPaths(ns);
        var tunnel = TunnelInfo.FromEnvironment(ReadEnvironment(), linux.Dns);

        // After a reconnect the device is already inside the namespace.
        var inRootNamespace = Sys.Succeeds(["ip", "link", "show", "dev", tunnel.Device]);
        foreach (var step in HookPlan.Build(tunnel, ns, inRootNamespace))
            Sys.Check(step);

        // Written in place: running apps see the file through a bind mount of this inode.
        Directory.CreateDirectory(paths.NetnsEtcDir);
        File.WriteAllText(paths.ResolvConf, DnsFiles.ResolvConf(tunnel.Dns));

        Directory.CreateDirectory(paths.StateDir);
        TunnelState.From(tunnel).Write(paths.StateFile);

        Console.WriteLine(
            $"alonevpn: tunnel ready in namespace '{ns}' ({tunnel.Local4}, dns {string.Join(", ", tunnel.Dns)})");
        return 0;
    }

    private static Dictionary<string, string> ReadEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry is { Key: string key, Value: string value })
                env[key] = value;
        return env;
    }
}
