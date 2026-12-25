using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;
using AloneVpn.Service;

namespace AloneVpn.Linux;

/// <summary>
/// On Linux the tunnel lives alone in a network namespace: OpenVPN's --up
/// hook moves the tun device into it, and a program is "in the tunnel" by
/// being started inside that namespace. Nothing outside it changes, and a
/// program inside it has no other way out.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal sealed class LinuxTunnelPlatform(LogBuffer log, LinuxConfig settings) : ITunnelPlatform
{
    private readonly LinuxPaths _paths = new(settings.Namespace);
    private readonly LinuxLauncher _launcher = new(settings.Namespace);

    public int SocksPort => 0;
    public bool RedirectorInstalled => true; // namespaces are part of the kernel
    public bool RedirectorActive => false;
    public bool LaunchesApps => true;
    public bool SupportsFullTunnel => false;
    public bool SupportsTunnelDns => false;

    public void CheckReady()
    {
        if (!Environment.IsPrivilegedProcess)
            throw new UserError("Servis root olarak çalışmıyor; tünel açılamaz.");
    }

    public void BeforeStart() => LinuxNamespace.Create(_paths, settings.Dns);

    public List<string> OpenVpnArguments(
        string openvpnPath, string configPath, int managementPort, string secretPath, TunnelMode mode)
    {
        var self = SelfCommand.Argv();
        var hookArguments = new List<string> { "--ns", settings.Namespace };
        if (settings.Dns.Count > 0)
            hookArguments.AddRange(["--dns", string.Join(',', settings.Dns)]);

        return OpenVpnArgs.ForLinuxService(
            configPath, settings.TunName, OpenVpnBinary.GetVersion(openvpnPath),
            upHook: OpenVpnArgs.HookCommandLine(self, "hook-up", [.. hookArguments]),
            downHook: OpenVpnArgs.HookCommandLine(self, "hook-down"),
            managementPort, secretPath);
    }

    public void TunnelUp(string address)
    {
        // The hook has configured the namespace by the time OpenVPN reports "connected".
        var dns = TunnelState.TryRead(_paths.StateFile)?.Dns ?? [];
        log.Add($"Tünel hazır ({address}); DNS {string.Join(", ", dns)}. Programlar 'Tünelde başlat' ile açılır");
    }

    public void TunnelDown()
    {
        // Nothing to undo: programs in the namespace simply have no route until the tunnel is back.
    }

    /// <summary>The namespace is taken down and built again, exactly as for a new connection.</summary>
    public void Interrupted() => AfterStop();

    public void AfterStop()
    {
        foreach (var note in LinuxNamespace.Remove(_paths))
            log.Add(note);
    }

    public TunnelCounters? ReadCounters() => LinuxMetrics.ReadCounters(settings.Namespace, settings.TunName);

    public Task<double?> ProbeLatencyAsync(CancellationToken cancellation) =>
        Task.Run(() => LinuxMetrics.Ping(settings.Namespace), cancellation);

    public void AppsChanged()
    {
        // The list is only a set of shortcuts here; nothing is applied to running programs.
    }

    public void Launch(CallerIdentity? caller, LaunchRequest request)
    {
        if (caller is null)
            throw new UserError("İsteği gönderen kullanıcı belirlenemedi.");
        _launcher.Launch(caller, request);
        log.Add($"Tünelde başlatıldı: {request.Command[0]} (kullanıcı {caller.UserId})");
    }
}
