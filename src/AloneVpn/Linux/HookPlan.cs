using AloneVpn.OpenVpn;

namespace AloneVpn.Linux;

internal static class HookPlan
{
    /// <summary>
    /// The `ip` commands that put the tunnel device into the namespace and make
    /// it the namespace's only route. Safe to run again on a reconnect, when the
    /// device is already inside and may have received a new address.
    /// </summary>
    public static List<string[]> Build(TunnelInfo tunnel, string ns, bool deviceInRootNamespace)
    {
        var dev = tunnel.Device;
        var plan = new List<string[]>();

        if (deviceInRootNamespace)
            plan.Add(["ip", "link", "set", "dev", dev, "netns", ns]);

        plan.Add(["ip", "-n", ns, "addr", "flush", "dev", dev]);
        plan.Add(["ip", "-n", ns, "link", "set", "dev", dev, "mtu", tunnel.Mtu.ToString(), "up"]);

        if (tunnel.Peer4 is null)
            plan.Add(["ip", "-n", ns, "addr", "add", $"{tunnel.Local4}/{tunnel.Prefix4}", "dev", dev]);
        else
            plan.Add(["ip", "-n", ns, "addr", "add", tunnel.Local4, "peer", tunnel.Peer4, "dev", dev]);
        plan.Add(["ip", "-n", ns, "route", "replace", "default", "dev", dev]);

        if (tunnel.Local6 is not null)
        {
            plan.Add(["ip", "-n", ns, "-6", "addr", "add", $"{tunnel.Local6}/{tunnel.Prefix6}", "dev", dev]);
            plan.Add(["ip", "-n", ns, "-6", "route", "replace", "default", "dev", dev]);
        }

        return plan;
    }
}
