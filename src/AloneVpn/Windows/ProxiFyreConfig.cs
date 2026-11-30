using System.Text.Json;
using System.Text.Json.Nodes;

namespace AloneVpn.Windows;

/// <summary>
/// Builds the app-config.json for ProxiFyre, the redirector that pushes the
/// chosen programs' TCP and UDP traffic into our local SOCKS5 proxy.
/// </summary>
internal static class ProxiFyreConfig
{
    public const string RuleId = "alonevpn";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="dnsServer">
    /// When set, all conventional DNS of the machine is sent through the proxy
    /// to this server. Null leaves DNS on the normal connection.
    /// </param>
    public static string Build(IReadOnlyList<string> apps, int socksPort, string? dnsServer)
    {
        var rule = new JsonObject
        {
            ["id"] = RuleId,
            ["appNames"] = new JsonArray(apps.Select(a => (JsonNode)a).ToArray()),
            ["socks5ProxyEndpoint"] = $"127.0.0.1:{socksPort}",
            ["socks5Transport"] = "TCP",
            ["supportedProtocols"] = new JsonArray("TCP", "UDP"),
            // The tunnel is IPv4 only. Listing only IPv4 makes the redirector block the
            // apps' IPv6 traffic instead of letting it leave directly; they fall back to IPv4.
            ["supportedAddressFamilies"] = new JsonArray("IPv4"),
        };

        var root = new JsonObject
        {
            ["logLevel"] = "Info",
            ["bypassLan"] = true,
            ["proxies"] = new JsonArray(rule),
            // Our own carrier traffic must never be redirected into itself.
            ["excludes"] = new JsonArray("openvpn.exe", "alonevpn.exe"),
        };

        if (dnsServer is not null)
        {
            root["dns"] = new JsonObject
            {
                ["mode"] = "Proxy",
                ["proxyId"] = RuleId,
                ["serverOverride"] = dnsServer,
            };
        }

        return root.ToJsonString(Indented);
    }

    /// <summary>The executable path from a service's ImagePath value ("C:\x\y.exe" args...).</summary>
    public static string? ExecutableFromImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
            return null;

        var text = imagePath.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? text[..(exe + 4)] : null;
    }
}
