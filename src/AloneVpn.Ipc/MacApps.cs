using System.Diagnostics;

namespace AloneVpn.Ipc;

/// <summary>
/// The applications installed on a Mac, as commands that start them. A
/// program has to be started through its executable rather than with `open`:
/// `open` asks the system to launch it, and what the system launches would
/// not carry the group that puts it in the tunnel.
/// </summary>
public static class MacApps
{
    public static IEnumerable<string> Directories() =>
    [
        "/Applications",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications"),
    ];

    public static List<DesktopApp> Installed()
    {
        var found = new Dictionary<string, DesktopApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directories())
        {
            if (!Directory.Exists(directory))
                continue;
            try
            {
                foreach (var bundle in Directory.EnumerateDirectories(directory, "*.app"))
                    if (ExecutablePath(bundle, ReadBundleExecutable(bundle)) is { } executable)
                        found.TryAdd(
                            Path.GetFileNameWithoutExtension(bundle),
                            new DesktopApp(Path.GetFileNameWithoutExtension(bundle), DesktopApps.Quote(executable)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // unreadable folder: not ours to report
            }
        }

        return found.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The program inside an .app bundle: the one its Info.plist names, else
    /// one called like the bundle, else the only file there is.
    /// </summary>
    public static string? ExecutablePath(string bundle, string? declaredName)
    {
        var folder = Path.Combine(bundle, "Contents", "MacOS");
        if (!Directory.Exists(folder))
            return null;

        foreach (var name in new[] { declaredName, Path.GetFileNameWithoutExtension(bundle) })
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/'))
                continue;
            var candidate = Path.Combine(folder, name);
            if (File.Exists(candidate))
                return candidate;
        }

        var files = Directory.GetFiles(folder);
        return files.Length == 1 ? files[0] : null;
    }

    /// <summary>CFBundleExecutable from the bundle's Info.plist, which may be in Apple's binary format: ask plutil.</summary>
    private static string? ReadBundleExecutable(string bundle)
    {
        var plist = Path.Combine(bundle, "Contents", "Info.plist");
        if (!File.Exists(plist))
            return null;
        try
        {
            var psi = new ProcessStartInfo("plutil")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "-extract", "CFBundleExecutable", "raw", "-o", "-", plist })
                psi.ArgumentList.Add(argument);

            using var process = Process.Start(psi);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
