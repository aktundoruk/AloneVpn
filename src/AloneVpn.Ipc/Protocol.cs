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
    public const string PipeName = "AloneVpn.Control";

    /// <summary>Unix domain socket the service listens on (Linux, macOS).</summary>
    public const string SocketPath = "/run/alonevpn/control.sock";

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
    public const string SetCredentials = "profiles.credentials";
    public const string GetApps = "apps.get";
    public const string SetApps = "apps.set";
    public const string Log = "log";
}

public sealed record Request(int Id, string Method, JsonElement? Params = null);

public sealed record Response(int Id, bool Ok, JsonElement? Result = null, string? Error = null);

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
    string Version);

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

public sealed record CredentialsRequest(string ProfileId, string Username, string Password);

/// <param name="Apps">Executable names (or path fragments) whose traffic goes through the tunnel.</param>
public sealed record AppsDto(IReadOnlyList<string> Apps);

/// <param name="After">Sequence number of the last line the client already has; 0 for everything kept.</param>
public sealed record LogRequest(long After);

public sealed record LogDto(long Last, IReadOnlyList<string> Lines);
