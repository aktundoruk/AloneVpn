using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;
using AloneVpn.Socks;
using AloneVpn.Windows;

namespace AloneVpn.Service;

/// <summary>What the control protocol needs from the tunnel; lets the protocol be tested without OpenVPN.</summary>
internal interface ITunnelController
{
    StatusDto Status();
    void Connect(string profileId);
    void Disconnect();

    /// <summary>The list of tunnelled programs changed; apply it if a tunnel is up.</summary>
    void AppsChanged();
}

/// <summary>
/// Runs one tunnel at a time on Windows: OpenVPN (driven through its
/// management interface), the SOCKS5 proxy bound to the tunnel address, and
/// the ProxiFyre redirector for the chosen programs.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class TunnelEngine(ServiceStore store, LogBuffer log, WindowsConfig settings, string runDirectory)
    : ITunnelController, IDisposable
{
    private sealed class Session(ProfileDto profile)
    {
        public ProfileDto Profile { get; } = profile;
        public Process? OpenVpn;
        public ManagementClient? Management;
        public SocksServer? Socks;
        public Task Completion = Task.CompletedTask;
        public volatile bool StopRequested;
        public string? Error;
    }

    private static readonly string Version =
        typeof(TunnelEngine).Assembly.GetName().Version?.ToString(3) ?? "0";

    private readonly Lock _gate = new();
    private readonly Lock _redirectorGate = new();
    private TunnelPhase _phase = TunnelPhase.Disconnected;
    private Session? _session;
    private string? _tunnelAddress;
    private DateTimeOffset? _since;
    private string? _lastError;
    private bool _redirecting;

    public StatusDto Status()
    {
        lock (_gate)
        {
            return new StatusDto(
                _phase, _session?.Profile.Id, _session?.Profile.Name, _tunnelAddress, _since, _lastError,
                settings.SocksPort,
                EngineInstalled: FindOpenVpn() is not null,
                RedirectorInstalled: ProxiFyreService.InstallDirectory() is not null,
                RedirectorActive: _redirecting,
                Version);
        }
    }

    public void Connect(string profileId)
    {
        Session session;
        SanitizedProfile config;
        string? username, password;
        string openvpn;

        lock (_gate)
        {
            if (_phase != TunnelPhase.Disconnected)
                throw new UserError("Zaten bağlı ya da bağlanıyor.");

            (var profile, config, username, password) = store.Open(profileId);
            if (config.NeedsCredentials && (username is null || password is null))
                throw new UserError("Bu profil için kullanıcı adı ve parola gerekli.");
            openvpn = FindOpenVpn() ?? throw new UserError("OpenVPN bulunamadı. OpenVPN topluluk sürümünü kurun.");
            EnsurePortIsFree(settings.SocksPort);

            session = new Session(profile);
            _session = session;
            _phase = TunnelPhase.Connecting;
            _lastError = null;
            log.Add($"'{profile.Name}' profiline bağlanılıyor");
            // Assigned under the lock so Disconnect never sees a session without its task.
            session.Completion = Task.Run(() => RunAsync(session, openvpn, config, username, password));
        }
    }

    public void Disconnect()
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            if (session is null)
                return;
            _phase = TunnelPhase.Disconnecting;
            session.StopRequested = true;
        }

        // Ask politely first so OpenVPN removes its route and tells the server.
        session.Management?.RequestExit();
        if (!session.Completion.Wait(TimeSpan.FromSeconds(8)))
        {
            Kill(session.OpenVpn);
            session.Completion.Wait(TimeSpan.FromSeconds(5));
        }
    }

    public void AppsChanged()
    {
        bool connected;
        lock (_gate)
            connected = _phase is TunnelPhase.Connected or TunnelPhase.Reconnecting;
        if (connected)
            Task.Run(ApplyRedirector);
    }

    public void Dispose() => Disconnect();

    private async Task RunAsync(
        Session session, string openvpn, SanitizedProfile config, string? username, string? password)
    {
        var configPath = Path.Combine(runDirectory, "active.ovpn");
        var secretPath = Path.Combine(runDirectory, "management.pw");
        var exitCode = -1;
        try
        {
            Directory.CreateDirectory(runDirectory);
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            File.WriteAllText(configPath, config.Text);
            File.WriteAllText(secretPath, secret);
            var port = FreeLoopbackPort();

            var psi = new ProcessStartInfo(openvpn)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = runDirectory,
            };
            foreach (var arg in OpenVpnArgs.ForWindowsService(
                         configPath, settings.Adapter, settings.RouteMetric, port, secretPath))
                psi.ArgumentList.Add(arg);

            using var process = Sys.Start(psi);
            session.OpenVpn = process;
            process.OutputDataReceived += (_, e) => LogOpenVpn(e.Data);
            process.ErrorDataReceived += (_, e) => LogOpenVpn(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var management = await AttachAsync(process, port, secret);
            session.Management = management;
            // OpenVPN has read both files by now; do not leave key material lying around.
            File.Delete(configPath);
            File.Delete(secretPath);

            if (session.StopRequested)
                management.RequestExit();

            while (await management.ReadAsync(CancellationToken.None) is { } message)
                Handle(session, management, message, username, password);

            if (!process.WaitForExit(5000))
                Kill(process);
            process.WaitForExit();
            exitCode = process.ExitCode;
        }
        catch (Exception e) when (e is UserError or IOException or SocketException
                                      or UnauthorizedAccessException or InvalidOperationException)
        {
            session.Error ??= e.Message;
            Kill(session.OpenVpn);
        }
        finally
        {
            File.Delete(configPath);
            File.Delete(secretPath);
            session.Socks?.Dispose();
            StopRedirector();

            lock (_gate)
            {
                if (!session.StopRequested)
                    _lastError = session.Error
                        ?? (exitCode != 0 ? "OpenVPN beklenmedik şekilde kapandı; ayrıntı için günlüğe bakın." : null);
                _session = null;
                _tunnelAddress = null;
                _since = null;
                _phase = TunnelPhase.Disconnected;
            }

            log.Add(_lastError is null ? "Bağlantı kapatıldı" : $"Bağlantı kesildi: {_lastError}");
        }
    }

    /// <summary>OpenVPN needs a moment before its management port accepts connections.</summary>
    private static async Task<ManagementClient> AttachAsync(Process process, int port, string secret)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (process.HasExited)
                throw new UserError("OpenVPN başlatılamadı; ayrıntı için günlüğe bakın.");
            try
            {
                return await ManagementClient.ConnectAsync(port, secret, CancellationToken.None);
            }
            catch (SocketException)
            {
                await Task.Delay(200);
            }
        }

        throw new UserError("OpenVPN'in yönetim arayüzüne bağlanılamadı.");
    }

    private void Handle(
        Session session, ManagementClient management, ManagementEvent message, string? username, string? password)
    {
        switch (message)
        {
            case ManagementEvent.Hold:
                management.ReleaseHold();
                break;

            case ManagementEvent.NeedPassword { Kind: "Auth" } need when password is not null:
                management.SendCredentials("Auth", need.UsernameToo ? username : null, password);
                break;

            case ManagementEvent.NeedPassword need:
                session.Error = need.Kind switch
                {
                    "Auth" => "Bu profil için kullanıcı adı ve parola gerekli.",
                    "Private Key" => "Bu profilin özel anahtarı parola korumalı; bu henüz desteklenmiyor.",
                    _ => $"OpenVPN beklenmeyen bir bilgi istedi: {need.Kind}",
                };
                management.RequestExit();
                break;

            case ManagementEvent.PasswordRejected:
                session.Error = "Sunucu kullanıcı adını ya da parolayı reddetti.";
                break;

            case ManagementEvent.State { Name: "CONNECTED", LocalAddress: { } address }:
                TunnelUp(session, address);
                break;

            case ManagementEvent.State { Name: "RECONNECTING" or "EXITING" } state:
                if (state.Detail.Contains("auth-failure", StringComparison.OrdinalIgnoreCase))
                    session.Error ??= "Sunucu kullanıcı adını ya da parolayı reddetti.";
                if (state.Name == "RECONNECTING")
                    TunnelDown(session);
                break;

            case ManagementEvent.Fatal fatal:
                session.Error ??= fatal.Message;
                break;
        }
    }

    private void TunnelUp(Session session, string address)
    {
        session.Socks?.Dispose();
        session.Socks = null;
        try
        {
            IReadOnlyList<string> servers = settings.Dns.Count > 0 ? settings.Dns : TunnelInfo.BuiltInDns;
            var socks = new SocksServer(new SocksOptions(
                new IPEndPoint(IPAddress.Loopback, settings.SocksPort),
                IPAddress.Parse(address),
                servers.Select(s => new IPEndPoint(IPAddress.Parse(s), 53)).ToList()));
            socks.Start();
            session.Socks = socks;
        }
        catch (SocketException e)
        {
            session.Error = $"SOCKS5 proxy başlatılamadı: {e.Message}";
            session.Management?.RequestExit();
            return;
        }

        lock (_gate)
        {
            if (session.StopRequested)
                return;
            _tunnelAddress = address;
            _since = DateTimeOffset.Now;
            _phase = TunnelPhase.Connected;
        }

        log.Add($"Tünel hazır ({address}); SOCKS5 proxy 127.0.0.1:{settings.SocksPort}");
        ApplyRedirector();
    }

    private void TunnelDown(Session session)
    {
        // Without the proxy the redirected programs lose their connection instead of
        // falling back to the normal one; the redirector itself keeps running.
        session.Socks?.Dispose();
        session.Socks = null;
        lock (_gate)
        {
            if (session.StopRequested)
                return;
            _tunnelAddress = null;
            _phase = TunnelPhase.Reconnecting;
        }

        log.Add("Tünel koptu; yeniden bağlanılıyor");
    }

    private void ApplyRedirector()
    {
        lock (_redirectorGate)
        {
            var apps = store.Apps();
            var directory = ProxiFyreService.InstallDirectory();
            try
            {
                if (apps.Count == 0 || directory is null)
                {
                    if (_redirecting)
                        ProxiFyreService.Stop();
                    _redirecting = false;
                    if (apps.Count > 0)
                        log.Add("ProxiFyre kurulu değil: seçili uygulamalar tünele ALINMIYOR, yalnızca SOCKS5 proxy kullanılabilir");
                    return;
                }

                var dnsServer = settings.DnsThroughTunnel
                    ? (settings.Dns.Count > 0 ? settings.Dns[0] : TunnelInfo.BuiltInDns[0])
                    : null;
                ProxiFyreService.Apply(directory, ProxiFyreConfig.Build(apps, settings.SocksPort, dnsServer));
                _redirecting = true;
                log.Add($"Tünele alınan uygulamalar: {string.Join(", ", apps)}");
            }
            catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException)
            {
                _redirecting = false;
                log.Add($"Uygulama yönlendirme başlatılamadı: {e.Message}");
            }
        }
    }

    private void StopRedirector()
    {
        lock (_redirectorGate)
        {
            if (_redirecting)
                ProxiFyreService.Stop();
            _redirecting = false;
        }
    }

    private void LogOpenVpn(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        log.Add("openvpn: " + OpenVpnTimestamp().Replace(line, ""));
    }

    private static string? FindOpenVpn()
    {
        try
        {
            return OpenVpnBinary.Locate(null);
        }
        catch (UserError)
        {
            return null;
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
            throw new UserError($"127.0.0.1:{port} portu başka bir program tarafından kullanılıyor.");
        }
    }

    private static int FreeLoopbackPort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }

    private static void Kill(Process? process)
    {
        try
        {
            if (process is { HasExited: false })
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d ")]
    private static partial Regex OpenVpnTimestamp();
}
