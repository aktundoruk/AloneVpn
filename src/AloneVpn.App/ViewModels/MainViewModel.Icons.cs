using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// The icons beside the names in the lists of programs (Windows). The service
/// knows a program only by its file name, so where the file is has to be found
/// here: from the program while it runs, from the file the user picked, or
/// from where it was seen last time (kept in the user's settings, so a closed
/// program still has its icon). A program never seen has none and shows its
/// first letter.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Icons already read, by file path; null for a file that has none.</summary>
    private readonly Dictionary<string, IImage?> _icons = new(StringComparer.OrdinalIgnoreCase);

    private static string PathKey(string entry) => entry.ToLowerInvariant();

    private string? KnownPath(string entry) =>
        _settings.AppPaths.TryGetValue(PathKey(entry), out var path) ? path : null;

    private void RememberPath(string entry, string path)
    {
        if (KnownPath(entry) == path)
            return;
        _settings.AppPaths[PathKey(entry)] = path;
        _settings.Save();
    }

    /// <summary>Gives the row its icon when one can be found; does nothing otherwise.</summary>
    /// <param name="path">Where the program is, when the caller already knows.</param>
    /// <param name="remember">Keep the place for next time (rows of the user's own list).</param>
    private async Task ShowIconAsync(AppRow row, string entry, string? path, bool remember)
    {
        if (!OperatingSystem.IsWindows() || entry.Contains(' '))
            return;

        try
        {
            path ??= await Task.Run(() => RunningPath(entry)) ?? KnownPath(entry);
            if (path is null)
                return;

            if (!_icons.TryGetValue(path, out var icon))
            {
                icon = await Task.Run(() => File.Exists(path) ? AppIcons.Load(path) : null);
                _icons[path] = icon;
            }

            if (icon is null)
                return;
            row.Icon = icon;
            if (remember)
                RememberPath(entry, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // no icon: the row keeps its letter
        }
    }

    /// <summary>The file of a running program with this executable name, if one can be asked.</summary>
    private static string? RunningPath(string executable)
    {
        string? found = null;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
                found ??= ProcessPath(process);
        }

        return found;
    }

    /// <summary>Where a process's program file is; null for one that may not be asked (another user's, a protected one).</summary>
    private static string? ProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
