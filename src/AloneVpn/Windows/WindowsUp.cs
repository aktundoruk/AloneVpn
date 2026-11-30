using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AloneVpn.Config;
using AloneVpn.OpenVpn;
using AloneVpn.Socks;

namespace AloneVpn.Windows;

/// <summary>
/// `alonevpn up` on Windows. Three parts work together while it runs:
/// OpenVPN keeps a tunnel next to the normal connection; a local SOCKS5 proxy
/// sends whatever it receives out through that tunnel; and ProxiFyre pushes
/// the traffic of the configured programs into the proxy.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsUp
{
    private const uint CtrlCEvent = 0;

    public static int Run(AppConfig config)
    {
        if (!Environment.IsPrivilegedProcess)
            throw new UserError("'up' needs an administrator terminal (or: sudo alonevpn up ...)");

        var profile = config.ResolveProfile();
        var authFile = config.ResolveAuthFile();
        var windows = config.Windows;
        windows.Validate();
        var openvpn = OpenVpnBinary.Locate(config.OpenVpnPath);

        if (WindowsState.LivePid() is { } running)
            throw new UserError($"already running (pid {running}); stop it with: alonevpn down");
        EnsurePortIsFree(windows.SocksPort);

        var redirector = windows.Apps.Count > 0 ? ProxiFyreService.InstallDirectory() : null;
        if (windows.Apps.Count > 0 && redirector is null)
            Console.Error.WriteLine(
                "alonevpn: ProxiFyre is not installed, so the programs in \"windows.apps\" are NOT tunnelled; " +
                "only the SOCKS5 proxy will be available");

        Directory.CreateDirectory(WindowsPaths.StateDir);
        File.Delete(WindowsPaths.StateFile);
        File.WriteAllText(WindowsPaths.PidFile, Environment.ProcessId.ToString());
        var session = new Session(windows, redirector);
        try
        {
            var self = SelfCommand.Argv();
            var args = OpenVpnArgs.ForWindows(
                profile, windows.Adapter, windows.RouteMetric,
                upHook: OpenVpnArgs.HookCommandLine(self, "hook-up", "--state", WindowsPaths.StateFile),
                downHook: OpenVpnArgs.HookCommandLine(self, "hook-down", "--state", WindowsPaths.StateFile),
                authFile);

            return RunOpenVpn(openvpn, args, workingDirectory: Path.GetDirectoryName(profile)!, session);
        }
        finally
        {
            session.Dispose();
            File.Delete(WindowsPaths.StateFile);
            File.Delete(WindowsPaths.PidFile);
        }
    }

    private static void EnsurePortIsFree(int port)
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            probe.Bind(new IPEndPoint(IPAddress.Loopback, port));
        }
        catch (SocketException)
        {
            throw new UserError(
                $"port {port} on 127.0.0.1 is already in use; choose another with \"windows.socksPort\" in the config");
        }
    }

    private static int RunOpenVpn(string openvpn, List<string> args, string workingDirectory, Session session)
    {
        // stdio is inherited so OpenVPN can log and prompt for credentials directly.
        var psi = new ProcessStartInfo(openvpn) { UseShellExecute = false, WorkingDirectory = workingDirectory };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var stopRequested = new EventWaitHandle(false, EventResetMode.ManualReset, WindowsPaths.StopEventName);
        stopRequested.Reset();

        // Ctrl+C reaches OpenVPN by itself (same console); we only have to outlive it to clean up.
        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);

        using var child = Sys.Start(psi);
        while (!child.WaitForExit(200))
        {
            session.FollowTunnel();
            if (!stopRequested.WaitOne(0))
                continue;

            // OpenVPN shuts down cleanly on a console Ctrl+C; force it only if that fails.
            GenerateConsoleCtrlEvent(CtrlCEvent, 0);
            if (!child.WaitForExit(8000))
                child.Kill(entireProcessTree: true);
            break;
        }

        child.WaitForExit();
        return child.ExitCode;
    }

    /// <summary>What exists only while the tunnel is up: the proxy and the redirector.</summary>
    private sealed class Session(WindowsConfig windows, string? redirectorDirectory) : IDisposable
    {
        private SocksServer? _socks;
        private string? _tunnelAddress;
        private bool _redirecting;

        /// <summary>Called a few times per second: reacts to the tunnel coming up, changing address or going away.</summary>
        public void FollowTunnel()
        {
            var address = TunnelState.TryRead(WindowsPaths.StateFile)?.Address;
            if (address == _tunnelAddress)
                return;

            _socks?.Dispose();
            _socks = null;
            if (address is null)
                Console.WriteLine("alonevpn: tunnel lost; tunnelled programs are offline until it is back");
            _tunnelAddress = address;
            if (address is null)
                return;

            try
            {
                _socks = StartSocks(IPAddress.Parse(address));
                Console.WriteLine(
                    $"alonevpn: SOCKS5 proxy on 127.0.0.1:{windows.SocksPort}; everything sent to it leaves through the tunnel");
                StartRedirector();
            }
            catch (Exception e) when (e is SocketException or UserError or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"alonevpn: {e.Message}");
            }
        }

        private SocksServer StartSocks(IPAddress tunnelAddress)
        {
            IReadOnlyList<string> servers = windows.Dns.Count > 0 ? windows.Dns : TunnelInfo.BuiltInDns;
            var dns = servers.Select(server => new IPEndPoint(IPAddress.Parse(server), 53)).ToList();
            Action<string>? log = Environment.GetEnvironmentVariable("ALONEVPN_DEBUG") == "1"
                ? line => Console.WriteLine($"socks: {line}")
                : null;

            var server = new SocksServer(new SocksOptions(
                new IPEndPoint(IPAddress.Loopback, windows.SocksPort), tunnelAddress, dns, log));
            try
            {
                server.Start();
                return server;
            }
            catch
            {
                server.Dispose();
                throw;
            }
        }

        // The redirector keeps running across tunnel drops on purpose: with the proxy
        // gone its programs lose their connection instead of falling back to the normal one.
        private void StartRedirector()
        {
            if (redirectorDirectory is null || _redirecting)
                return;

            var dnsServer = windows.DnsThroughTunnel
                ? (windows.Dns.Count > 0 ? windows.Dns[0] : TunnelInfo.BuiltInDns[0])
                : null;
            ProxiFyreService.Apply(
                redirectorDirectory, ProxiFyreConfig.Build(windows.Apps, windows.SocksPort, dnsServer));
            _redirecting = true;
            Console.WriteLine($"alonevpn: tunnelling {string.Join(", ", windows.Apps)}");
        }

        public void Dispose()
        {
            _socks?.Dispose();
            if (_redirecting)
                ProxiFyreService.Stop();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
}
