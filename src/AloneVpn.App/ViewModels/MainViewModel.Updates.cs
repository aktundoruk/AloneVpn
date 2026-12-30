using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>One line of a release's description as the window shows it.</summary>
public sealed record UpdateNoteItem(string Text, bool IsVersion, bool IsHeading, bool IsBullet)
{
    public bool IsParagraph => !IsVersion && !IsHeading && !IsBullet;

    public static UpdateNoteItem Version(string version) => new($"AloneVpn {version}", true, false, false);

    public static UpdateNoteItem From(NoteLine line) =>
        new(line.Text, false, line.Kind == NoteKind.Heading, line.Kind == NoteKind.Bullet);
}

/// <summary>
/// The "Güncellemeler" tab: says which version is running, and when a newer
/// one has been published presents it — what changed, and whether it needs
/// something done on the VPN server — and installs it if the user asks.
/// Nothing is ever installed on its own. A mark on the tab and a one-line
/// strip announce a new version; the user can decline a version, which
/// silences both for that version, or turn the check off altogether.
/// </summary>
public partial class MainViewModel
{
    private const int UpdatesTab = 3;
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    private AppSettings _settings = AppSettings.InMemory();
    private AvailableUpdate? _update;
    private DateTimeOffset _lastUpdateCheck = DateTimeOffset.MinValue;

    /// <summary>Asks whether a newer version exists. Replaced by canned answers in the demo mode.</summary>
    internal Func<CancellationToken, Task<AvailableUpdate?>> FindUpdate { get; set; } =
        cancellation => UpdateCheck.LatestAsync(AppVersion, cancellation);

    /// <summary>Fetches and verifies an update's setup program; returns its path. Replaced in the demo mode.</summary>
    internal Func<AvailableUpdate, IProgress<double>, Task<string>> DownloadUpdate { get; set; } =
        (update, progress) => UpdateCheck.DownloadAsync(
            update, Path.Combine(Path.GetTempPath(), "AloneVpn-update"), progress);

    /// <summary>Closes the app, so that the setup program can replace it. Set by the application.</summary>
    public Action? Exit { get; set; }

    /// <summary>What changed in the newer version(s), newest first.</summary>
    public ObservableCollection<UpdateNoteItem> UpdateNotes { get; } = [];

    /// <summary>What the newer version(s) need done on the VPN server; empty when nothing.</summary>
    public ObservableCollection<UpdateNoteItem> ServerNotes { get; } = [];

    /// <summary>A newer version exists (whether or not the user declined it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadge), nameof(ShowUpdateStrip), nameof(ShowUpToDate))]
    private bool _updateAvailable;

    /// <summary>The user chose not to be reminded of the version on offer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadge), nameof(ShowUpdateStrip), nameof(SkipButtonText))]
    private bool _updateSkipped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpdateStrip))]
    private bool _updateStripDismissed;

    [ObservableProperty] private string _updateTitle = "";
    [ObservableProperty] private string _updateDetail = "";
    [ObservableProperty] private string _updateButtonText = "Güncelle";
    [ObservableProperty] private string _updateStatusText = "Henüz denetlenmedi.";
    [ObservableProperty] private bool _hasServerNotes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseUpdate))]
    private bool _isUpdating;

    [ObservableProperty] private double _updateProgress;
    [ObservableProperty] private string _updateProgressText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    private bool _isCheckingForUpdates;

    /// <summary>The user's choice whether the app looks for new versions by itself.</summary>
    [ObservableProperty] private bool _checkForUpdates = true;

    /// <summary>The mark on the tab: something new that the user has not declined.</summary>
    public bool UpdateBadge => UpdateAvailable && !UpdateSkipped;

    /// <summary>The one-line announcement above the page; closing it leaves the mark on the menu. Not shown on the page it leads to.</summary>
    public bool ShowUpdateStrip => UpdateBadge && !UpdateStripDismissed && !IsUpdatesPage;

    public bool ShowUpToDate => !UpdateAvailable;
    public bool CanChooseUpdate => !IsUpdating;
    public bool CanCheckForUpdates => !IsCheckingForUpdates;
    public string SkipButtonText => UpdateSkipped ? "Yeniden hatırlat" : "Bu sürümü atla";
    public string VersionText => AppVersion.Length > 0 ? $"Kurulu sürüm: AloneVpn {AppVersion}" : "AloneVpn";

    /// <summary>Whether this computer can run the setup program a release carries (Windows x64, Apple Silicon Macs).</summary>
    private static bool CanRunInstaller =>
        (OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.X64)
        || (OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64);

    /// <summary>Takes over the user's saved choices. Called before <see cref="Start"/>.</summary>
    internal void UseSettings(AppSettings settings)
    {
        _settings = settings;
        CheckForUpdates = settings.CheckForUpdates;
        CloseToTray = settings.CloseToTray;
        ConnectOnStart = settings.ConnectOnStart;
    }

    partial void OnCheckForUpdatesChanged(bool value)
    {
        if (_settings.CheckForUpdates == value)
            return;
        _settings.CheckForUpdates = value;
        _settings.Save();
    }

    /// <summary>Called on every tick of the window's timer; does something once a day at most.</summary>
    private void CheckForUpdatesWhenDue()
    {
        if (CheckForUpdates && !IsUpdating && DateTimeOffset.Now - _lastUpdateCheck >= UpdateCheckInterval)
            _ = CheckForUpdatesAsync(askedByUser: false);
    }

    [RelayCommand]
    private Task CheckForUpdatesNowAsync() => CheckForUpdatesAsync(askedByUser: true);

    private async Task CheckForUpdatesAsync(bool askedByUser)
    {
        if (IsCheckingForUpdates)
            return;
        IsCheckingForUpdates = true;
        _lastUpdateCheck = DateTimeOffset.Now;
        if (askedByUser)
            UpdateStatusText = "Denetleniyor…";
        try
        {
            ShowUpdate(await FindUpdate(CancellationToken.None));
            UpdateStatusText = (UpdateAvailable ? "Yeni bir sürüm var. " : "En son sürümü kullanıyorsunuz. ")
                               + $"Son denetim: {_lastUpdateCheck:HH:mm}";
        }
        catch (UpdateException e)
        {
            // Unasked, a failed check is tried again tomorrow or at the next start;
            // what was found earlier stays on show.
            UpdateStatusText = e.Message;
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private void ShowUpdate(AvailableUpdate? update)
    {
        var isNew = update?.Version != _update?.Version;
        _update = update;
        UpdateNotes.Clear();
        ServerNotes.Clear();
        if (update is null)
        {
            HasServerNotes = false;
            UpdateAvailable = false;
            return;
        }

        var installs = update.HasInstaller && CanRunInstaller;
        UpdateTitle = $"Yeni sürüm: AloneVpn {update.Version}";
        UpdateDetail = $"Şu an {AppVersion} sürümünü kullanıyorsunuz. Güncellemek isteğe bağlıdır. "
                       + (installs
                           ? "Kurulum bir kez yönetici onayı ister; sırasında VPN bağlantısı kısa süre kesilir."
                           : "Yeni sürümü indirme sayfasından alabilirsiniz.");
        UpdateButtonText = installs ? "Güncelle" : "İndirme sayfasını aç";

        var releases = update.Releases ?? [];
        var several = releases.Count > 1; // the user is more than one version behind
        foreach (var release in releases)
        {
            if (several)
                UpdateNotes.Add(UpdateNoteItem.Version(release.Version));
            foreach (var line in release.Changes)
                UpdateNotes.Add(UpdateNoteItem.From(line));
            if (release.Changes.Count == 0)
                UpdateNotes.Add(new UpdateNoteItem("Bu sürüm için açıklama yazılmamış.", false, false, false));

            if (!release.NeedsServerChange)
                continue;
            if (several)
                ServerNotes.Add(UpdateNoteItem.Version(release.Version));
            foreach (var line in release.ServerSteps)
                ServerNotes.Add(UpdateNoteItem.From(line));
        }

        if (releases.Count == 0)
            UpdateNotes.Add(new UpdateNoteItem("Bu sürüm için açıklama yazılmamış.", false, false, false));

        HasServerNotes = ServerNotes.Count > 0;
        UpdateSkipped = update.Version == _settings.SkippedVersion;
        if (isNew)
            UpdateStripDismissed = false;
        UpdateAvailable = true;
    }

    /// <summary>Takes the user to the tab that presents the new version.</summary>
    [RelayCommand]
    private void ShowUpdatesTab()
    {
        SelectedTabIndex = UpdatesTab;
        UpdateStripDismissed = true;
    }

    /// <summary>Closes the announcement; the mark on the tab stays.</summary>
    [RelayCommand]
    private void DismissUpdateStrip() => UpdateStripDismissed = true;

    /// <summary>
    /// The user does not want this version: no mark, no announcement for it.
    /// It stays on the tab, where the same button brings the reminders back.
    /// </summary>
    [RelayCommand]
    private void ToggleSkipUpdate()
    {
        if (_update is null)
            return;
        _settings.SkippedVersion = UpdateSkipped ? null : _update.Version;
        _settings.Save();
        UpdateSkipped = !UpdateSkipped;
    }

    [RelayCommand]
    private void OpenUpdatePage()
    {
        if (_update is not null)
            OpenInBrowser(_update.PageUrl);
    }

    /// <summary>OpenVPN is missing: this version's setup, which installs what is missing.</summary>
    [RelayCommand]
    private void OpenSetupPage() => OpenInBrowser(UpdateCheck.ReleasePage(AppVersion));

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_update is not { } update || IsUpdating)
            return;

        if (!update.HasInstaller || !CanRunInstaller)
        {
            OpenInBrowser(update.PageUrl);
            return;
        }

        Error = "";
        Notice = "";
        IsUpdating = true;
        UpdateProgress = 0;
        UpdateProgressText = "İndiriliyor…";
        try
        {
            var progress = new Progress<double>(share =>
            {
                UpdateProgress = share * 100;
                UpdateProgressText = $"İndiriliyor… %{share * 100:0}";
            });
            var setup = await DownloadUpdate(update, progress);

            UpdateProgressText = "Kurulum başlatılıyor…";
            if (OperatingSystem.IsMacOS())
            {
                await InstallMacPackageAsync(setup);
                return;
            }

            // The setup program asks for administrator approval itself, stops the
            // service, replaces both programs and opens the app again.
            using var process = Process.Start(new ProcessStartInfo(setup, "/SILENT /RELAUNCH=1")
            {
                UseShellExecute = true,
            });
            Exit?.Invoke();
        }
        catch (UpdateException e)
        {
            Error = e.Message;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            Error = "Yönetici onayı verilmedi; güncelleme kurulmadı.";
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            Error = "Kurulum başlatılamadı: " + e.Message;
        }
        finally
        {
            IsUpdating = false;
        }
    }

    /// <summary>
    /// macOS: the system's own password dialog, then Apple's installer runs the
    /// package without its windows (the counterpart of /SILENT). The package's
    /// scripts close this app, replace the service and open the new app, so
    /// this process normally ends before the wait below does.
    /// </summary>
    private async Task InstallMacPackageAsync(string package)
    {
        var shell = "/usr/sbin/installer -pkg " + ShellQuote(package) + " -target /";
        var prompt = "AloneVpn güncellemesini kurmak için yönetici parolası gerekiyor.";
        var psi = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(
            $"do shell script \"{AppleScriptText(shell)}\" with prompt \"{AppleScriptText(prompt)}\" with administrator privileges");

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("osascript başlatılamadı");
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode == 0)
        {
            Exit?.Invoke();
            return;
        }

        Error = errors.Contains("-128", StringComparison.Ordinal) // the user pressed Cancel
            ? "Yönetici onayı verilmedi; güncelleme kurulmadı."
            : "Güncelleme kurulamadı: " + errors.Trim();
    }

    /// <summary>Single quotes for the shell.</summary>
    internal static string ShellQuote(string text) => "'" + text.Replace("'", "'\\''") + "'";

    /// <summary>Text inside an AppleScript string literal.</summary>
    internal static string AppleScriptText(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Only this project's own release pages are ever opened.</summary>
    private void OpenInBrowser(string url)
    {
        if (!url.StartsWith("https://github.com/" + UpdateCheck.Repository + "/releases", StringComparison.Ordinal))
            return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            Error = "Tarayıcı açılamadı. Adres: " + url;
        }
    }
}
