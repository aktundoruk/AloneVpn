using System.Net.NetworkInformation;

namespace AloneVpn.Mac;

/// <summary>
/// The system changes the macOS tunnel needs. NOT YET RUN ON A MAC: every
/// command here is a best reading of the manuals; see CLAUDE.md for what to
/// verify first.
/// </summary>
internal static class MacNetwork
{
    public const string TunnelGroup = "alonevpn-tunnel";

    /// <summary>The interface that owns <paramref name="address"/> (the utun device OpenVPN created).</summary>
    public static (string Name, int Index)? InterfaceWithAddress(string address)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var properties = nic.GetIPProperties();
            if (properties.UnicastAddresses.All(a => a.Address.ToString() != address))
                continue;
            try
            {
                return (nic.Name, properties.GetIPv4Properties().Index);
            }
            catch (NetworkInformationException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// A default route that applies only to sockets bound to the tunnel device
    /// (IP_BOUND_IF). Without it such a socket has nowhere to go; with it,
    /// nothing else on the machine is affected.
    /// </summary>
    public static CommandResult AddScopedDefaultRoute(string device) =>
        Sys.Capture(["route", "-n", "add", "-ifscope", device, "-net", "0.0.0.0/0", "-interface", device]);

    public static void RemoveScopedDefaultRoute(string device) =>
        Sys.Capture(["route", "-n", "delete", "-ifscope", device, "-net", "0.0.0.0/0", "-interface", device]);

    /// <summary>The id of the group whose traffic is tunnelled, creating the group if needed.</summary>
    public static uint EnsureTunnelGroup()
    {
        if (ReadGroupId() is { } existing)
            return existing;

        Sys.Check(["dseditgroup", "-o", "create", "-q", TunnelGroup]);
        return ReadGroupId() ?? throw new UserError($"'{TunnelGroup}' grubu oluşturulamadı.");
    }

    private static uint? ReadGroupId() =>
        MacPf.GroupId(Sys.Capture(["dscl", ".", "-read", $"/Groups/{TunnelGroup}", "PrimaryGroupID"]).Stdout);

    /// <summary>Loads the rules into our anchor and makes sure pf is running. Returns the token to release later.</summary>
    public static string? ApplyPf(string rules, string rulesFile)
    {
        File.WriteAllText(rulesFile, rules);
        Sys.Check(["pfctl", "-a", MacPf.Anchor, "-f", rulesFile]);

        // -E enables pf if it is off and counts a reference, so that we do not
        // switch off a firewall somebody else is relying on when we are done.
        var enabled = Sys.Capture(["pfctl", "-E"]);
        return MacPf.EnableToken(enabled.Stdout + enabled.Stderr);
    }

    public static void RemovePf(string? token)
    {
        Sys.Capture(["pfctl", "-a", MacPf.Anchor, "-F", "all"]);
        if (token is not null)
            Sys.Capture(["pfctl", "-X", token]);
    }
}
