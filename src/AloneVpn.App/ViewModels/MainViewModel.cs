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

    /// <summary>Asks the user for a program; returns the executable's file name. Set by the window.</summary>
    public Func<Task<string?>>? PickExecutable { get; set; }

    public ObservableCollection<ProfileItem> Profiles { get; } = [];
    public ObservableCollection<TunnelledApp> Apps { get; } = [];
    public ObservableCollection<AvailableApp> RunningApps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTitle), nameof(StatusDetail), nameof(CanUseService))]
    private bool _serviceAvailable = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StatusTitle), nameof(StatusDetail), nameof(ConnectButtonText), nameof(IsConnected),
        nameof(IsTransitioning), nameof(ShowCredentials), nameof(CanChooseProfile),
        nameof(RedirectorMissing), nameof(EngineMissing), nameof(ProxyHint))]
    private StatusDto? _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCredentials), nameof(PasswordHint))]
    private ProfileItem? _selectedProfile;

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _newAppName = "";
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

    public bool ShowCredentials =>
        SelectedProfile?.Profile.NeedsCredentials == true && Status?.Phase == TunnelPhase.Disconnected;

    public string PasswordHint => SelectedProfile?.Profile.HasCredentials == true
        ? "Parola kayıtlı. Değiştirmek için yenisini yazın."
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
                    ? $"{Status.ProfileName} sunucusuna bağlı · bütün internet trafiği VPN'den geçiyor"
                    : $"{Status.ProfileName} sunucusuna bağlı · yalnızca seçili uygulamalar VPN'den geçiyor",
                TunnelPhase.Disconnected => Status.LastError ?? (!HasProfiles && _listsLoaded
                    ? "Başlamak için VPN sunucunuzu ekleyin."
                    : IsAllTraffic
                        ? "Bağlandığınızda bu bilgisayarın bütün internet trafiği VPN'den geçer."
                        : "Yalnızca seçtiğiniz uygulamalar VPN'den geçer; diğer her şey normal bağlantınızı kullanır."),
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
        select ??= SelectedProfile?.Id ?? Status?.ProfileId;

        Profiles.Clear();
        foreach (var profile in profiles)
            Profiles.Add(new ProfileItem(profile, DeleteProfileAsync, StartEditProfile));
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == select) ?? Profiles.FirstOrDefault();
        RaiseLayoutProperties();
    }

    [RelayCommand]
    private async Task AddTypedAppAsync()
    {
        var name = NewAppName.Trim();
        if (name.Length == 0)
            return;
        await AddAppAsync(name);
        NewAppName = "";
    }

    [RelayCommand]
    private async Task BrowseAppAsync()
    {
        if (PickExecutable is not null && await PickExecutable() is { } executable)
            await AddAppAsync(executable);
    }

    private Task AddAppAsync(string name) => SetAppsAsync(Apps.Select(a => a.Name).Append(name));

    private Task RemoveAppAsync(string name) =>
        SetAppsAsync(Apps.Select(a => a.Name).Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)));

    private Task SetAppsAsync(IEnumerable<string> apps) => GuardAsync(async () =>
        ShowApps(await _client.CallAsync<AppsDto>(Methods.SetApps, new AppsDto(apps.ToList()))));

    private void ShowApps(AppsDto apps)
    {
        Apps.Clear();
        foreach (var app in apps.Apps)
            Apps.Add(new TunnelledApp(app, LaunchesApps, RemoveAppAsync, LaunchAppAsync));
        _ = RefreshRunningAppsAsync(); // what is on the list is no longer offered, and the reverse
    }

    // ---- how programs get into the tunnel differs by system ----------------

    /// <summary>True on Linux: a program is in the tunnel only when started from here.</summary>
    public bool LaunchesApps => Status?.LaunchesApps == true;

    public string AppsHeading => LaunchesApps
        ? "Tünelde açılacak uygulamalar"
        : IsAllTraffic ? "Uygulama listesi (şu an kullanılmıyor)" : "Tünelden geçen uygulamalar";

    public string AppsDescription => LaunchesApps
        ? "Bir programın VPN'i kullanması için buradan başlatılması gerekir. Program zaten açıksa önce kapatın."
        : IsAllTraffic
            ? "“Tüm trafik” seçili: bağlıyken bütün programlar VPN'den geçer. Bu liste “Seçili uygulamalar”a döndüğünüzde kullanılır."
            : "Bu listedekiler VPN'i kullanır. Diğer her şey normal bağlantınızdan gider.";

    public string AvailableHeading => LaunchesApps ? "Yüklü uygulamalar" : "Çalışan uygulamalar";

    public string AvailableDescription => LaunchesApps
        ? "Bu bilgisayarda kurulu masaüstü uygulamaları."
        : "Şu an penceresi açık olan programlar.";

    public string AvailableEmptyText => LaunchesApps
        ? "Menüde görünen kurulu bir uygulama bulunamadı. Komutu soldaki kutuya yazarak ekleyebilirsiniz."
        : "Penceresi açık bir program bulunamadı.";

    public string TypedAppHint => LaunchesApps
        ? "Komutu yazarak ekleyin (ör. discord):"
        : "Program adını yazarak ekleyin (ör. Discord.exe):";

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
                     nameof(LaunchesApps), nameof(AppsHeading), nameof(AppsDescription), nameof(AvailableHeading),
                     nameof(AvailableDescription), nameof(AvailableEmptyText), nameof(TypedAppHint),
                     nameof(CanBrowseForApp),
                 })
            OnPropertyChanged(name);
        ShowApps(new AppsDto(Apps.Select(a => a.Name).ToList()));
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
        RunningApps.Clear();
        foreach (var (title, detail, entry) in found)
            if (!listed.Contains(entry))
                RunningApps.Add(new AvailableApp(title, detail, entry, launches ? "Listeye ekle" : "Tünele al", AddAppAsync));
    }

    /// <summary>Linux and macOS: the installed applications; the list entry is the command that starts one.</summary>
    private static List<(string Title, string Detail, string Entry)> FindInstalledApps() =>
        (OperatingSystem.IsMacOS() ? MacApps.Installed() : DesktopApps.Installed())
        .Select(app => (app.Name, app.CommandLine, app.CommandLine)).ToList();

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
    private static List<(string Title, string Detail, string Entry)> FindRunningApps()
    {
        var own = Environment.ProcessId;
        var ownName = Process.GetCurrentProcess().ProcessName; // another window of this app
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
                    result.TryAdd(executable, process.MainWindowTitle);
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // the process ended, or belongs to another user
                }
            }
        }

        return result.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => (DisplayFormat.AppName(p.Key), p.Value, p.Key)).ToList();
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
