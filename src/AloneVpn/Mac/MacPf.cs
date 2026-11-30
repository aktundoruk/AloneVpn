using System.Text.RegularExpressions;

namespace AloneVpn.Mac;

/// <summary>
/// The packet-filter rules that send one group's traffic through the tunnel
/// on macOS. Kept apart from the code that loads them so the text can be
/// tested anywhere.
/// </summary>
internal static partial class MacPf
{
    /// <summary>
    /// macOS's default /etc/pf.conf evaluates every anchor below "com.apple"
    /// (for both translation and filter rules), so an anchor placed there
    /// takes effect without touching the system's main ruleset.
    /// </summary>
    public const string Anchor = "com.apple/alonevpn";

    /// <summary>
    /// Rules for the anchor. Translation rules must come before filter rules.
    ///  - traffic leaving through the tunnel gets the tunnel's own address,
    ///    since the program's sockets were given the normal connection's;
    ///  - TCP/UDP of processes in the group is routed to the tunnel device,
    ///    whatever route they would otherwise take;
    ///  - their IPv6 is refused (the tunnel carries IPv4 only), so they fall
    ///    back to IPv4 instead of leaving around the tunnel.
    /// </summary>
    public static string Rules(string tunnelDevice, string tunnelAddress, uint groupId)
    {
        if (!DeviceName().IsMatch(tunnelDevice))
            throw new UserError($"unexpected tunnel device name '{tunnelDevice}'");
        if (!System.Net.IPAddress.TryParse(tunnelAddress, out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new UserError($"unexpected tunnel address '{tunnelAddress}'");

        return
            $"nat on {tunnelDevice} inet from any to any -> {address}\n" +
            $"pass out quick route-to {tunnelDevice} inet proto {{ tcp, udp }} from any to any group {groupId} keep state\n" +
            $"block return out quick inet6 proto {{ tcp, udp }} from any to any group {groupId}\n";
    }

    /// <summary>The reference token printed by `pfctl -E`, needed to release that reference later.</summary>
    public static string? EnableToken(string pfctlOutput)
    {
        var match = Token().Match(pfctlOutput);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The numeric id from `dscl . -read /Groups/NAME PrimaryGroupID`.</summary>
    public static uint? GroupId(string dsclOutput)
    {
        var match = PrimaryGroupId().Match(dsclOutput);
        return match.Success && uint.TryParse(match.Groups[1].Value, out var id) ? id : null;
    }

    [GeneratedRegex("^[a-z]+[0-9]+$")]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"Token\s*:\s*(\d+)")]
    private static partial Regex Token();

    [GeneratedRegex(@"PrimaryGroupID:\s*(\d+)")]
    private static partial Regex PrimaryGroupId();
}
