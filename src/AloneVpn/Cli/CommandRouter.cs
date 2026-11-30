using AloneVpn.Config;
using AloneVpn.Linux;
using AloneVpn.Windows;

namespace AloneVpn.Cli;

internal static class CommandRouter
{
    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var rest = args[1..];
        try
        {
            switch (args[0])
            {
                case "up":
                {
                    var parsed = ParsedArgs.Parse(rest, "config", "profile");
                    var config = LoadConfig(parsed);
                    if (parsed.Options.TryGetValue("profile", out var profile))
                        config.Profile = profile;
                    if (OperatingSystem.IsLinux())
                        return LinuxUp.Run(config);
                    if (OperatingSystem.IsWindows())
                        return WindowsUp.Run(config);
                    throw Unsupported();
                }
                case "run":
                {
                    var parsed = ParsedArgs.Parse(rest, "config");
                    var config = LoadConfig(parsed);
                    if (OperatingSystem.IsLinux())
                        return LinuxRun.Run(config, parsed.Positional);
                    if (OperatingSystem.IsWindows())
                        throw new UserError(
                            "'run' is Linux-only. On Windows list the programs in the config " +
                            "(\"windows.apps\") or point a program at the SOCKS5 proxy");
                    throw Unsupported();
                }
                case "status":
                {
                    var config = LoadConfig(ParsedArgs.Parse(rest, "config"));
                    if (OperatingSystem.IsLinux())
                        return LinuxState.PrintStatus(config);
                    if (OperatingSystem.IsWindows())
                        return WindowsState.PrintStatus(config.Windows);
                    throw Unsupported();
                }
                case "down":
                {
                    var config = LoadConfig(ParsedArgs.Parse(rest, "config"));
                    if (OperatingSystem.IsLinux())
                        return LinuxState.Down(config);
                    if (OperatingSystem.IsWindows())
                        return WindowsState.Down();
                    throw Unsupported();
                }
                case "service":
                    return Service.ServiceCommand.Run(rest);
                case "ctl":
                    return CtlCommand.Run(rest);
                case "drop-exec":
                    // Internal: started by the macOS service to run a program as a user.
                    if (OperatingSystem.IsMacOS())
                        return Mac.DropExec.Run();
                    throw Unsupported();
                case "hook-up":
                    if (OperatingSystem.IsLinux())
                        return NamespaceHook.Up(rest);
                    if (OperatingSystem.IsWindows())
                        return WindowsHook.Up(rest);
                    throw Unsupported();
                case "hook-down":
                    // On Windows the state file is what tells `up` that the tunnel is gone.
                    return OperatingSystem.IsWindows() ? WindowsHook.Down(rest) : 0;
                case "version" or "--version":
                    Console.WriteLine($"alonevpn {typeof(CommandRouter).Assembly.GetName().Version?.ToString(3)}");
                    return 0;
                case "help" or "-h" or "--help":
                    PrintUsage();
                    return 0;
                default:
                    throw new UserError($"unknown command '{args[0]}' (try: alonevpn help)");
            }
        }
        catch (UserError e)
        {
            Console.Error.WriteLine($"alonevpn: {e.Message}");
            return 1;
        }
    }

    private static AppConfig LoadConfig(ParsedArgs parsed) =>
        AppConfig.Load(parsed.Options.GetValueOrDefault("config"));

    private static UserError Unsupported() => new("this operating system is not supported");

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            AloneVpn - an OpenVPN client that tunnels only the apps you choose.

            Usage:
              alonevpn up [--profile <file.ovpn>] [--config <config.json>]
                  Connect and keep the tunnel open (foreground, needs root/administrator).
              alonevpn run [--config <config.json>] [--] <command> [args...]
                  Linux: start a program whose traffic goes only through the tunnel.
              alonevpn status [--config <config.json>]
              alonevpn down [--config <config.json>]
              alonevpn version

            Background service (Windows; what the desktop app talks to):
              alonevpn service install | uninstall | run
              alonevpn ctl status | profiles | import <name> <file.ovpn> | connect <id> | disconnect | apps | log
            """);
    }
}
