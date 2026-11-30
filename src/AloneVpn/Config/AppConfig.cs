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

    /// <summary>
    /// Optional file with the username on the first line and the password on
    /// the second. Without it OpenVPN asks on the terminal when the profile needs them.
    /// </summary>
    public string? AuthFile { get; set; }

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
        config.Windows.Validate();
        return config;
    }

    public string ResolveProfile()
    {
        if (string.IsNullOrWhiteSpace(Profile))
            throw new UserError("no profile: pass --profile <file.ovpn> or set \"profile\" in the config");
        var path = Path.GetFullPath(Profile);
        return File.Exists(path) ? path : throw new UserError($"profile not found: {path}");
    }

    public string? ResolveAuthFile()
    {
        if (string.IsNullOrWhiteSpace(AuthFile))
            return null;
        var path = Path.GetFullPath(AuthFile);
        return File.Exists(path) ? path : throw new UserError($"auth file not found: {path}");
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
    /// <summary>Name of the TAP adapter OpenVPN should use (see `openvpn --show-adapters`).</summary>
    public string Adapter { get; set; } = "OpenVPN TAP-Windows6";

    /// <summary>
    /// Metric of the default route added on the VPN adapter. It must stay far
    /// above the normal connection's metric so nothing uses the tunnel by accident.
    /// </summary>
    public int RouteMetric { get; set; } = 9000;

    /// <summary>
    /// Programs whose traffic goes through the tunnel, e.g. "Discord.exe".
    /// A bare name matches that executable wherever it is installed; a value
    /// containing a path separator matches any program whose path contains it.
    /// </summary>
    public List<string> Apps { get; set; } = [];

    /// <summary>Port of the local SOCKS5 proxy (127.0.0.1) that leads into the tunnel.</summary>
    public int SocksPort { get; set; } = 1080;

    /// <summary>DNS servers reached through the tunnel; 1.1.1.1 and 1.0.0.1 when empty.</summary>
    public List<string> Dns { get; set; } = [];

    /// <summary>
    /// Send the whole machine's DNS lookups through the tunnel while it is up.
    /// Windows resolves names in one shared service, so this cannot be limited
    /// to the listed apps. Needed where the normal connection's DNS answers
    /// for the tunnelled apps are filtered.
    /// </summary>
    public bool DnsThroughTunnel { get; set; }

    public void Validate()
    {
        Apps ??= [];
        Dns ??= [];
        if (string.IsNullOrWhiteSpace(Adapter) || Adapter.Length > 255 || Adapter.Any(c => char.IsControl(c) || c == '"'))
            throw new UserError($"invalid adapter name '{Adapter}'");
        if (RouteMetric is < 100 or > 9999)
            throw new UserError($"invalid routeMetric {RouteMetric} (100-9999)");
        if (SocksPort is < 1 or > 65535)
            throw new UserError($"invalid socksPort {SocksPort}");
        // An empty name would mean "every program" to the redirector.
        if (Apps.Any(a => string.IsNullOrWhiteSpace(a) || a.Any(char.IsControl)))
            throw new UserError("\"windows.apps\" contains an empty or invalid entry");
        Dns = Dns.Select(d => IpText.Normalize(d) ?? throw new UserError($"invalid DNS server '{d}'")).ToList();
    }
}
