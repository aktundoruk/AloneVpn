using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AloneVpn.Ipc;
using AloneVpn.OpenVpn;

namespace AloneVpn.Service;

/// <summary>What the control protocol needs from the tunnel; lets the protocol be tested without OpenVPN.</summary>
internal interface ITunnelController
{
    StatusDto Status();
    void Connect(string profileId);
    void Disconnect();

    /// <summary>
    /// Chooses what the tunnel carries. The choice is kept; a tunnel that is up
    /// is rebuilt for it in the background, so this returns at once.
    /// </summary>
    void SetMode(TunnelMode mode);

    /// <summary>The list of tunnelled programs changed; apply it if a tunnel is up.</summary>
    void AppsChanged();

    /// <summary>Starts a program inside the tunnel (systems where programs are launched into it).</summary>
    void Launch(CallerIdentity? caller, LaunchRequest request);
}

/// <summary>
/// Runs one tunnel at a time. OpenVPN is driven through its management
/// interface: it starts paused, reports state changes there and asks there
/// for credentials. What is specific to the operating system lives in
/// <see cref="ITunnelPlatform"/>.
/// </summary>
internal sealed partial class TunnelEngine(ServiceStore store, LogBuffer log, ITunnelPlatform platform, string runDirectory)
    : ITunnelController, IDisposable
{
    private sealed class Session(ProfileDto profile, TunnelMode mode)
    {
        public ProfileDto Profile { get; } = profile;

        /// <summary>What this OpenVPN was started to carry; it cannot change while it runs.</summary>
        public TunnelMode Mode { get; } = mode;
        public Process? OpenVpn;
        public ManagementClient? Management;
        public Task Completion = Task.CompletedTask;
        public volatile bool StopRequested;
        public string? Error;
    }

    private static readonly string Version =
        typeof(TunnelEngine).Assembly.GetName().Version?.ToString(3) ?? "0";

    private readonly Lock _gate = new();
    private readonly TunnelMetrics _metrics = new(platform, () => DateTimeOffset.UtcNow);
    private TunnelPhase _phase = TunnelPhase.Disconnected;
    private Session? _session;
    private string? _tunnelAddress;
    private DateTimeOffset? _since;
    private string? _lastError;

    /// <summary>Rebuilds of the tunnel after a change of mode, one after the other.</summary>
    private Task _switching = Task.CompletedTask;
    private int _stopRequests;

    public StatusDto Status()
    {
        StatusDto status;
        lock (_gate)
        {
            status = new StatusDto(
                _phase, _session?.Profile.Id, _session?.Profile.Name, _tunnelAddress, _since, _lastError,
                platform.SocksPort,
                EngineInstalled: FindOpenVpn() is not null,
                platform.RedirectorInstalled,
                platform.RedirectorActive,
                Version,
                platform.LaunchesApps,
                Mode: Mode(),
                FullTunnelAvailable: platform.SupportsFullTunnel);
        }

        // Measured outside the lock (it may wait on the system), and only while
        // there is a tunnel and somebody is asking.
        return status.Phase == TunnelPhase.Connected
            ? status with { Metrics = _metrics.Snapshot() }
            : status;
    }

    public void Connect(string profileId)
    {
        lock (_gate)
        {
            if (_phase != TunnelPhase.Disconnected)
                throw new UserError("Zaten bağlı ya da bağlanıyor.");

            var (profile, config, username, password) = store.Open(profileId);
            if (config.NeedsCredentials && (username is null || password is null))
                throw new UserError("Bu profil için kullanıcı adı ve parola gerekli.");
            var openvpn = FindOpenVpn() ?? throw new UserError("OpenVPN bulunamadı. Önce OpenVPN'i kurun.");
            platform.CheckReady();

            var session = new Session(profile, Mode());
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
        // Counted so a rebuild in progress notices that the user no longer wants a tunnel.
        Interlocked.Increment(ref _stopRequests);
        Stop();
    }

    private void Stop()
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

    /// <summary>The stored choice, as far as this system can honour it.</summary>
    private TunnelMode Mode() => platform.SupportsFullTunnel ? store.Mode() : TunnelMode.SelectedApps;

    public void SetMode(TunnelMode mode)
    {
        if (mode == TunnelMode.AllTraffic && !platform.SupportsFullTunnel)
            throw new UserError("Tüm trafiği VPN'den geçirme bu sistemde henüz desteklenmiyor.");

        lock (_gate)
        {
            if (store.Mode() == mode)
                return;
            store.SetMode(mode);
            log.Add(mode == TunnelMode.AllTraffic
                ? "Kip: tüm trafik VPN'den geçecek"
                : "Kip: yalnızca seçili uygulamalar VPN'den geçecek");

            // OpenVPN sets up the routing when it starts, so a tunnel that is up has to be
            // started again. Queued, so quick changes of mind are applied in order.
            if (_session is { StopRequested: false })
                _switching = _switching.ContinueWith(_ => Reconnect(), TaskScheduler.Default);
        }
    }

    /// <summary>Ends the running tunnel and starts it again for the mode chosen now.</summary>
    private void Reconnect()
    {
        string profileId;
        int stopRequests;
        lock (_gate)
        {
            // Nothing to do when the user disconnected meanwhile, or an earlier
            // rebuild already started this tunnel with the right mode.
            if (_session is not { StopRequested: false } session || session.Mode == Mode())
                return;
            profileId = session.Profile.Id;
            stopRequests = _stopRequests;
        }

        log.Add("Kip değişti; bağlantı yeniden kuruluyor");
        Stop();
        try
        {
            // "Disconnect" pressed while the old tunnel was going down wins over the rebuild.
            if (Volatile.Read(ref _stopRequests) == stopRequests)
                Connect(profileId);
        }
        catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException)
        {
            var error = $"Kip değişince bağlantı yeniden kurulamadı: {e.Message}";
            lock (_gate)
                _lastError = error;
            log.Add(error);
        }
    }

    public void AppsChanged()
    {
        if (IsTunnelUp())
            Task.Run(platform.AppsChanged);
    }

    public void Launch(CallerIdentity? caller, LaunchRequest request)
    {
        if (!IsTunnelUp())
            throw new UserError("Önce bağlanın; tünel açık değilken program başlatılamaz.");
        platform.Launch(caller, request);
    }

    public void Dispose() => Disconnect();

    private bool IsTunnelUp()
    {
        lock (_gate)
            return _phase is TunnelPhase.Connected or TunnelPhase.Reconnecting;
    }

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
            WritePrivate(configPath, config.Text);
            WritePrivate(secretPath, secret);
            var port = FreeLoopbackPort();

            platform.BeforeStart();
            var psi = new ProcessStartInfo(openvpn)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = runDirectory,
            };
            foreach (var arg in platform.OpenVpnArguments(openvpn, configPath, port, secretPath, session.Mode))
                psi.ArgumentList.Add(arg);

            using var process = Sys.Start(psi);
            session.OpenVpn = process;
            process.OutputDataReceived += (_, e) => LogOpenVpn(e.Data, secret);
            process.ErrorDataReceived += (_, e) => LogOpenVpn(e.Data, secret);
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
            try
            {
                platform.AfterStop();
            }
            catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException)
            {
                log.Add($"Temizlik sırasında hata: {e.Message}");
            }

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
    private async Task<ManagementClient> AttachAsync(Process process, int port, string secret)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (process.HasExited)
                throw new UserError("OpenVPN başlatılamadı; ayrıntı için günlüğe bakın.");
            try
            {
                return await ManagementClient.ConnectAsync(port, secret, CancellationToken.None, log.Add);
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
                TunnelUp(session, management, address);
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

    private void TunnelUp(Session session, ManagementClient management, string address)
    {
        lock (_gate)
        {
            if (session.StopRequested)
                return;
            _tunnelAddress = address;
            _since = DateTimeOffset.Now;
            _phase = TunnelPhase.Connected;
        }

        _metrics.Reset();
        try
        {
            platform.TunnelUp(address);
        }
        catch (UserError e)
        {
            session.Error = e.Message;
            management.RequestExit();
        }
    }

    private void TunnelDown(Session session)
    {
        platform.TunnelDown();
        lock (_gate)
        {
            if (session.StopRequested)
                return;
            _tunnelAddress = null;
            _phase = TunnelPhase.Reconnecting;
        }

        log.Add("Tünel koptu; yeniden bağlanılıyor");
    }

    private void LogOpenVpn(string? line, string secret)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        log.Add("openvpn: " + ForLog(line, secret));
    }

    /// <summary>
    /// A line of OpenVPN's output as the log may show it. OpenVPN prints every management
    /// command it is given, and a line it takes for one although it was the interface
    /// password (see <see cref="ManagementClient"/>) is printed whole; the log is readable
    /// by every user of the machine, and that password opens the running OpenVPN.
    /// </summary>
    internal static string ForLog(string line, string secret) =>
        OpenVpnTimestamp().Replace(line, "").Replace(secret, "***");

    /// <summary>
    /// The profile may hold a private key and the other file the management
    /// password: on Unix they are created readable by root alone (OpenVPN warns
    /// about anything looser), not merely kept in a root-only directory.
    /// </summary>
    private static void WritePrivate(string path, string text)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, text);
            return;
        }

        File.Delete(path); // the mode below applies only to a file being created
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        using var writer = new StreamWriter(stream);
        writer.Write(text);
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
