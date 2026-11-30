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

    List<string> OpenVpnArguments(string openvpnPath, string configPath, int managementPort, string secretPath);

    /// <summary>The tunnel has an address. Throwing <see cref="UserError"/> ends the connection.</summary>
    void TunnelUp(string address);

    /// <summary>The tunnel dropped and OpenVPN is reconnecting.</summary>
    void TunnelDown();

    /// <summary>OpenVPN has exited; undo everything.</summary>
    void AfterStop();

    /// <summary>The list of tunnelled programs changed while a tunnel is up.</summary>
    void AppsChanged();

    /// <summary>Starts a program inside the tunnel as <paramref name="caller"/>.</summary>
    void Launch(CallerIdentity? caller, LaunchRequest request);
}
