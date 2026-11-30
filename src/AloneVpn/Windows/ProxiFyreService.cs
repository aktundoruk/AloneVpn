using System.Runtime.Versioning;
using Microsoft.Win32;

namespace AloneVpn.Windows;

/// <summary>Finds the installed ProxiFyre and controls its Windows service.</summary>
[SupportedOSPlatform("windows")]
internal static class ProxiFyreService
{
    public const string ServiceName = "ProxiFyreService";

    /// <summary>Directory of ProxiFyre.exe, where it reads app-config.json; null when not installed.</summary>
    public static string? InstallDirectory()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
        var exe = ProxiFyreConfig.ExecutableFromImagePath(key?.GetValue("ImagePath") as string);
        return exe is not null && File.Exists(exe) ? Path.GetDirectoryName(exe) : null;
    }

    /// <summary>Writes the configuration and (re)starts the service so it takes effect.</summary>
    public static void Apply(string installDirectory, string configJson)
    {
        var path = Path.Combine(installDirectory, "app-config.json");

        // Keep a configuration that somebody else wrote, once.
        var backup = path + ".before-alonevpn";
        if (File.Exists(path) && !File.Exists(backup)
            && !File.ReadAllText(path).Contains($"\"{ProxiFyreConfig.RuleId}\"", StringComparison.Ordinal))
            File.Copy(path, backup);

        File.WriteAllText(path, configJson);
        Stop();
        var started = Sys.Capture(["net.exe", "start", ServiceName]);
        if (started.ExitCode != 0)
            throw new UserError(
                $"could not start {ServiceName}: {(started.Stderr + started.Stdout).Trim()}");
    }

    public static void Stop() => Sys.Capture(["net.exe", "stop", ServiceName]);
}
