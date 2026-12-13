using AloneVpn.Ipc;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AloneVpn.App.ViewModels;

/// <summary>
/// The live figures under the connection status, and the few things that make
/// the window find its own way for a first-time user. Everything shown here
/// comes with the status the window already asks for once a second, so it
/// costs nothing extra; while the window is closed nothing is measured.
/// </summary>
public partial class MainViewModel
{
    private const int TrendSamples = 60;
    private const double TrendWidth = 180;
    private const double TrendHeight = 52;

    private static readonly string AppVersion =
        typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    private readonly List<double> _downTrend = [];

    [ObservableProperty] private bool _showMetrics;
    [ObservableProperty] private string _downSpeedText = "";
    [ObservableProperty] private string _upSpeedText = "";
    [ObservableProperty] private string _downTotalText = "";
    [ObservableProperty] private string _upTotalText = "";
    [ObservableProperty] private string _latencyText = "";
    [ObservableProperty] private string _lossText = "";
    [ObservableProperty] private string _qualityText = "";
    [ObservableProperty] private string _durationText = "";
    [ObservableProperty] private string _packetsText = "";
    [ObservableProperty] private bool _showPackets;
    [ObservableProperty] private bool _qualityGood;
    [ObservableProperty] private bool _qualityFair;
    [ObservableProperty] private bool _qualityPoor;
    [ObservableProperty] private IList<Point> _trendPoints = [];

    /// <summary>
    /// Which page is shown, bound to the menu so the window can take the user
    /// where the next step is: 0 home, 1 servers, 2 settings, 3 updates, 4 log.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsHomePage), nameof(IsServersPage), nameof(IsSettingsPage), nameof(IsUpdatesPage), nameof(IsLogPage),
        nameof(ShowUpdateStrip))]
    private int _selectedTabIndex;

    public bool IsHomePage => SelectedTabIndex == 0;
    public bool IsServersPage => SelectedTabIndex == 1;
    public bool IsSettingsPage => SelectedTabIndex == 2;
    public bool IsUpdatesPage => SelectedTabIndex == UpdatesTab;
    public bool IsLogPage => SelectedTabIndex == 4;

    /// <summary>The version in a corner of the window.</summary>
    public string ShortVersionText => AppVersion.Length > 0 ? "Sürüm " + AppVersion : "";

    /// <summary>Closes the message strips above the page.</summary>
    [RelayCommand]
    private void DismissMessages()
    {
        Error = "";
        Notice = "";
    }

    /// <summary>The installed service is from another version of the program than this window.</summary>
    public bool ServiceOutdated => Status is { } status && AppVersion.Length > 0 && status.Version != AppVersion;

    public bool HasProfiles => Profiles.Count > 0;

    /// <summary>Which server to use can only be chosen while not connected; once connected the status names it.</summary>
    public bool ShowServerPicker => HasProfiles && CanChooseProfile;

    /// <summary>Nothing can be connected to yet: offer the one thing that can be done.</summary>
    public bool ShowAddFirstServer => ServiceAvailable && Status is not null && _listsLoaded && !HasProfiles;

    public bool ShowConnectButton =>
        ServiceAvailable && HasProfiles && Status?.Phase is null or TunnelPhase.Disconnected;

    public bool ShowDisconnectButton =>
        ServiceAvailable && Status is { Phase: not TunnelPhase.Disconnected };

    [RelayCommand]
    private void AddFirstServer()
    {
        SelectedTabIndex = 1;
        StartNewProfile();
    }

    /// <summary>Puts text on the clipboard. Set by the window.</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>The log, for pasting to whoever is helping.</summary>
    [RelayCommand]
    private async Task CopyLogAsync()
    {
        if (CopyText is null || LogText.Length == 0)
            return;
        await CopyText(LogText);
        Notice = "Kayıtlar panoya kopyalandı.";
    }

    private void RaiseLayoutProperties()
    {
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(ShowServerPicker));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(ShowAddFirstServer));
        OnPropertyChanged(nameof(ShowConnectButton));
        OnPropertyChanged(nameof(ShowDisconnectButton));
        OnPropertyChanged(nameof(ServiceOutdated));
        RaiseModeProperties();
    }

    private void UpdateMetrics(StatusDto? status)
    {
        var connected = status is { Phase: TunnelPhase.Connected };
        DurationText = connected && status!.Since is { } since
            ? "Süre " + DisplayFormat.Duration(DateTimeOffset.Now - since)
            : "";

        var metrics = connected ? status!.Metrics : null;
        ShowMetrics = metrics is not null;
        if (metrics is null)
        {
            _downTrend.Clear();
            return;
        }

        DownSpeedText = DisplayFormat.Speed(metrics.DownBytesPerSecond);
        UpSpeedText = DisplayFormat.Speed(metrics.UpBytesPerSecond);
        DownTotalText = "Toplam " + DisplayFormat.Data(metrics.BytesIn);
        UpTotalText = "Toplam " + DisplayFormat.Data(metrics.BytesOut);

        LatencyText = metrics.LatencyMs is { } latency ? $"{latency:0} ms" : "—";
        LossText = metrics.LossPercent switch
        {
            null => "ölçülüyor",
            0 => "kayıp yok",
            var loss => $"%{loss:0} kayıp",
        };

        var quality = DisplayFormat.Quality(metrics.LatencyMs, metrics.LossPercent);
        QualityText = DisplayFormat.QualityText(quality);
        QualityGood = quality is ConnectionQuality.Excellent or ConnectionQuality.Good;
        QualityFair = quality == ConnectionQuality.Fair;
        QualityPoor = quality == ConnectionQuality.Poor;

        ShowPackets = metrics.PacketsIn is not null && metrics.PacketsOut is not null;
        PacketsText = ShowPackets
            ? $"{DisplayFormat.Count(metrics.PacketsIn!.Value)} paket alındı · " +
              $"{DisplayFormat.Count(metrics.PacketsOut!.Value)} paket gönderildi"
            : "";

        if (!_windowVisible)
            return; // the chart is a minute of once-a-second samples; a hidden window asks less often

        _downTrend.Add(metrics.DownBytesPerSecond);
        if (_downTrend.Count > TrendSamples)
            _downTrend.RemoveAt(0);
        TrendPoints = Trend(_downTrend);
    }

    /// <summary>A minute of history for the demo, so a screenshot shows a full chart at once.</summary>
    internal void PrefillTrendForDemo()
    {
        for (var tick = -TrendSamples; tick < 0; tick++)
            _downTrend.Add(DemoControlClient.DemoRate(tick));
    }

    /// <summary>
    /// The recent download rates as a line that fills the little chart: newest
    /// at the right edge, the tallest sample at the top.
    /// </summary>
    private static List<Point> Trend(IReadOnlyList<double> samples)
    {
        var peak = Math.Max(samples.Max(), 1);
        var step = TrendWidth / (TrendSamples - 1);
        var offset = TrendSamples - samples.Count;
        var points = new List<Point>(samples.Count);
        for (var i = 0; i < samples.Count; i++)
            points.Add(new Point((offset + i) * step, TrendHeight - 2 - samples[i] / peak * (TrendHeight - 4)));
        return points;
    }
}
