using System.Security;
using AloneVpn.Ipc;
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

    // ---- connecting without being asked ---------------------------------

    /// <summary>Connect to the server used last whenever the app starts.</summary>
    [ObservableProperty] private bool _connectOnStart;

    /// <summary>Once per run of the app, whatever came of it.</summary>
    private bool _connectOnStartDone;

    partial void OnConnectOnStartChanged(bool value)
    {
        if (_settings.ConnectOnStart == value)
            return;
        _settings.ConnectOnStart = value;
        _settings.Save();
    }

    /// <summary>
    /// The first time the service has answered: connect if the user asked for
    /// that and nothing is connected. Never a second time, so that a "Bağlantıyı
    /// kes" stays what the user said until the app is started again.
    /// </summary>
    private async Task ConnectOnStartAsync()
    {
        if (_connectOnStartDone)
            return;
        _connectOnStartDone = true;

        if (!ConnectOnStart || Status is not { Phase: TunnelPhase.Disconnected })
            return;
        // Only the server "Bağlan" was last pressed for, and only when nothing has to be asked.
        var profile = Profiles.FirstOrDefault(p => p.Id == _settings.LastProfileId)?.Profile;
        if (profile is null || (profile.NeedsCredentials && !profile.HasCredentials))
            return;

        try
        {
            Status = await _client.CallAsync<StatusDto>(Methods.Connect, new ProfileIdRequest(profile.Id));
        }
        catch (ServiceErrorException e)
        {
            Error = e.Message;
        }
    }

    // ---- name lookups through the tunnel (Windows) ------------------------

    /// <summary>The service offers the choice; an older one, and other systems, do not.</summary>
    public bool CanChooseDns => Status?.TunnelDnsAvailable == true;

    /// <summary>What the switch shows: the service's answer, not what was last clicked.</summary>
    public bool DnsThroughTunnel
    {
        get => Status?.DnsThroughTunnel == true;
        set
        {
            if (Status is null || Status.DnsThroughTunnel == value)
                return;
            _ = SetDnsThroughTunnelAsync(value);
        }
    }

    private async Task SetDnsThroughTunnelAsync(bool on)
    {
        await GuardAsync(async () =>
            Status = await _client.CallAsync<StatusDto>(Methods.SetDns, new DnsRequest(on)));
        OnPropertyChanged(nameof(DnsThroughTunnel)); // a refusal puts the switch back
    }
}
