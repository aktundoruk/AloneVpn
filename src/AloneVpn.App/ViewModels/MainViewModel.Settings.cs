using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// The "Ayarlar" tab: the few choices about how the app itself behaves.
/// Each takes effect the moment it is changed; there is nothing to save.
/// </summary>
public partial class MainViewModel
{
    private Func<bool>? _readStartWithSystem;
    private Action<bool>? _writeStartWithSystem;
    private bool _loadingSettings;

    /// <summary>Start the app, hidden beside the clock, when the user signs in to Windows.</summary>
    [ObservableProperty] private bool _startWithSystem;

    /// <summary>Closing the window leaves the app running beside the clock.</summary>
    [ObservableProperty] private bool _closeToTray = true;

    /// <summary>This system has a start-up list the app can put itself on (Windows).</summary>
    [ObservableProperty] private bool _canStartWithSystem;

    /// <summary>This system has a place beside the clock for the app to stay in (Windows).</summary>
    [ObservableProperty] private bool _hasBackgroundMode;

    /// <summary>Connects the start-up choice to wherever the system keeps it. Called before <see cref="Start"/>.</summary>
    internal void UseStartup(Func<bool> read, Action<bool> write)
    {
        _readStartWithSystem = read;
        _writeStartWithSystem = write;
        CanStartWithSystem = true;
        LoadStartWithSystem();
    }

    private void LoadStartWithSystem()
    {
        _loadingSettings = true;
        try
        {
            StartWithSystem = _readStartWithSystem?.Invoke() ?? false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            StartWithSystem = false;
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    partial void OnStartWithSystemChanged(bool value)
    {
        if (_loadingSettings || _writeStartWithSystem is null)
            return;
        try
        {
            _writeStartWithSystem(value);
            Error = "";
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            Error = "Başlangıç ayarı değiştirilemedi: " + e.Message;
            LoadStartWithSystem(); // show what is really the case
        }
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_settings.CloseToTray == value)
            return;
        _settings.CloseToTray = value;
        _settings.Save();
    }
}
