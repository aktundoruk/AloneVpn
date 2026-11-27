using AloneVpn.Config;
using AloneVpn.Linux;

namespace AloneVpn.Cli;

internal static class CommandRouter
{
    private const string WindowsPending =
        "the Windows backend is not implemented yet (see the roadmap in README.md)";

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
                    RequireLinux();
                    return LinuxUp.Run(config);
                }
                case "run":
                {
                    var parsed = ParsedArgs.Parse(rest, "config");
                    var config = LoadConfig(parsed);
                    RequireLinux();
                    return LinuxRun.Run(config, parsed.Positional);
                }
                case "status":
                {
                    var config = LoadConfig(ParsedArgs.Parse(rest, "config"));
                    RequireLinux();
                    return LinuxState.PrintStatus(config);
                }
                case "down":
                {
                    var config = LoadConfig(ParsedArgs.Parse(rest, "config"));
                    RequireLinux();
                    return LinuxState.Down(config);
                }
                case "hook-up":
                    RequireLinux();
                    return NamespaceHook.Up(rest);
                case "hook-down":
                    return 0;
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

    private static void RequireLinux()
    {
        if (!OperatingSystem.IsLinux())
            throw new UserError(WindowsPending);
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            AloneVpn - an OpenVPN client that tunnels only the apps you choose.

            Usage:
              alonevpn up [--profile <file.ovpn>] [--config <config.json>]
                  Connect and keep the tunnel open (foreground, needs root).
              alonevpn run [--config <config.json>] [--] <command> [args...]
                  Start a program whose traffic goes only through the tunnel.
              alonevpn status [--config <config.json>]
              alonevpn down [--config <config.json>]
              alonevpn version
            """);
    }
}
