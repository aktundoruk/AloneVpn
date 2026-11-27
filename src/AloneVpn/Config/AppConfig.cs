using System.Text.Json;
using System.Text.RegularExpressions;
using AloneVpn.Net;

namespace AloneVpn.Config;

internal sealed class AppConfig
{
    /// <summary>Path to the .ovpn profile.</summary>
    public string? Profile { get; set; }

    /// <summary>Path to the openvpn binary; searched on PATH when empty.</summary>
    public string? OpenVpnPath { get; set; }

    public LinuxConfig Linux { get; set; } = new();
    public WindowsConfig Windows { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string DefaultPath => OperatingSystem.IsWindows()
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AloneVpn", "config.json")
        : "/etc/alonevpn/config.json";

    public static AppConfig Load(string? explicitPath)
    {
        var path = explicitPath ?? DefaultPath;
        if (!File.Exists(path))
        {
            if (explicitPath is not null)
                throw new UserError($"config file not found: {path}");
            return new AppConfig();
        }

        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (JsonException e)
        {
            throw new UserError($"invalid config {path}: {e.Message}");
        }
    }

    public static AppConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
        config.Linux ??= new LinuxConfig();
        config.Windows ??= new WindowsConfig();
        config.Linux.Validate();
        return config;
    }
}

internal sealed partial class LinuxConfig
{
    /// <summary>Network namespace the selected apps run in.</summary>
    public string Namespace { get; set; } = "alonevpn";

    /// <summary>Name of the tunnel interface (max 15 characters).</summary>
    public string TunName { get; set; } = "alonetun0";

    /// <summary>DNS servers to use instead of the ones the VPN server pushes.</summary>
    public List<string> Dns { get; set; } = [];

    public void Validate()
    {
        Dns ??= [];
        if (!NameRegex().IsMatch(Namespace))
            throw new UserError($"invalid namespace name '{Namespace}' (letters, digits, '-' and '_' only)");
        if (!NameRegex().IsMatch(TunName) || TunName.Length > 15)
            throw new UserError($"invalid tunnel interface name '{TunName}' (max 15 letters, digits, '-' or '_')");
        Dns = Dns.Select(d => IpText.Normalize(d) ?? throw new UserError($"invalid DNS server '{d}'")).ToList();
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex NameRegex();
}

internal sealed class WindowsConfig
{
    /// <summary>Executable names or paths whose traffic goes through the tunnel.</summary>
    public List<string> Apps { get; set; } = [];
}
