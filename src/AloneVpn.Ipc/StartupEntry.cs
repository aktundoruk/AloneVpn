using System.Runtime.Versioning;
using Microsoft.Win32;

namespace AloneVpn.Ipc;

/// <summary>
/// Whether the app starts when the user signs in to Windows. This is the
/// user's own "Run" list in the registry: no administrator rights, it applies
/// to that user only, and it shows up in Task Manager's startup page, where
/// the user can also switch it off. The entry starts the app with
/// <see cref="BackgroundArgument"/>, so it comes up beside the clock without
/// opening its window.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class StartupEntry(string valueName = "AloneVpn")
{
    public const string BackgroundArgument = "--background";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The command line stored for <paramref name="executable"/>.</summary>
    public static string CommandFor(string executable) => $"\"{executable}\" {BackgroundArgument}";

    /// <summary>
    /// True when the entry exists and starts this very program. An entry left
    /// behind by a copy in another folder does not count: it would start that
    /// copy, or nothing.
    /// </summary>
    public bool IsEnabledFor(string executable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(valueName) is string command
               && command.Equals(CommandFor(executable), StringComparison.OrdinalIgnoreCase);
    }

    public void Enable(string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        key.SetValue(valueName, CommandFor(executable), RegistryValueKind.String);
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }
}
