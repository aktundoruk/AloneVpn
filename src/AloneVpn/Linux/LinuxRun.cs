using AloneVpn.Config;

namespace AloneVpn.Linux;

/// <summary>`alonevpn run`: starts a program inside the VPN namespace as the calling user.</summary>
internal static class LinuxRun
{
    // sudo replaces these; the wrapped program must see the caller's values.
    private static readonly string[] RestoredVariables = ["PATH", "HOME", "USER", "LOGNAME"];
    private static readonly string[] SudoVariables = ["SUDO_USER", "SUDO_UID", "SUDO_GID", "SUDO_COMMAND"];

    public static int Run(AppConfig config, IReadOnlyList<string> command)
    {
        if (command.Count == 0)
            throw new UserError("nothing to run: alonevpn run <command> [args...]");

        var paths = new LinuxPaths(config.Linux.Namespace);
        if (!Path.Exists(paths.NetnsMount))
            throw new UserError("the tunnel is not up; start it first with: sudo alonevpn up");

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in RestoredVariables.Concat(["SUDO_UID", "SUDO_GID"]))
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
                env[name] = value;

        return Sys.RunInherited(BuildPlan(config.Linux.Namespace, Posix.geteuid(), Posix.getegid(), env, command));
    }

    /// <summary>
    /// Entering a namespace needs root, the program itself must not run as
    /// root. So: (sudo) -> ip netns exec -> setpriv back to the user -> program.
    /// </summary>
    internal static List<string> BuildPlan(
        string ns, uint euid, uint egid, IReadOnlyDictionary<string, string> env, IReadOnlyList<string> command)
    {
        var plan = new List<string>();

        if (euid != 0)
        {
            // Called by a normal user: -E keeps the desktop session variables
            // (DISPLAY, WAYLAND_DISPLAY, XDG_RUNTIME_DIR, D-Bus) across sudo.
            plan.AddRange(["sudo", "-E", "--", "ip", "netns", "exec", ns]);
            plan.AddRange(DropTo(euid, egid));
            plan.Add("env");
            foreach (var name in SudoVariables)
                plan.AddRange(["-u", name]);
            foreach (var name in RestoredVariables)
                if (env.TryGetValue(name, out var value))
                    plan.Add($"{name}={value}");
        }
        else
        {
            plan.AddRange(["ip", "netns", "exec", ns]);
            // Called through `sudo alonevpn run`: go back to the user who ran sudo.
            if (uint.TryParse(env.GetValueOrDefault("SUDO_UID"), out var uid) && uid != 0
                && uint.TryParse(env.GetValueOrDefault("SUDO_GID"), out var gid))
                plan.AddRange(DropTo(uid, gid));
        }

        plan.AddRange(command);
        return plan;
    }

    private static string[] DropTo(uint uid, uint gid) =>
        ["setpriv", $"--reuid={uid}", $"--regid={gid}", "--init-groups", "--"];
}
