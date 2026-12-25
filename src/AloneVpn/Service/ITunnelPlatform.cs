using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>The user on whose behalf a request arrived, where the transport can tell.</summary>
internal sealed record CallerIdentity(uint UserId, uint GroupId);

/// <summary>
/// The part of running a tunnel that differs between operating systems: how
/// OpenVPN must be started so it does not take over the machine, and how the
/// chosen programs are made to use the tunnel. <see cref="TunnelEngine"/>
/// owns everything else (OpenVPN's lifetime, credentials, state).
/// </summary>
internal interface ITunnelPlatform
{
    /// <summary>Port of the SOCKS5 proxy into the tunnel, or 0 when this system has none.</summary>
    int SocksPort { get; }

    /// <summary>The component that moves programs into the tunnel is present.</summary>
    bool RedirectorInstalled { get; }

    bool RedirectorActive { get; }

    /// <summary>See <see cref="StatusDto.LaunchesApps"/>.</summary>
    bool LaunchesApps { get; }

    /// <summary>Cheap checks made before a connection attempt is accepted; throws <see cref="UserError"/>.</summary>
    void CheckReady();

    /// <summary>Called right before OpenVPN starts.</summary>
    void BeforeStart();

    /// <summary>This system can send the whole machine's traffic through the tunnel (<see cref="TunnelMode.AllTraffic"/>).</summary>
    bool SupportsFullTunnel { get; }

    /// <summary>See <see cref="StatusDto.TunnelDnsAvailable"/>.</summary>
    bool SupportsTunnelDns { get; }

    /// <param name="mode">
    /// What this connection carries. It holds until <see cref="AfterStop"/>:
    /// changing it means starting OpenVPN again. Only systems with
    /// <see cref="SupportsFullTunnel"/> are ever given <see cref="TunnelMode.AllTraffic"/>.
    /// </param>
    List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode);

    /// <summary>The tunnel has an address. Throwing <see cref="UserError"/> ends the connection.</summary>
    void TunnelUp(string address);

    /// <summary>The tunnel dropped and OpenVPN is reconnecting.</summary>
    void TunnelDown();

    /// <summary>
    /// OpenVPN went away without being asked to and is about to be started again.
    /// Where the system can, the listed programs are kept off the normal connection
    /// until the tunnel is back. <see cref="BeforeStart"/> follows, and
    /// <see cref="AfterStop"/> still comes once, at the very end.
    /// </summary>
    void Interrupted();

    /// <summary>OpenVPN has exited for good; undo everything. Safe to call after <see cref="Interrupted"/>.</summary>
    void AfterStop();

    /// <summary>The list of tunnelled programs changed while a tunnel is up.</summary>
    void AppsChanged();

    /// <summary>Starts a program inside the tunnel as <paramref name="caller"/>.</summary>
    void Launch(CallerIdentity? caller, LaunchRequest request);

    /// <summary>
    /// What the tunnel device has carried so far, or null when that cannot be
    /// read right now. Only called while a tunnel is up, and at most about
    /// once a second.
    /// </summary>
    TunnelCounters? ReadCounters();

    /// <summary>
    /// Sends one small probe through the tunnel and returns how long the round
    /// trip took in milliseconds, or null when there was no answer.
    /// </summary>
    Task<double?> ProbeLatencyAsync(CancellationToken cancellation);
}

/// <summary>Running totals of a network device, as the operating system counts them.</summary>
internal sealed record TunnelCounters(long BytesIn, long BytesOut, long? PacketsIn, long? PacketsOut);
