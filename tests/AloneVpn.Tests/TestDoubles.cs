using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>Reversible stand-in for DPAPI: enough to tell "protected" from "clear".</summary>
internal sealed class FakeProtector : ISecretProtector
{
    public byte[] Protect(byte[] secret) => secret.Select(b => (byte)(b ^ 0x5A)).Reverse().ToArray();
    public byte[]? Unprotect(byte[] stored) => stored.Reverse().Select(b => (byte)(b ^ 0x5A)).ToArray();
}

/// <summary>A platform that does nothing; enough for what the engine decides before OpenVPN is involved.</summary>
internal sealed class StubPlatform(bool supportsFullTunnel, bool supportsTunnelDns = false) : ITunnelPlatform
{
    public int SocksPort => 1080;
    public bool RedirectorInstalled => true;
    public bool RedirectorActive => false;
    public bool LaunchesApps => false;
    public bool SupportsFullTunnel => supportsFullTunnel;
    public bool SupportsTunnelDns => supportsTunnelDns;
    public int AppsChangedCalls;
    public void Interrupted() { }
    public void CheckReady() { }
    public void BeforeStart() { }

    public List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode) => [];

    public void TunnelUp(string address) { }
    public void TunnelDown() { }
    public void AfterStop() { }
    public void AppsChanged() => Interlocked.Increment(ref AppsChangedCalls);
    public void Launch(CallerIdentity? caller, LaunchRequest request) { }
    public TunnelCounters? ReadCounters() => null;
    public Task<double?> ProbeLatencyAsync(CancellationToken cancellation) => Task.FromResult<double?>(null);
}

internal sealed class FakeTunnel : ITunnelController
{
    public TunnelPhase Phase = TunnelPhase.Disconnected;
    public string? ProfileId;
    public int AppsChangedCalls;
    public string? ConnectedTo;

    public TunnelMode Mode;

    public StatusDto Status() =>
        new(Phase, ProfileId, null, null, null, null, 1080, true, true, false, "test", Mode: Mode);

    public void SetMode(TunnelMode mode) => Mode = mode;

    public bool DnsThroughTunnel;
    public void SetDnsThroughTunnel(bool on) => DnsThroughTunnel = on;

    public void Connect(string profileId) => ConnectedTo = profileId;
    public void Disconnect() => Phase = TunnelPhase.Disconnected;
    public void AppsChanged() => AppsChangedCalls++;

    public (CallerIdentity? Caller, LaunchRequest Request)? Launched;
    public void Launch(CallerIdentity? caller, LaunchRequest request) => Launched = (caller, request);
}
