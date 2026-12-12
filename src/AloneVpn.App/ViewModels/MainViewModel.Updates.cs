using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AloneVpn.Ipc;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// Telling the user that a newer version exists, and installing it when they
/// ask for it. Nothing is ever installed on its own: the user can update, be
/// reminded later, or decline a version for good, and can turn the check off.
/// </summary>
public partial class MainViewModel
{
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

    [ObservableProperty] private bool _showUpdate;
    [ObservableProperty] private string _updateTitle = "";
    [ObservableProperty] private string _updateDetail = "";
    [ObservableProperty] private string _updateButtonText = "Güncelle";
    [ObservableProperty] private string _updateCheckResult = "";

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

    public bool CanChooseUpdate => !IsUpdating;
    public bool CanCheckForUpdates => !IsCheckingForUpdates;
    public string VersionText => AppVersion.Length > 0 ? $"AloneVpn {AppVersion}" : "AloneVpn";

    /// <summary>Whether this computer can run the setup program a release carries (Windows, x64).</summary>
    private static bool CanRunInstaller =>
        OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.X64;

    /// <summary>Takes over the user's saved choices. Called before <see cref="Start"/>.</summary>
    internal void UseSettings(AppSettings settings)
    {
        _settings = settings;
        CheckForUpdates = settings.CheckForUpdates;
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
            UpdateCheckResult = "Denetleniyor…";
        try
        {
            var update = await FindUpdate(CancellationToken.None);
            if (update is null)
            {
                if (askedByUser)
                    UpdateCheckResult = "En son sürümü kullanıyorsunuz.";
                return;
            }

            // A version the user declined stays quiet until they ask themselves.
            if (!askedByUser && update.Version == _settings.SkippedVersion)
                return;

            _update = update;
            UpdateTitle = $"Yeni sürüm hazır: AloneVpn {update.Version}";
            var installs = update.HasInstaller && CanRunInstaller;
            UpdateDetail = $"Şu an {AppVersion} sürümünü kullanıyorsunuz. Güncellemek isteğe bağlıdır. "
                           + (installs
                               ? "Kurulum bir kez yönetici onayı ister; sırasında VPN bağlantısı kısa süre kesilir."
                               : "Yeni sürümü indirme sayfasından alabilirsiniz.");
            UpdateButtonText = installs ? "Güncelle" : "İndirme sayfasını aç";
            ShowUpdate = true;
            if (askedByUser)
                UpdateCheckResult = $"Yeni sürüm var: {update.Version}";
        }
        catch (UpdateException e)
        {
            // Unasked, a failed check is nobody's concern: it is tried again tomorrow or at the next start.
            if (askedByUser)
                UpdateCheckResult = e.Message;
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    /// <summary>Hides the notice; it comes back at the next start or the next daily check.</summary>
    [RelayCommand]
    private void PostponeUpdate() => ShowUpdate = false;

    /// <summary>The user does not want this version: do not mention it again.</summary>
    [RelayCommand]
    private void SkipUpdate()
    {
        if (_update is null)
            return;
        _settings.SkippedVersion = _update.Version;
        _settings.Save();
        ShowUpdate = false;
        Notice = $"{_update.Version} sürümü bir daha hatırlatılmayacak. Fikir değiştirirseniz Sorun giderme "
                 + "sekmesindeki \"Güncellemeleri denetle\" düğmesini kullanın.";
    }

    [RelayCommand]
    private void OpenUpdatePage()
    {
        if (_update is not null)
            OpenInBrowser(_update.PageUrl);
    }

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
