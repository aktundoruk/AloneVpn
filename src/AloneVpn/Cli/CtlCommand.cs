using System.Text.Json;
using AloneVpn.Ipc;

namespace AloneVpn.Cli;

/// <summary>
/// `alonevpn ctl ...`: talks to the running service the same way the desktop
/// app does. Needs no administrator rights.
/// </summary>
internal static class CtlCommand
{
    private static readonly JsonSerializerOptions Pretty = new(Protocol.Json) { WriteIndented = true };

    public static int Run(string[] args)
    {
        if (args.Length == 0)
            throw new UserError(
                "usage: alonevpn ctl status | profiles | import <name> <file.ovpn> | delete <id> | " +
                "credentials <id> <username> | connect <id> | disconnect | apps [set <exe>...] | " +
                "mode all|apps  (what goes through the tunnel) | log | " +
                "launch <command> [args...]  (Linux: start a program inside the tunnel)");

        var (method, parameters) = args[0] switch
        {
            "status" => (Methods.Status, (object?)null),
            "profiles" => (Methods.ListProfiles, null),
            "import" when args.Length == 3 => (Methods.ImportProfile, new ImportProfileRequest(args[1], ReadProfile(args[2]))),
            "delete" when args.Length == 2 => (Methods.DeleteProfile, new ProfileIdRequest(args[1])),
            "credentials" when args.Length == 3 => (Methods.SetCredentials,
                new CredentialsRequest(args[1], args[2], ReadPassword())),
            "connect" when args.Length == 2 => (Methods.Connect, new ProfileIdRequest(args[1])),
            "disconnect" => (Methods.Disconnect, null),
            "apps" when args.Length == 1 => (Methods.GetApps, null),
            "apps" when args[1] == "set" => (Methods.SetApps, new AppsDto(args[2..])),
            "mode" when args.Length == 2 && args[1] is "all" or "apps" => (Methods.SetMode,
                new ModeRequest(args[1] == "all" ? TunnelMode.AllTraffic : TunnelMode.SelectedApps)),
            "log" => (Methods.Log, new LogRequest(0)),
            "launch" when args.Length >= 2 => (Methods.Launch, new LaunchRequest(
                args[1] == "--" ? args[2..] : args[1..], CurrentEnvironment(), Environment.CurrentDirectory)),
            _ => throw new UserError($"unknown or incomplete ctl command '{string.Join(' ', args)}'"),
        };

        try
        {
            var result = new ControlClient().CallAsync(method, parameters).GetAwaiter().GetResult();
            if (result is { } element && element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("lines", out var lines))
            {
                foreach (var line in lines.EnumerateArray())
                    Console.WriteLine(line.GetString());
            }
            else if (result is not null)
            {
                Console.WriteLine(JsonSerializer.Serialize(result, Pretty));
            }

            return 0;
        }
        catch (ServiceUnavailableException)
        {
            throw new UserError("the AloneVpn service is not running (install it with: alonevpn service install)");
        }
        catch (ServiceErrorException e)
        {
            throw new UserError(e.Message);
        }
    }

    private static Dictionary<string, string> CurrentEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry is { Key: string name, Value: string value })
                environment[name] = value;
        return environment;
    }

    private static string ReadProfile(string path) =>
        File.Exists(path) ? File.ReadAllText(path) : throw new UserError($"profile not found: {path}");

    private static string ReadPassword()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? "";

        Console.Write("Password: ");
        var password = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0)
                    password.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        return password.ToString();
    }
}
