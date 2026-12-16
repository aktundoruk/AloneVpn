using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using AloneVpn.Config;
using AloneVpn.Ipc;
using AloneVpn.Linux;
using AloneVpn.Windows;

namespace AloneVpn.Service;

/// <summary>Everything the service owns while it runs.</summary>
internal sealed class ServiceRuntime : IDisposable
{
    private readonly TunnelEngine _engine;
    private readonly IDisposable _server;

    private ServiceRuntime(TunnelEngine engine, IDisposable server)
    {
        _engine = engine;
        _server = server;
    }

    public static ServiceRuntime Start(string data)
    {
        Directory.CreateDirectory(data);
        var log = new LogBuffer();
        var runDirectory = Path.Combine(data, "run");

        if (OperatingSystem.IsWindows())
        {
            var store = new ServiceStore(data, new DpapiProtector());
            var engine = new TunnelEngine(store, log, new WindowsTunnelPlatform(store, log, new WindowsConfig()), runDirectory);
            var server = new PipeControlServer(new ControlDispatcher(engine, store, log), log);
            try
            {
                server.Start();
            }
            catch (UnauthorizedAccessException)
            {
                // The pipe exists and belongs to someone else: usually the installed service.
                throw new UserError("the control pipe is already in use; is the AloneVpn service already running?");
            }
            log.Add("AloneVpn servisi başladı");
            return new ServiceRuntime(engine, server);
        }

        if (OperatingSystem.IsLinux())
        {
            var store = new ServiceStore(data, new FilePermissionProtector());
            var engine = new TunnelEngine(store, log, new LinuxTunnelPlatform(log, new LinuxConfig()), runDirectory);
            var server = new UnixControlServer(new ControlDispatcher(engine, store, log), log, Protocol.SocketPath);
            server.Start();
            log.Add("AloneVpn servisi başladı");
            return new ServiceRuntime(engine, server);
        }

        if (OperatingSystem.IsMacOS())
        {
            // Stored passwords rely on the root-only data directory, as on Linux.
            // Programs cannot be put into the tunnel one by one here, so a new install carries everything.
            var store = new ServiceStore(data, new FilePermissionProtector(), TunnelMode.AllTraffic);
            var platform = new Mac.MacTunnelPlatform(log, new WindowsConfig().SocksPort);
            var engine = new TunnelEngine(store, log, platform, runDirectory);
            var server = new UnixControlServer(new ControlDispatcher(engine, store, log), log, Protocol.SocketPath);
            server.Start();
            log.Add("AloneVpn servisi başladı");
            return new ServiceRuntime(engine, server);
        }

        throw new UserError("the background service is not available on this operating system");
    }

    public void Dispose()
    {
        _server.Dispose();
        _engine.Dispose();
    }
}

/// <summary>`alonevpn service run|install|uninstall` (and `scm`, which Windows itself invokes).</summary>
internal static class ServiceCommand
{
    public static int Run(string[] args)
    {
        var command = args.FirstOrDefault();
        if (OperatingSystem.IsWindows())
        {
            switch (command)
            {
                case "run":
                    return WindowsHost.RunInConsole(unprivileged: args.Contains("--unprivileged"));
                case "scm":
                    WindowsHost.RunUnderServiceManager();
                    return 0;
                case "install":
                    return WindowsHost.Install();
                case "uninstall":
                    return WindowsHost.Uninstall();
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            switch (command)
            {
                case "run":
                    return LinuxHost.Run();
                case "install":
                    return LinuxHost.Install();
                case "uninstall":
                    return LinuxHost.Uninstall();
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            switch (command)
            {
                case "run":
                    return MacHost.Run();
                case "install":
                    return MacHost.Install();
                case "uninstall":
                    return MacHost.Uninstall();
            }
        }
        else
        {
            throw new UserError("the background service is not available on this operating system");
        }

        throw new UserError("usage: alonevpn service run|install|uninstall");
    }

    // ---- macOS: a launchd daemon (NOT YET RUN ON A MAC) --------------------

    [SupportedOSPlatform("macos")]
    private static class MacHost
    {
        private const string Label = "com.alonevpn.service";
        private const string PlistPath = "/Library/LaunchDaemons/" + Label + ".plist";
        private const string InstallDirectory = "/usr/local/lib/alonevpn";
        private const string LogPath = "/var/log/alonevpn.log";

        private static string DataDirectory =>
            Environment.GetEnvironmentVariable("ALONEVPN_DATA_DIR") is { Length: > 0 } path ? path : "/var/db/alonevpn";

        private static string InstalledProgram => Path.Combine(InstallDirectory, "alonevpn");

        private static string Plist =>
            $"""
             <?xml version="1.0" encoding="UTF-8"?>
             <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
             <plist version="1.0">
             <dict>
                 <key>Label</key>
                 <string>{Label}</string>
                 <key>ProgramArguments</key>
                 <array>
                     <string>{InstalledProgram}</string>
                     <string>service</string>
                     <string>run</string>
                 </array>
                 <key>RunAtLoad</key>
                 <true/>
                 <key>KeepAlive</key>
                 <true/>
                 <key>StandardOutPath</key>
                 <string>{LogPath}</string>
                 <key>StandardErrorPath</key>
                 <string>{LogPath}</string>
             </dict>
             </plist>

             """;

        public static int Run()
        {
            RequireRoot();
            Directory.CreateDirectory(DataDirectory);
            // Profiles hold private keys and the store holds passwords: root only.
            File.SetUnixFileMode(DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            using var runtime = ServiceRuntime.Start(DataDirectory);
            Console.WriteLine("alonevpn: service running");
            WaitForStopSignal();
            Console.WriteLine("alonevpn: stopping");
            return 0;
        }

        /// <summary>
        /// Copies this program to /usr/local/lib, registers a launchd daemon
        /// and starts it. Running it again updates an existing install.
        /// </summary>
        public static int Install()
        {
            RequireRoot();
            var source = Environment.ProcessPath ?? throw new UserError("cannot determine the path of this program");

            Sys.Capture(["launchctl", "bootout", $"system/{Label}"]); // an existing install
            Directory.CreateDirectory(InstallDirectory);
            // The openvpn AloneVpn carries and its DNS script sit beside this program; they go
            // along, so that root runs only files root owns (not ones in a user-writable folder).
            // In AloneVpn.app the script is a resource (Contents/Resources) beside Contents/MacOS.
            var here = Path.GetDirectoryName(source) ?? ".";
            var script = Mac.MacTunnelPlatform.DnsUpdownScript;
            var files = new[]
            {
                (source, InstalledProgram),
                (Path.Combine(here, "openvpn"), Path.Combine(InstallDirectory, "openvpn")),
                (File.Exists(Path.Combine(here, script)) ? Path.Combine(here, script) : Path.Combine(here, "..", "Resources", script),
                    Path.Combine(InstallDirectory, script)),
            };
            foreach (var (from, to) in files)
            {
                if (!File.Exists(from))
                    continue;
                if (Path.GetFullPath(from) != to)
                    File.Copy(from, to, overwrite: true);
                File.SetUnixFileMode(to,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            File.WriteAllText(PlistPath, Plist);
            // launchd refuses a daemon description that others could have written.
            File.SetUnixFileMode(PlistPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            // Right after bootout launchd may still be tearing the old job down and
            // refuses the new one ("Input/output error"); it is ready a moment later.
            for (var attempt = 1; ; attempt++)
            {
                var bootstrap = Sys.Capture(["launchctl", "bootstrap", "system", PlistPath]);
                if (bootstrap.ExitCode == 0)
                    break;
                if (attempt == 10)
                    throw new UserError($"launchctl bootstrap failed: {(bootstrap.Stderr + bootstrap.Stdout).Trim()}");
                Thread.Sleep(500);
            }
            Console.WriteLine($"alonevpn: service installed and running ({InstalledProgram})");
            return 0;
        }

        public static int Uninstall()
        {
            RequireRoot();
            if (!File.Exists(PlistPath))
            {
                Console.WriteLine("alonevpn: service is not installed");
                return 0;
            }

            Sys.Capture(["launchctl", "bootout", $"system/{Label}"]);
            File.Delete(PlistPath);
            Console.WriteLine("alonevpn: service removed (profiles and settings were kept)");
            return 0;
        }

        private static void RequireRoot()
        {
            if (!Environment.IsPrivilegedProcess)
                throw new UserError("this command needs root (use sudo)");
        }
    }

    /// <summary>Blocks until Ctrl+C or a termination request, then lets the caller clean up.</summary>
    private static void WaitForStopSignal()
    {
        using var stop = new ManualResetEventSlim();
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            stop.Set();
        }

        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        stop.Wait();
    }

    // ---- Linux: a systemd service ---------------------------------------

    [SupportedOSPlatform("linux")]
    private static class LinuxHost
    {
        private const string Unit = "alonevpn.service";
        private const string UnitPath = "/etc/systemd/system/" + Unit;
        private const string InstallDirectory = "/usr/local/lib/alonevpn";
        private const string Shortcut = "/usr/local/bin/alonevpn";
        // ALONEVPN_DATA_DIR lets a test run a service next to an installed one.
        private static string DataDirectory =>
            Environment.GetEnvironmentVariable("ALONEVPN_DATA_DIR") is { Length: > 0 } path ? path : "/var/lib/alonevpn";

        private static string InstalledProgram => Path.Combine(InstallDirectory, "alonevpn");

        // KillMode=process: programs started inside the tunnel are children of the
        // service; stopping or updating the service must not close the user's programs.
        private static string UnitText =>
            $"""
             [Unit]
             Description=AloneVpn - an OpenVPN tunnel only for chosen programs
             After=network-online.target
             Wants=network-online.target

             [Service]
             ExecStart={InstalledProgram} service run
             KillMode=process
             Restart=on-failure

             [Install]
             WantedBy=multi-user.target

             """;

        public static int Run()
        {
            RequireRoot();
            Directory.CreateDirectory(DataDirectory);
            // Profiles hold private keys and the store holds passwords: root only.
            File.SetUnixFileMode(DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            using var runtime = ServiceRuntime.Start(DataDirectory);
            Console.WriteLine("alonevpn: service running");
            WaitForStopSignal();
            Console.WriteLine("alonevpn: stopping");
            return 0;
        }

        /// <summary>
        /// Copies this program to /usr/local/lib, registers a systemd unit and
        /// starts it. Running it again updates an existing install.
        /// </summary>
        public static int Install()
        {
            RequireRoot();
            var source = Environment.ProcessPath ?? throw new UserError("cannot determine the path of this program");

            Sys.Capture(["systemctl", "stop", Unit]); // an existing install: its file would be busy
            Directory.CreateDirectory(InstallDirectory);
            if (Path.GetFullPath(source) != InstalledProgram)
                File.Copy(source, InstalledProgram, overwrite: true);
            File.SetUnixFileMode(InstalledProgram,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

            // `alonevpn` on the PATH, unless something that is not ours already has that name.
            var existing = new FileInfo(Shortcut);
            if (!existing.Exists || existing.LinkTarget is not null)
            {
                File.Delete(Shortcut);
                File.CreateSymbolicLink(Shortcut, InstalledProgram);
            }

            File.WriteAllText(UnitPath, UnitText);
            Sys.Check(["systemctl", "daemon-reload"]);
            Sys.Check(["systemctl", "enable", "--now", Unit]);
            Console.WriteLine($"alonevpn: service installed and running ({InstalledProgram})");
            return 0;
        }

        public static int Uninstall()
        {
            RequireRoot();
            if (!File.Exists(UnitPath))
            {
                Console.WriteLine("alonevpn: service is not installed");
                return 0;
            }

            Sys.Capture(["systemctl", "disable", "--now", Unit]);
            File.Delete(UnitPath);
            Sys.Capture(["systemctl", "daemon-reload"]);
            if (new FileInfo(Shortcut).LinkTarget == InstalledProgram)
                File.Delete(Shortcut);
            Console.WriteLine("alonevpn: service removed (profiles and settings were kept)");
            return 0;
        }

        private static void RequireRoot()
        {
            if (!Environment.IsPrivilegedProcess)
                throw new UserError("this command needs root (use sudo)");
        }
    }

    // ---- Windows: a Windows service ---------------------------------------

    [SupportedOSPlatform("windows")]
    private static class WindowsHost
    {
        private const string Name = "AloneVpnService";
        private const string SystemSid = "*S-1-5-18";
        private const string AdministratorsSid = "*S-1-5-32-544";
        private const string UsersSid = "*S-1-5-32-545";

        private static string ProgramData => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AloneVpn");

        private static string DataDirectory => Path.Combine(ProgramData, "service");

        private static string InstallDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AloneVpn");

        public static void RunUnderServiceManager() => ServiceBase.Run(new WindowsService());

        /// <summary>
        /// Runs the service in the foreground of a terminal, for development.
        /// With --unprivileged it needs no administrator rights and keeps its data
        /// in the user's own folder: profiles, programs and the control protocol
        /// all work, only the tunnel itself cannot come up.
        /// </summary>
        public static int RunInConsole(bool unprivileged)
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

            using var runtime = ServiceRuntime.Start(data);
            Console.WriteLine("alonevpn: service running in this window; press Ctrl+C to stop");
            WaitForStopSignal();
            Console.WriteLine("alonevpn: stopping");
            return 0;
        }

        /// <summary>
        /// Copies this program to Program Files, registers it as an automatic
        /// service and starts it. Running it again updates an existing install.
        /// </summary>
        public static int Install()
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

        public static int Uninstall()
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
}
