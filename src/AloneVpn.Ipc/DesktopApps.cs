using System.Text;

namespace AloneVpn.Ipc;

/// <summary>An installed desktop application: what the menu calls it and how it is started.</summary>
public sealed record DesktopApp(string Name, string CommandLine);

/// <summary>
/// Reads the applications a Linux desktop knows about (freedesktop.org
/// ".desktop" files) and turns their command lines into arguments.
/// </summary>
public static class DesktopApps
{
    /// <summary>Where desktop entries are installed: system, per-user, Flatpak and Snap.</summary>
    public static IEnumerable<string> Directories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            "/usr/share/applications",
            "/usr/local/share/applications",
            Path.Combine(home, ".local/share/applications"),
            "/var/lib/flatpak/exports/share/applications",
            Path.Combine(home, ".local/share/flatpak/exports/share/applications"),
            "/var/lib/snapd/desktop/applications",
        ];
    }

    /// <summary>All applications a menu would show, one per name, sorted by name.</summary>
    public static List<DesktopApp> Installed()
    {
        var found = new Dictionary<string, DesktopApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directories())
        {
            if (!Directory.Exists(directory))
                continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*.desktop"))
            {
                try
                {
                    if (Parse(File.ReadAllText(file)) is { } app)
                        found.TryAdd(app.Name, app);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // unreadable entry: not ours to report
                }
            }
        }

        return found.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The application described by a .desktop file, or null if a menu would not show it.</summary>
    public static DesktopApp? Parse(string desktopFile)
    {
        string? name = null, exec = null;
        var type = "Application";
        var hidden = false;
        var inEntry = false;

        foreach (var raw in desktopFile.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inEntry = line == "[Desktop Entry]"; // other groups describe extra actions
                continue;
            }

            var equals = line.IndexOf('=');
            if (!inEntry || equals <= 0 || line[0] == '#')
                continue;

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            switch (key)
            {
                case "Name": name ??= value; break;
                case "Exec": exec ??= value; break;
                case "Type": type = value; break;
                case "NoDisplay" or "Hidden" or "Terminal" when value == "true": hidden = true; break;
            }
        }

        if (hidden || type != "Application" || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exec))
            return null;

        var command = string.Join(' ', SplitCommandLine(exec).Where(a => !IsFieldCode(a)).Select(Quote));
        return command.Length == 0 ? null : new DesktopApp(name, command);
    }

    /// <summary>
    /// Splits a command line into arguments the way a desktop entry (and, for
    /// plain cases, a shell) does: spaces separate, double or single quotes
    /// group, a backslash keeps the next character. Nothing is expanded.
    /// </summary>
    public static List<string> SplitCommandLine(string commandLine)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        var started = false;
        char quote = '\0';

        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else if (c == '\\' && quote == '"' && i + 1 < commandLine.Length)
                    current.Append(commandLine[++i]);
                else
                    current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                started = true;
            }
            else if (c == '\\' && i + 1 < commandLine.Length)
            {
                current.Append(commandLine[++i]);
                started = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started || current.Length > 0)
                    arguments.Add(current.ToString());
                current.Clear();
                started = false;
            }
            else
            {
                current.Append(c);
            }
        }

        if (started || current.Length > 0)
            arguments.Add(current.ToString());
        return arguments;
    }

    /// <summary>%f, %U and the like stand for files or URLs the menu would pass; there are none here.</summary>
    private static bool IsFieldCode(string argument) =>
        argument.Length == 2 && argument[0] == '%' && char.IsAsciiLetter(argument[1]);

    internal static string Quote(string argument) =>
        argument.Length > 0 && argument.All(c => char.IsAsciiLetterOrDigit(c) || "_.,:/=+-@%".Contains(c))
            ? argument
            : "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
