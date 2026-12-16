using System.Net.NetworkInformation;

namespace AloneVpn.Mac;

/// <summary>
/// The system changes the macOS tunnel needs, beyond what OpenVPN does itself.
/// </summary>
internal static class MacNetwork
{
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
}
