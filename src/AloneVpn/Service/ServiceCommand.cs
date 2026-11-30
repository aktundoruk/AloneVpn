using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using AloneVpn.Config;

namespace AloneVpn.Service;

/// <summary>Everything the service owns while it runs.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ServiceRuntime : IDisposable
{
    private readonly TunnelEngine _engine;
    private readonly PipeControlServer _server;

    private ServiceRuntime(TunnelEngine engine, PipeControlServer server)
    {
        _engine = engine;
        _server = server;
    }

    public static ServiceRuntime Start(string data)
    {
        Directory.CreateDirectory(data);

        var log = new LogBuffer();
        var store = new ServiceStore(data, new DpapiProtector());
        var engine = new TunnelEngine(store, log, new WindowsConfig(), Path.Combine(data, "run"));
        var server = new PipeControlServer(new ControlDispatcher(engine, store, log), log);
        server.Start();
        log.Add("AloneVpn servisi başladı");
        return new ServiceRuntime(engine, server);
    }

    public void Dispose()
    {
        _server.Dispose();
        _engine.Dispose();
    }
}

/// <summary>`alonevpn service run|scm|install|uninstall`.</summary>
[SupportedOSPlatform("windows")]
internal static class ServiceCommand
{
    public const string Name = "AloneVpnService";

    private const string SystemSid = "*S-1-5-18";
    private const string AdministratorsSid = "*S-1-5-32-544";
    private const string UsersSid = "*S-1-5-32-545";

    private static string ProgramData => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AloneVpn");

    public static string DataDirectory => Path.Combine(ProgramData, "service");

    private static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AloneVpn");

    public static int Run(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "run":
                return RunInConsole(unprivileged: args.Contains("--unprivileged"));
            case "scm":
                ServiceBase.Run(new WindowsService());
                return 0;
            case "install":
                return Install();
            case "uninstall":
                return Uninstall();
            default:
                throw new UserError("usage: alonevpn service run|install|uninstall");
        }
    }

    /// <summary>
    /// Runs the service in the foreground of a terminal, for development.
    /// With --unprivileged it needs no administrator rights and keeps its data
    /// in the user's own folder: profiles, programs and the control protocol
    /// all work, only the tunnel itself cannot come up.
    /// </summary>
    private static int RunInConsole(bool unprivileged)
    {
        string data;
        if (unprivileged)
        {
            data = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AloneVpn", "dev-service");
        }
        else
        {
            RequireAdministrator();
            data = DataDirectory;
        }

        using var stop = new ManualResetEventSlim();
        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
        {
            context.Cancel = true;
            stop.Set();
        });

        using var runtime = ServiceRuntime.Start(data);
        Console.WriteLine("alonevpn: service running in this window; press Ctrl+C to stop");
        stop.Wait();
        Console.WriteLine("alonevpn: stopping");
        return 0;
    }

    /// <summary>
    /// Copies this program to Program Files, registers it as an automatic
    /// service and starts it. Running it again updates an existing install.
    /// </summary>
    private static int Install()
    {
        RequireAdministrator();
        var source = Environment.ProcessPath ?? throw new UserError("cannot determine the path of this program");
        var target = Path.Combine(InstallDirectory, "alonevpn.exe");

        var existed = StopIfInstalled();
        Directory.CreateDirectory(InstallDirectory);
        if (!string.Equals(Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, overwrite: true);

        if (!existed)
            Sys.Check(["sc.exe", "create", Name, "binPath=", $"\"{target}\" service scm",
                "start=", "auto", "DisplayName=", "AloneVpn"]);
        else
            Sys.Check(["sc.exe", "config", Name, "binPath=", $"\"{target}\" service scm", "start=", "auto"]);
        Sys.Capture(["sc.exe", "description", Name,
            "Keeps the AloneVpn tunnel and routes only the chosen programs through it."]);

        SecureDataDirectories();

        using var service = new ServiceController(Name);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
        Console.WriteLine($"alonevpn: service installed and running ({target})");
        return 0;
    }

    private static int Uninstall()
    {
        RequireAdministrator();
        if (!StopIfInstalled())
        {
            Console.WriteLine("alonevpn: service is not installed");
            return 0;
        }

        Sys.Check(["sc.exe", "delete", Name]);
        Console.WriteLine("alonevpn: service removed (profiles and settings were kept)");
        return 0;
    }

    /// <summary>Stops the service when it exists; returns whether it exists.</summary>
    private static bool StopIfInstalled()
    {
        if (ServiceController.GetServices().All(s => s.ServiceName != Name))
            return false;

        using var service = new ServiceController(Name);
        if (service.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        return true;
    }

    /// <summary>
    /// The service trusts what it finds in its data directory, so ordinary
    /// users must not be able to write there, nor to replace the directory
    /// through its parent. Profiles hold private keys: users may not read them.
    /// </summary>
    private static void SecureDataDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Sys.Check(["icacls.exe", ProgramData, "/setowner", AdministratorsSid, "/T", "/C", "/Q"]);
        Sys.Check(["icacls.exe", ProgramData, "/inheritance:r",
            "/grant:r", $"{SystemSid}:(OI)(CI)F", $"{AdministratorsSid}:(OI)(CI)F", $"{UsersSid}:(OI)(CI)RX", "/Q"]);
        Sys.Check(["icacls.exe", DataDirectory, "/inheritance:r",
            "/grant:r", $"{SystemSid}:(OI)(CI)F", $"{AdministratorsSid}:(OI)(CI)F", "/Q"]);
    }

    private static void RequireAdministrator()
    {
        if (!Environment.IsPrivilegedProcess)
            throw new UserError("this command needs an administrator terminal");
    }

    private sealed class WindowsService : ServiceBase
    {
        private ServiceRuntime? _runtime;

        public WindowsService()
        {
            ServiceName = Name;
            CanStop = true;
            CanShutdown = true;
        }

        protected override void OnStart(string[] args) => _runtime = ServiceRuntime.Start(DataDirectory);

        protected override void OnStop()
        {
            _runtime?.Dispose();
            _runtime = null;
        }

        protected override void OnShutdown() => OnStop();
    }
}
