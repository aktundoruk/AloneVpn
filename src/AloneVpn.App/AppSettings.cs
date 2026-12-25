using System.Text.Json;

namespace AloneVpn.App;

/// <summary>
/// The few choices that belong to the person using the window rather than to
/// the service: kept in their own profile folder, readable text. Losing the
/// file only brings the defaults back.
/// </summary>
internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private string? _path;

    /// <summary>Look for a newer version when the window opens, and once a day while it stays open.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>A version the user chose not to be reminded of. A later one is announced again.</summary>
    public string? SkippedVersion { get; set; }

    /// <summary>Closing the window leaves the app running beside the clock instead of ending it (Windows).</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>The user has been told once what closing the window does.</summary>
    public bool CloseNoticeShown { get; set; }

    /// <summary>Connect to <see cref="LastProfileId"/> when the app starts, without being asked.</summary>
    public bool ConnectOnStart { get; set; }

    /// <summary>The server "Bağlan" was last pressed for: the one offered first, and the one connected to on start.</summary>
    public string? LastProfileId { get; set; }

    /// <summary>
    /// Programs the user switched off on the list without removing them. The
    /// service knows nothing of these: its list holds only what is in the tunnel.
    /// </summary>
    public List<string> PausedApps { get; set; } = [];

    /// <summary>Where a listed program was last seen (file name to full path), so its icon can be shown while it is closed.</summary>
    public Dictionary<string, string> AppPaths { get; set; } = [];

    private static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AloneVpn", "settings.json");

    /// <summary>Settings that are never written anywhere, for the demo mode.</summary>
    public static AppSettings InMemory() => new();

    public static AppSettings Load()
    {
        var path = DefaultPath;
        AppSettings? settings = null;
        try
        {
            if (File.Exists(path))
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // unreadable: start from the defaults
        }

        settings ??= new AppSettings();
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        if (_path is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the choice then lasts only until the window closes
        }
    }
}
