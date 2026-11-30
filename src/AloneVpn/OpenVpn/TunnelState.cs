using System.Text.Json;

namespace AloneVpn.OpenVpn;

/// <summary>Written by the hook when the tunnel is up; read by `alonevpn status`.</summary>
internal sealed record TunnelState(
    string Device,
    string Address,
    string? Address6,
    IReadOnlyList<string> Dns,
    DateTimeOffset ConnectedAt)
{
    public static TunnelState From(TunnelInfo tunnel) =>
        new(tunnel.Device, tunnel.Local4, tunnel.Local6, tunnel.Dns, DateTimeOffset.UtcNow);

    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this));

    public static TunnelState? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<TunnelState>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
