using AloneVpn.Ipc;
using AloneVpn.Service;

namespace AloneVpn.Tests;

/// <summary>Reversible stand-in for DPAPI: enough to tell "protected" from "clear".</summary>
internal sealed class FakeProtector : ISecretProtector
{
    public byte[] Protect(byte[] secret) => secret.Select(b => (byte)(b ^ 0x5A)).Reverse().ToArray();
    public byte[]? Unprotect(byte[] stored) => stored.Reverse().Select(b => (byte)(b ^ 0x5A)).ToArray();
}

internal sealed class FakeTunnel : ITunnelController
{
    public TunnelPhase Phase = TunnelPhase.Disconnected;
    public string? ProfileId;
    public int AppsChangedCalls;
    public string? ConnectedTo;

    public StatusDto Status() =>
        new(Phase, ProfileId, null, null, null, null, 1080, true, true, false, "test");

    public void Connect(string profileId) => ConnectedTo = profileId;
    public void Disconnect() => Phase = TunnelPhase.Disconnected;
    public void AppsChanged() => AppsChangedCalls++;

    public (CallerIdentity? Caller, LaunchRequest Request)? Launched;
    public void Launch(CallerIdentity? caller, LaunchRequest request) => Launched = (caller, request);
}
