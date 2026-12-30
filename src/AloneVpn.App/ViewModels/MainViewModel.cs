using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using AloneVpn.Ipc;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// The whole window. The app holds no VPN logic: it shows what the background
/// service reports once a second and sends it the user's commands.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private const int MaxLogLines = 400;

    private readonly ControlClient _client;

    public MainViewModel() : this(new ControlClient())
    {
    }

    /// <param name="client">The channel to the service; a stand-in with canned answers for screenshots.</param>
    public MainViewModel(ControlClient client) => _client = client;
    private readonly List<string> _logLines = [];
    private DispatcherTimer? _timer;
    private long _logCursor;
    private bool _listsLoaded;
    private bool _refreshing;

    /// <summary>Asks the user for a profile file; returns its name and text. Set by the window.</summary>
    public Func<Task<(string Name, string Content)?>>? PickProfile { get; set; }

    /// <summary>Asks the user for a program; returns the file's path (or only its name where there is no path). Set by the window.</summary>
    public Func<Task<string?>>? PickExecutable { get; set; }

    public ObservableCollection<ProfileItem> Profiles { get; } = [];
    public ObservableCollection<TunnelledApp> Apps { get; } = [];
    public ObservableCollection<AvailableApp> RunningApps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StatusTitle), nameof(StatusDetail), nameof(CanUseService),
        nameof(TrayState), nameof(IsTunnelWanted), nameof(PanelDetail))]
    private bool _serviceAvailable = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StatusTitle), nameof(StatusDetail), nameof(ConnectButtonText), nameof(IsConnected),
        nameof(IsTransitioning), nameof(ShowCredentials), nameof(CanChooseProfile),
        nameof(RedirectorMissing), nameof(EngineMissing), nameof(ProxyHint),
        nameof(DnsThroughTunnel), nameof(CanChooseDns), nameof(TrayState), nameof(IsTunnelWanted),
        nameof(PanelDetail))]
    private StatusDto? _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCredentials), nameof(PasswordHint), nameof(PanelDetail))]
    private ProfileItem? _selectedProfile;

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _logText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _notice = "";

    public bool HasError => Error.Length > 0;
    public bool HasNotice => Notice.Length > 0;
    public bool CanUseService => ServiceAvailable;

    public bool IsConnected => Status?.Phase == TunnelPhase.Connected;

    public bool IsTransitioning => Status?.Phase is
        TunnelPhase.Connecting or TunnelPhase.Reconnecting or TunnelPhase.Disconnecting;

    public bool CanChooseProfile => Status?.Phase == TunnelPhase.Disconnected;
    public bool RedirectorMissing => Status is { RedirectorInstalled: false };
    public bool EngineMissing => Status is { EngineInstalled: false };

    /// <summary>Setup brings OpenVPN along on Windows and macOS; on Linux it is the distribution's package.</summary>
    public bool SetupBringsEngine => !OperatingSystem.IsLinux();

    public string EngineMissingText => SetupBringsEngine
        ? "Bağlanmak için gereken OpenVPN bu bilgisayarda bulunamadı. AloneVpn kurulumunu yeniden çalıştırın; eksik parçayı kendisi kurar, sunucularınız korunur."
        : "Bağlanmak için gereken OpenVPN bu bilgisayarda bulunamadı. Dağıtımınızın \"openvpn\" paketini kurun.";

    /// <summary>
    /// The name and password are asked for on the home page only when there is
    /// something to ask: none are stored yet, or the last attempt failed (a
    /// wrong password is the usual reason). Otherwise they are changed where
    /// the server is edited.
    /// </summary>
    public bool ShowCredentials =>
        SelectedProfile?.Profile.NeedsCredentials == true
        && Status is { Phase: TunnelPhase.Disconnected } status
        && (!SelectedProfile.Profile.HasCredentials || status.LastError is not null);

    public string PasswordHint => SelectedProfile?.Profile.HasCredentials == true
        ? "Parola kayıtlı. Değiştirmek için yenisini yazın; boş bırakırsanız kayıtlı olan kullanılır."
        : "Parola bu bilgisayarda şifreli olarak saklanır.";

    public string ProxyHint => Status is null or { SocksPort: 0 }
        ? ""
        : $"Proxy ayarı olan programlar doğrudan socks5://127.0.0.1:{Status.SocksPort} adresini kullanabilir.";

    public string StatusTitle => !ServiceAvailable
        ? "Servis çalışmıyor"
        : Status?.Phase switch
        {
            TunnelPhase.Connected => "Bağlı",
            TunnelPhase.Connecting => "Bağlanıyor…",
            TunnelPhase.Reconnecting => "Yeniden bağlanıyor…",
            TunnelPhase.Disconnecting => "Bağlantı kesiliyor…",
            TunnelPhase.Disconnected => "Bağlı değil",
            _ => "Servise bağlanılıyor…",
        };

    public string StatusDetail
    {
        get
        {
            if (!ServiceAvailable || Status is null)
                return "";
            return Status.Phase switch
            {
                TunnelPhase.Connected => IsAllTraffic
                    ? $"{Status.ProfileName} · bütün internet trafiği VPN'den geçiyor"
                    : $"{Status.ProfileName} · yalnızca seçili uygulamalar VPN'den geçiyor",
                TunnelPhase.Disconnected => Status.LastError ?? (!HasProfiles && _listsLoaded
                    ? "Başlamak için VPN sunucunuzu ekleyin."
                    : IsAllTraffic
                        ? "Bağlandığınızda bütün internet trafiği VPN'den geçer."
                        : "Bağlandığınızda yalnızca seçtiğiniz uygulamalar VPN'den geçer."),
                // The tunnel was up and is not now; the service keeps trying until told otherwise.
                TunnelPhase.Reconnecting => Status.RedirectorActive
                    ? $"{Status.ProfileName} · bağlantı koptu; seçili uygulamalar VPN geri gelene kadar bağlantısız"
                    : $"{Status.ProfileName} · bağlantı koptu, yeniden kuruluyor",
                _ => Status.ProfileName ?? "",
            };
        }
    }

    public string ConnectButtonText => Status?.Phase is null or TunnelPhase.Disconnected ? "Bağlan" : "Bağlantıyı kes";

    /// <summary>Starts polling the service. Called once the window exists.</summary>
    public void Start()
    {
        _timer = new DispatcherTimer(
            _windowVisible ? VisibleInterval : HiddenInterval, DispatcherPriority.Background, (_, _) => _ = RefreshAsync());
        _timer.Start();
        _ = RefreshAsync();
        _ = RefreshRunningAppsAsync();
    }

    partial void OnSelectedProfileChanged(ProfileItem? value)
    {
        Username = value?.Profile.Username ?? "";
        Password = "";
    }

    private async Task RefreshAsync()
    {
        CheckForUpdatesWhenDue();
        if (_refreshing)
            return;
        _refreshing = true;
        try
        {
            Status = await _client.CallAsync<StatusDto>(Methods.Status);
            ServiceAvailable = true;
            UpdateMetrics(Status); // every tick, so the duration keeps counting on an idle line

            if (!_listsLoaded)
            {
                await LoadProfilesAsync(null);
                ShowApps(await _client.CallAsync<AppsDto>(Methods.GetApps));
                _listsLoaded = true;
                RaiseLayoutProperties();
                await ConnectOnStartAsync();
            }

            var log = await _client.CallAsync<LogDto>(Methods.Log, new LogRequest(_logCursor));
            if (log.Last < _logCursor)
            {
                // The service restarted and numbers its lines from the start again.
                _logLines.Clear();
                _logCursor = 0;
                log = await _client.CallAsync<LogDto>(Methods.Log, new LogRequest(0));
            }

            if (log.Lines.Count > 0)
            {
                _logLines.AddRange(log.Lines);
                if (_logLines.Count > MaxLogLines)
                    _logLines.RemoveRange(0, _logLines.Count - MaxLogLines);
                LogText = string.Join(Environment.NewLine, _logLines);
            }

            _logCursor = log.Last;
        }
        catch (ServiceUnavailableException)
        {
            ServiceAvailable = false;
            Status = null;
            _listsLoaded = false;
            UpdateMetrics(null);
        }
        catch (ServiceErrorException e)
        {
            Error = e.Message;
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Runs a user action, turning failures into the message shown in the window.</summary>
    private async Task GuardAsync(Func<Task> action)
    {
        Error = "";
        Notice = "";
        try
        {
            await action();
        }
        catch (ServiceUnavailableException)
        {
            ServiceAvailable = false;
            Error = "AloneVpn servisine ulaşılamıyor.";
        }
        catch (ServiceErrorException e)
        {
            Error = e.Message;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Error = e.Message;
        }
    }

    [RelayCommand]
    private Task ToggleConnectionAsync() => GuardAsync(async () =>
    {
        if (Status is null)
            return;

        if (Status.Phase != TunnelPhase.Disconnected)
        {
            Status = await _client.CallAsync<StatusDto>(Methods.Disconnect);
            return;
        }

        var selected = SelectedProfile;
        if (selected is null)
        {
            Error = "Önce bir VPN sunucusu ekleyin.";
            return;
        }

        if (selected.Profile.NeedsCredentials)
        {
            if (Password.Length > 0 && Username.Length > 0)
            {
                await _client.CallAsync(Methods.SetCredentials,
                    new CredentialsRequest(selected.Id, Username, Password));
                await LoadProfilesAsync(selected.Id);
            }
            else if (!selected.Profile.HasCredentials)
            {
                Error = "Bu sunucu için kullanıcı adı ve parolayı girin.";
                return;
            }
        }

        Status = await _client.CallAsync<StatusDto>(Methods.Connect, new ProfileIdRequest(selected.Id));
        if (_settings.LastProfileId != selected.Id)
        {
            _settings.LastProfileId = selected.Id; // offered first next time, and used by "connect on start"
            _settings.Save();
        }
    });

    [RelayCommand]
    private Task ImportProfileAsync() => GuardAsync(async () =>
    {
        if (PickProfile is null || await PickProfile() is not { } picked)
            return;

        var result = await _client.CallAsync<ImportProfileResult>(
            Methods.ImportProfile, new ImportProfileRequest(picked.Name, picked.Content));
        await LoadProfilesAsync(result.Profile.Id);
        Notice = result.RemovedDirectives.Count == 0
            ? $"'{result.Profile.Name}' eklendi."
            : $"'{result.Profile.Name}' eklendi. Güvenlik nedeniyle kullanılmayacak satırlar: "
              + string.Join("; ", result.RemovedDirectives);
    });

    // ---- creating a profile by hand ------------------------------------

    /// <summary>Asks the user for a text file (a certificate or key); returns its content. Set by the window.</summary>
    public Func<string, Task<string?>>? PickTextFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProfileList))]
    private bool _isCreatingProfile;

    public bool ShowProfileList => !IsCreatingProfile && !IsEditingProfile;

    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _newHost = "";
    [ObservableProperty] private string _newPort = "1194";
    [ObservableProperty] private int _newProtocolIndex;
    [ObservableProperty] private bool _newNeedsCredentials = true;
    [ObservableProperty] private string _newUsername = "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private string _newCa = "";
    [ObservableProperty] private string _newCertificate = "";
    [ObservableProperty] private string _newPrivateKey = "";
    [ObservableProperty] private string _newTlsKey = "";
    [ObservableProperty] private string _newCipher = "";
    [ObservableProperty] private string _newExtraLines = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewUsesTlsKey))]
    private int _newTlsModeIndex;

    public bool NewUsesTlsKey => NewTlsModeIndex != 0;

    /// <summary>0: fetch the profile from the server; 1: type every value in by hand.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServerMode), nameof(IsManualMode))]
    private int _newModeIndex;

    public bool IsServerMode => NewModeIndex == 0;
    public bool IsManualMode => NewModeIndex == 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFetch))]
    private bool _isFetching;

    public bool CanFetch => !IsFetching;

    /// <summary>Fingerprint of a server certificate that could not be verified and awaits the user's decision.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingFingerprint))]
    private string _pendingFingerprint = "";

    public bool HasPendingFingerprint => PendingFingerprint.Length > 0;

    private string? _trustedFingerprint;

    [RelayCommand]
    private Task FetchFromServerAsync() => FetchFromServerAsync(trustPending: false);

    /// <summary>The user looked at the fingerprint and accepts this server.</summary>
    [RelayCommand]
    private Task TrustAndFetchAsync() => FetchFromServerAsync(trustPending: true);

    private Task FetchFromServerAsync(bool trustPending) => GuardAsync(async () =>
    {
        if (NewHost.Trim().Length == 0 || NewUsername.Length == 0 || NewPassword.Length == 0)
        {
            Error = "Sunucu adresini, kullanıcı adını ve parolayı girin.";
            return;
        }

        if (trustPending)
            _trustedFingerprint = PendingFingerprint;
        PendingFingerprint = "";

        ServerProfileResult fetched;
        IsFetching = true;
        try
        {
            fetched = await AccessServerClient.FetchProfileAsync(
                NewHost, NewUsername, NewPassword, _trustedFingerprint);
        }
        finally
        {
            IsFetching = false;
        }

        switch (fetched)
        {
            case ServerProfileResult.UntrustedCertificate untrusted:
                PendingFingerprint = untrusted.Fingerprint;
                return;
            case ServerProfileResult.Failed failed:
                Error = failed.Message;
                return;
            case ServerProfileResult.Success success:
                var name = NewName.Trim().Length > 0 ? NewName.Trim() : NewHost.Trim();
                var result = await _client.CallAsync<ImportProfileResult>(
                    Methods.ImportProfile, new ImportProfileRequest(name, success.Profile));
                if (result.Profile.NeedsCredentials)
                    await _client.CallAsync(Methods.SetCredentials,
                        new CredentialsRequest(result.Profile.Id, NewUsername, NewPassword));

                NewPassword = "";
                await LoadProfilesAsync(result.Profile.Id);
                IsCreatingProfile = false;
                Notice = $"'{result.Profile.Name}' eklendi. Artık Bağlan'a basabilirsiniz.";
                return;
        }
    });

    [RelayCommand]
    private void StartNewProfile()
    {
        Error = "";
        Notice = "";
        NewModeIndex = 0;
        PendingFingerprint = "";
        _trustedFingerprint = null;
        NewName = NewHost = NewUsername = NewPassword = "";
        NewCa = NewCertificate = NewPrivateKey = NewTlsKey = NewCipher = NewExtraLines = "";
        NewPort = "1194";
        NewProtocolIndex = 0;
        NewTlsModeIndex = 0;
        NewNeedsCredentials = true;
        IsCreatingProfile = true;
    }

    [RelayCommand]
    private void CancelNewProfile() => IsCreatingProfile = false;

    [RelayCommand]
    private void UseManualMode()
    {
        Error = "";
        PendingFingerprint = "";
        NewModeIndex = 1;
    }

    /// <summary>Fills one of the certificate/key boxes from a file; <paramref name="field"/> names the box.</summary>
    [RelayCommand]
    private Task LoadFileAsync(string field) => GuardAsync(async () =>
    {
        var title = field switch
        {
            "ca" => "CA sertifikasını seç",
            "cert" => "İstemci sertifikasını seç",
            "key" => "İstemci anahtarını seç",
            _ => "TLS anahtarını seç",
        };
        if (PickTextFile is null || await PickTextFile(title) is not { } content)
            return;

        switch (field)
        {
            case "ca": NewCa = content; break;
            case "cert": NewCertificate = content; break;
            case "key": NewPrivateKey = content; break;
            default: NewTlsKey = content; break;
        }
    });

    [RelayCommand]
    private Task SaveNewProfileAsync() => GuardAsync(async () =>
    {
        var name = NewName.Trim();
        if (name.Length == 0)
        {
            Error = "Sunucuya bir ad verin.";
            return;
        }

        if (!int.TryParse(NewPort.Trim(), out var port))
        {
            Error = "Port bir sayı olmalı.";
            return;
        }

        if (NewNeedsCredentials && NewUsername.Length > 0 != NewPassword.Length > 0)
        {
            Error = "Kullanıcı adı ve parolayı birlikte girin ya da ikisini de boş bırakın.";
            return;
        }

        string content;
        try
        {
            content = ProfileBuilder.Build(new ManualProfile(
                NewHost, port, Tcp: NewProtocolIndex == 1, NewNeedsCredentials,
                NewCa, NewCertificate, NewPrivateKey,
                (TlsKeyMode)NewTlsModeIndex, NewTlsKey, NewCipher, NewExtraLines));
        }
        catch (ProfileInputException e)
        {
            Error = e.Message;
            return;
        }

        var result = await _client.CallAsync<ImportProfileResult>(
            Methods.ImportProfile, new ImportProfileRequest(name, content));
        if (NewNeedsCredentials && NewPassword.Length > 0)
            await _client.CallAsync(Methods.SetCredentials,
                new CredentialsRequest(result.Profile.Id, NewUsername, NewPassword));

        NewPassword = "";
        await LoadProfilesAsync(result.Profile.Id);
        IsCreatingProfile = false;
        Notice = result.RemovedDirectives.Count == 0
            ? $"'{result.Profile.Name}' eklendi."
            : $"'{result.Profile.Name}' eklendi. Güvenlik nedeniyle kullanılmayacak satırlar: "
              + string.Join("; ", result.RemovedDirectives);
    });

    private Task DeleteProfileAsync(ProfileItem item) => GuardAsync(async () =>
    {
        await _client.CallAsync(Methods.DeleteProfile, new ProfileIdRequest(item.Id));
        await LoadProfilesAsync(SelectedProfile?.Id);
    });

    private async Task LoadProfilesAsync(string? select)
    {
        var profiles = await _client.CallAsync<List<ProfileDto>>(Methods.ListProfiles);
        select ??= SelectedProfile?.Id ?? Status?.ProfileId ?? _settings.LastProfileId;

        Profiles.Clear();
        foreach (var profile in profiles)
            Profiles.Add(new ProfileItem(profile, DeleteProfileAsync, StartEditProfile));
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == select) ?? Profiles.FirstOrDefault();
        RaiseLayoutProperties();
    }

    // ---- the list of programs ---------------------------------------------
    //
    // The service keeps one list: the programs whose traffic goes through the
    // tunnel. The window shows a second kind beside them: programs the user
    // switched off but did not remove. Those are remembered here, in the
    // user's own settings, and are simply absent from the service's list.

    /// <summary>What the service has, in its order.</summary>
    private List<string> _activeApps = [];

    /// <summary>What can be added; <see cref="RunningApps"/> is the part of it the search box lets through.</summary>
    private List<AvailableApp> _available = [];

    /// <summary>The "add a program" panel is open over the window.</summary>
    [ObservableProperty] private bool _isAddingApp;

    /// <summary>What is typed in that panel: narrows the list, and is itself a name that can be added.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddSearched), nameof(AddSearchedText))]
    private string _appSearch = "";

    public bool HasApps => Apps.Count > 0;
    public bool CanAddSearched => AppSearch.Trim().Length > 0;
    public string AddSearchedText => $"“{TypedAppName()}” adıyla ekle";

    private static bool SameApp(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void OpenAddApp()
    {
        AppSearch = "";
        IsAddingApp = true;
        _ = RefreshRunningAppsAsync();
    }

    [RelayCommand]
    private void CloseAddApp() => IsAddingApp = false;

    partial void OnAppSearchChanged(string value) => ShowAvailable();

    /// <summary>The typed text as a list entry: on Windows "discord" means "discord.exe".</summary>
    private string TypedAppName()
    {
        var name = AppSearch.Trim();
        return !LaunchesApps && name.Length > 0 && !name.Contains('.') && !name.Contains(' ') ? name + ".exe" : name;
    }

    /// <summary>Adds what was typed, for a program that is not on offer (not running, or not found).</summary>
    [RelayCommand]
    private async Task AddSearchedAppAsync()
    {
        var name = TypedAppName();
        if (name.Length == 0)
            return;
        await AddAppAsync(name);
        AppSearch = "";
    }

    /// <summary>
    /// Enter in the search box: the one program the search has narrowed the
    /// list down to, or, when nothing matches, the typed name itself. With
    /// several matches left it does nothing, rather than guess.
    /// </summary>
    [RelayCommand]
    private async Task SubmitAppSearchAsync()
    {
        if (RunningApps.Count == 1)
        {
            await RunningApps[0].AddCommand.ExecuteAsync(null);
            AppSearch = "";
        }
        else if (RunningApps.Count == 0)
        {
            await AddSearchedAppAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseAppAsync()
    {
        if (PickExecutable is null || await PickExecutable() is not { } executable)
            return;

        // The list holds the file name; where the file is serves only to show its icon.
        var name = Path.GetFileName(executable);
        if (name.Length == 0)
            return;
        if (Path.IsPathRooted(executable))
            RememberPath(name, executable);
        await AddAppAsync(name);
    }

    private Task AddAppAsync(string name) => SetAppOnAsync(name, on: true);

    /// <summary>Takes a program off the window's list altogether, switched on or not.</summary>
    private Task RemoveAppAsync(string name) => GuardAsync(async () =>
    {
        var result = _activeApps.Any(a => SameApp(a, name))
            ? await _client.CallAsync<AppsDto>(
                Methods.SetApps, new AppsDto(_activeApps.Where(a => !SameApp(a, name)).ToList()))
            : new AppsDto(_activeApps);
        if (_settings.PausedApps.RemoveAll(a => SameApp(a, name)) > 0)
            _settings.Save();
        ShowApps(result);
    });

    /// <summary>
    /// Puts a program into the tunnel or takes it out while keeping it on the
    /// window's list. Nothing is remembered until the service has agreed, and
    /// a refusal puts the switch back where it was.
    /// </summary>
    private Task SetAppOnAsync(string name, bool on) => GuardAsync(async () =>
    {
        try
        {
            var wanted = _activeApps.Where(a => !SameApp(a, name));
            if (on)
                wanted = wanted.Append(name);
            var result = await _client.CallAsync<AppsDto>(Methods.SetApps, new AppsDto(wanted.ToList()));

            _settings.PausedApps.RemoveAll(a => SameApp(a, name));
            if (!on)
                _settings.PausedApps.Add(name);
            _settings.Save();
            ShowApps(result);
        }
        catch
        {
            ShowApps(new AppsDto(_activeApps));
            throw;
        }
    });

    private void ShowApps(AppsDto apps)
    {
        _activeApps = apps.Apps.ToList();

        // Switched on from somewhere else (the command line, another user): no longer "off".
        if (_settings.PausedApps.RemoveAll(paused => _activeApps.Any(a => SameApp(a, paused))) > 0)
            _settings.Save();

        // Where a program has to be started from here, there is nothing to switch.
        List<string> paused = LaunchesApps ? [] : _settings.PausedApps;
        var rows = _activeApps.Select(name => (Name: name, On: true))
            .Concat(paused.Select(name => (Name: name, On: false)))
            .Select(row => new TunnelledApp(
                row.Name, row.On, LaunchesApps, RemoveAppAsync, LaunchAppAsync, SetAppOnAsync));

        Apps.Clear();
        // By name, so that switching a program off does not move its row.
        foreach (var row in rows.OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            Apps.Add(row);
            _ = ShowIconAsync(row, row.Name, null, remember: true);
        }
        OnPropertyChanged(nameof(HasApps));
        _ = RefreshRunningAppsAsync(); // what is on the list is no longer offered, and the reverse
    }

    private void ShowAvailable()
    {
        var search = AppSearch.Trim();
        RunningApps.Clear();
        foreach (var app in _available)
            if (app.Matches(search))
                RunningApps.Add(app);
    }

    // ---- how programs get into the tunnel differs by system ----------------

    /// <summary>True on Linux: a program is in the tunnel only when started from here.</summary>
    public bool LaunchesApps => Status?.LaunchesApps == true;

    public string AppsHeading => LaunchesApps
        ? "Tünelde açılacak uygulamalar"
        : IsAllTraffic ? "Uygulama listesi (şu an kullanılmıyor)" : "VPN'den geçen uygulamalar";

    public string AppsDescription => LaunchesApps
        ? "Bir programın VPN'i kullanması için buradan başlatılması gerekir. Program zaten açıksa önce kapatın."
        : IsAllTraffic
            ? "“Tüm trafik” seçili: bütün programlar VPN'den geçer. Bu liste “Seçili uygulamalar”a döndüğünüzde kullanılır."
            : "Anahtarı açık olanlar VPN'i kullanır; diğer her şey normal bağlantınızdan gider.";

    /// <summary>The list has no say while the whole computer is in the tunnel.</summary>
    public double AppsOpacity => IsAllTraffic && !LaunchesApps ? 0.55 : 1;

    public string AppsEmptyText => LaunchesApps
        ? "Tünelde açmak istediğiniz programları ekleyin."
        : "VPN'den geçmesini istediğiniz programları ekleyin; örneğin Discord.";

    public string AvailableHeading => LaunchesApps ? "Yüklü uygulamalar" : "Çalışan uygulamalar";

    public string AvailableEmptyText => LaunchesApps
        ? "Aramaya uyan kurulu bir uygulama yok. Komutunu yukarıya yazarak ekleyebilirsiniz."
        : "Aramaya uyan, penceresi açık bir program yok. Adını yukarıya yazarak ya da dosyasını seçerek ekleyebilirsiniz.";

    public string AppSearchHint => LaunchesApps
        ? "Ara ya da komutu yazın (ör. discord)"
        : "Ara ya da program adını yazın (ör. Discord.exe)";

    public bool CanBrowseForApp => !LaunchesApps;

    private bool _shownLaunchesApps;

    partial void OnServiceAvailableChanged(bool value) => RaiseLayoutProperties();

    partial void OnStatusChanged(StatusDto? value)
    {
        RaiseLayoutProperties();
        if (LaunchesApps == _shownLaunchesApps)
            return;

        // The first answer from the service tells which kind of system this is.
        _shownLaunchesApps = LaunchesApps;
        foreach (var name in new[]
                 {
                     nameof(LaunchesApps), nameof(AppsHeading), nameof(AppsDescription), nameof(AppsOpacity),
                     nameof(AppsEmptyText), nameof(AvailableHeading), nameof(AvailableEmptyText),
                     nameof(AppSearchHint), nameof(CanBrowseForApp), nameof(AddSearchedText),
                 })
            OnPropertyChanged(name);
        ShowApps(new AppsDto(_activeApps));
    }

    private Task LaunchAppAsync(string commandLine) => GuardAsync(async () =>
    {
        var command = DesktopApps.SplitCommandLine(commandLine);
        if (command.Count == 0)
            return;

        // The program needs our environment to find the desktop session (display, audio, D-Bus).
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry is { Key: string name, Value: string value })
                environment[name] = value;

        Status = await _client.CallAsync<StatusDto>(Methods.Launch, new LaunchRequest(
            command, environment, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Notice = $"'{command[0]}' tünelde başlatıldı.";
    });

    [RelayCommand]
    private async Task RefreshRunningAppsAsync()
    {
        var launches = LaunchesApps;
        var found = await Task.Run(() => launches ? FindInstalledApps() : FindRunningApps());
        var listed = Apps.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = new List<AvailableApp>();
        foreach (var app in found.Where(app => !listed.Contains(app.Entry)))
        {
            var row = new AvailableApp(app.Title, app.Detail, app.Entry, AddAppAsync);
            available.Add(row);
            _ = ShowIconAsync(row, app.Entry, app.Path, remember: false);
        }

        _available = available;
        ShowAvailable();
    }

    /// <summary>Linux and macOS: the installed applications; the list entry is the command that starts one.</summary>
    private static List<(string Title, string Detail, string Entry, string? Path)> FindInstalledApps() =>
        (OperatingSystem.IsMacOS() ? MacApps.Installed() : DesktopApps.Installed())
        .Select(app => (app.Name, app.CommandLine, app.CommandLine, (string?)null)).ToList();

    /// <summary>
    /// Parts of Windows itself that own a window but that nobody would want to send through a VPN;
    /// listing them only makes the real programs harder to find.
    /// </summary>
    private static readonly HashSet<string> SystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "TextInputHost", "ApplicationFrameHost", "SystemSettings", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "SearchApp", "LockApp", "Taskmgr", "mmc", "dwm",
        "sihost", "ctfmon", "conhost", "WindowsTerminal", "OpenConsole", "ScreenClippingHost", "PickerHost",
    };

    /// <summary>Windows: programs that currently show a window, one entry per executable name.</summary>
    private static List<(string Title, string Detail, string Entry, string? Path)> FindRunningApps()
    {
        var own = Environment.ProcessId;
        var ownName = Process.GetCurrentProcess().ProcessName; // another window of this app
        var result = new Dictionary<string, (string Window, string? Path)>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == own || process.ProcessName == ownName
                        || SystemProcesses.Contains(process.ProcessName)
                        || string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        continue;
                    var executable = OperatingSystem.IsWindows() ? process.ProcessName + ".exe" : process.ProcessName;
                    if (!result.ContainsKey(executable))
                        result[executable] = (process.MainWindowTitle, ProcessPath(process)); // the path is for its icon
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // the process ended, or belongs to another user
                }
            }
        }

        return result.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => (DisplayFormat.AppName(p.Key), p.Value.Window, p.Key, p.Value.Path)).ToList();
    }

    /// <summary>Installs and starts the background service; the system asks for administrator approval once.</summary>
    [RelayCommand]
    private Task InstallServiceAsync() => GuardAsync(async () =>
    {
        var cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "alonevpn.exe" : "alonevpn");
        if (!File.Exists(cli))
        {
            Error = $"alonevpn programı bulunamadı: {cli}";
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(cli, "service install")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (process is not null)
                    await process.WaitForExitAsync();
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                Error = "Yönetici onayı verilmedi; servis kurulmadı.";
            }

            return;
        }

        // Linux: pkexec shows the desktop's own password dialog. macOS: AppleScript's
        // "with administrator privileges" shows the system's.
        var manual = $"Servisi kurmak için terminalde şunu çalıştırın: sudo \"{cli}\" service install";
        try
        {
            ProcessStartInfo psi;
            if (OperatingSystem.IsMacOS())
            {
                // The path is quoted for the shell (single quotes), then the whole
                // command for AppleScript (backslash before \ and ").
                var shell = $"'{cli.Replace("'", "'\\''")}' service install";
                var script = shell.Replace("\\", "\\\\").Replace("\"", "\\\"");
                psi = new ProcessStartInfo("osascript") { UseShellExecute = false };
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add($"do shell script \"{script}\" with administrator privileges");
            }
            else
            {
                psi = new ProcessStartInfo("pkexec") { UseShellExecute = false };
                psi.ArgumentList.Add(cli);
                psi.ArgumentList.Add("service");
                psi.ArgumentList.Add("install");
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                Error = manual;
                return;
            }

            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                Error = $"Servis kurulamadı (çıkış kodu {process.ExitCode}). {manual}";
        }
        catch (Win32Exception)
        {
            Error = manual; // the helper (pkexec / osascript) is not available
        }
    });
}
