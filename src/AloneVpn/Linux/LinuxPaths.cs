namespace AloneVpn.Linux;

internal sealed record LinuxPaths(string Namespace)
{
    public string StateDir => $"/run/alonevpn/{Namespace}";
    public string PidFile => $"{StateDir}/up.pid";
    public string StateFile => $"{StateDir}/state.json";

    /// <summary>The namespace handle created by `ip netns add`.</summary>
    public string NetnsMount => $"/run/netns/{Namespace}";

    /// <summary>
    /// `ip netns exec` bind-mounts every file in this directory over its
    /// counterpart in /etc, which is how the namespace gets its own DNS setup.
    /// </summary>
    public string NetnsEtcDir => $"/etc/netns/{Namespace}";
    public string ResolvConf => $"{NetnsEtcDir}/resolv.conf";
    public string NsswitchConf => $"{NetnsEtcDir}/nsswitch.conf";
}
