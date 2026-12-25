using System.Text.Json;
using System.Text.Json.Serialization;

namespace AloneVpn.Ipc;

/// <summary>
/// The control protocol between the privileged AloneVpn service and its
/// unprivileged clients (the desktop app, the command line). One connection
/// carries one request and one response, each a single line of JSON.
/// </summary>
public static class Protocol
{
    /// <summary>Windows named pipe the service listens on.</summary>
    public const string DefaultPipeName = "AloneVpn.Control";

    /// <summary>The pipe in use; ALONEVPN_PIPE points tests at a service of their own.</summary>
    public static string PipeName =>
        Environment.GetEnvironmentVariable("ALONEVPN_PIPE") is { Length: > 0 } name ? name : DefaultPipeName;

    /// <summary>Unix domain socket the service listens on (Linux; macOS has no /run).</summary>
    public static string DefaultSocketPath =>
        OperatingSystem.IsMacOS() ? "/var/run/alonevpn/control.sock" : "/run/alonevpn/control.sock";

    /// <summary>The socket in use; ALONEVPN_SOCKET points tests at a service of their own.</summary>
    public static string SocketPath =>
        Environment.GetEnvironmentVariable("ALONEVPN_SOCKET") is { Length: > 0 } path ? path : DefaultSocketPath;

    /// <summary>Upper bound for one message; a profile with inline keys is a few tens of kilobytes.</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

public static class Methods
{
    public const string Status = "status";
    public const string Connect = "connect";
    public const string Disconnect = "disconnect";
    public const string ListProfiles = "profiles.list";
    public const string ImportProfile = "profiles.import";
    public const string DeleteProfile = "profiles.delete";

    /// <summary>Change a profile in place: its name, its connection settings (a new .ovpn text), or both.</summary>
    public const string UpdateProfile = "profiles.update";
    public const string SetCredentials = "profiles.credentials";
    public const string GetApps = "apps.get";
    public const string SetApps = "apps.set";
    public const string Log = "log";

    /// <summary>Choose what goes through the tunnel: the listed programs, or the whole machine.</summary>
    public const string SetMode = "mode.set";

    /// <summary>
    /// Windows: whether the machine's name lookups go through the tunnel while the
    /// listed programs are in it. See <see cref="StatusDto.DnsThroughTunnel"/>.
    /// </summary>
    public const string SetDns = "dns.set";

    /// <summary>Linux only: start a program inside the tunnel, as the calling user.</summary>
    public const string Launch = "apps.launch";
}

public sealed record Request(int Id, string Method, JsonElement? Params = null);

public sealed record Response(int Id, bool Ok, JsonElement? Result = null, string? Error = null);

/// <summary>What the tunnel carries.</summary>
public enum TunnelMode
{
    /// <summary>Only the listed programs; everything else keeps the normal connection.</summary>
    SelectedApps,

    /// <summary>Every program on the machine, like an ordinary VPN client.</summary>
    AllTraffic,
}

public enum TunnelPhase
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
}

/// <param name="TunnelAddress">The tunnel's own address while connected.</param>
/// <param name="LastError">Why the last connection ended or failed, if it did not end on request.</param>
/// <param name="EngineInstalled">OpenVPN itself is present.</param>
/// <param name="RedirectorInstalled">ProxiFyre is present; without it only the SOCKS5 proxy is usable.</param>
/// <param name="RedirectorActive">The listed programs are being redirected right now.</param>
/// <param name="SocksPort">Port of the local SOCKS5 proxy into the tunnel; 0 where there is none.</param>
/// <param name="LaunchesApps">
/// How programs get into the tunnel on this system. False (Windows): traffic
/// of the listed programs is redirected wherever they were started. True
/// (Linux): a program is in the tunnel only if it is started through
/// <see cref="Methods.Launch"/>.
/// </param>
/// <param name="Mode">What the user chose to send through the tunnel; kept between connections.</param>
/// <param name="FullTunnelAvailable">This system can carry the whole machine's traffic (<see cref="TunnelMode.AllTraffic"/>).</param>
/// <param name="DnsThroughTunnel">
/// The user's choice for <see cref="TunnelMode.SelectedApps"/>: name lookups of the whole
/// machine go through the tunnel while it is up (they cannot be told apart by program).
/// </param>
/// <param name="TunnelDnsAvailable">This system offers that choice (<see cref="Methods.SetDns"/>).</param>
public sealed record StatusDto(
    TunnelPhase Phase,
    string? ProfileId,
    string? ProfileName,
    string? TunnelAddress,
    DateTimeOffset? Since,
    string? LastError,
    int SocksPort,
    bool EngineInstalled,
    bool RedirectorInstalled,
    bool RedirectorActive,
    string Version,
    bool LaunchesApps = false,
    MetricsDto? Metrics = null,
    TunnelMode Mode = TunnelMode.SelectedApps,
    bool FullTunnelAvailable = false,
    bool DnsThroughTunnel = false,
    bool TunnelDnsAvailable = false);

/// <summary>
/// What is known about the tunnel's traffic while it is up. Totals count from
/// the moment the tunnel came up.
/// </summary>
/// <param name="PacketsIn">Null where the system does not report packet counts.</param>
/// <param name="DownBytesPerSecond">Rate over the last second or so.</param>
/// <param name="LatencyMs">Round trip of the latest probe through the tunnel; null before the first, or when it failed.</param>
/// <param name="LossPercent">Share of the recent probes that got no answer; null until there are enough to say.</param>
public sealed record MetricsDto(
    long BytesIn,
    long BytesOut,
    long? PacketsIn,
    long? PacketsOut,
    double DownBytesPerSecond,
    double UpBytesPerSecond,
    double? LatencyMs,
    double? LossPercent);

/// <param name="Command">Program and arguments.</param>
/// <param name="Environment">The caller's environment; a desktop program needs it to reach the session.</param>
public sealed record LaunchRequest(
    IReadOnlyList<string> Command,
    IReadOnlyDictionary<string, string>? Environment = null,
    string? WorkingDirectory = null);

/// <param name="Server">First server of the profile, as "host:port", for display.</param>
/// <param name="NeedsCredentials">The profile asks for a username and password.</param>
public sealed record ProfileDto(
    string Id,
    string Name,
    string? Server,
    bool NeedsCredentials,
    bool HasCredentials,
    string? Username);

public sealed record ImportProfileRequest(string Name, string Content);

/// <param name="RemovedDirectives">Lines left out of the stored profile, each with the reason.</param>
public sealed record ImportProfileResult(ProfileDto Profile, IReadOnlyList<string> RemovedDirectives);

public sealed record ProfileIdRequest(string ProfileId);

public sealed record ModeRequest(TunnelMode Mode);

public sealed record DnsRequest(bool ThroughTunnel);

/// <param name="Name">The new display name; null leaves it.</param>
/// <param name="Content">The new profile text; null leaves the connection settings. Stored credentials are kept either way.</param>
public sealed record UpdateProfileRequest(string ProfileId, string? Name = null, string? Content = null);

public sealed record CredentialsRequest(string ProfileId, string Username, string Password);

/// <param name="Apps">Executable names (or path fragments) whose traffic goes through the tunnel.</param>
public sealed record AppsDto(IReadOnlyList<string> Apps);

/// <param name="After">Sequence number of the last line the client already has; 0 for everything kept.</param>
public sealed record LogRequest(long After);

public sealed record LogDto(long Last, IReadOnlyList<string> Lines);
